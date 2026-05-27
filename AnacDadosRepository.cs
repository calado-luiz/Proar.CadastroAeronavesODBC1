using Microsoft.Extensions.Logging;
using Newtonsoft.Json.Linq;
using Proar.CadastroAeronaves.Worker.Integration.Normalization.DataCleaning;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Proar.CadastroAeronaves.Worker.Integration.Normalization
{
    /// <summary>
    /// Normalizador que transforma o JSON cru da ANAC nas 3 tabelas relacionais.
    /// Aplica todas as transformações descritas no documento (parseInt, vazio→null,
    /// ISO 8601 nas datas de validade, DTCANC ano absurdo→null, etc.) e finaliza
    /// atualizando o STATUS na KEEP_ANAC_DADOS.
    ///
    /// Estratégia de performance:
    ///   - INSERTs nas 3 tabelas finais usam <see cref="AeronavesRepository.Session"/>,
    ///     que mantém uma conexão ODBC + transação + prepared statements compartilhados.
    ///   - UPDATE de STATUS é em LOTE: acumula MARCAS de sucesso em memória e dispara
    ///     UPDATE ... WHERE AERONAVE IN (?, ?, ...) a cada 1000 aeronaves.
    ///     (Flush híbrido: você vê o progresso a cada 1000, e o overhead final é mínimo).
    ///   - Erros são raros e cada um tem mensagem diferente — atualizados individualmente.
    /// </summary>
    public class AeronavesNormalizer : IAeronavesNormalizer
    {
        /// <summary>
        /// Quantas MARCAS de sucesso acumular antes de disparar um UPDATE em lote.
        /// Valor mais alto = menos roundtrips; valor mais baixo = mais visibilidade
        /// de progresso. 1000 é o ponto doce conforme combinado.
        /// </summary>
        private const int FlushBatchSize = 1000;

        private readonly AeronavesRepository _repository;
        private readonly ILogger<AeronavesNormalizer> _logger;

        public AeronavesNormalizer(
            AeronavesRepository repository,
            ILogger<AeronavesNormalizer> logger)
        {
            _repository = repository;
            _logger = logger;
        }

        public NormalizationResult NormalizePendingByExecutionId(string executionId)
        {
            if (string.IsNullOrWhiteSpace(executionId))
                throw new ArgumentException("executionId não pode ser vazio.", nameof(executionId));

            var pendingRows = _repository.ReadPendingByExecution(executionId);
            return NormalizeRows(executionId, pendingRows);
        }

        public NormalizationResult NormalizeAllPending()
        {
            var pendingIds = _repository.ListExecutionIdsWithPendingRows();

            if (pendingIds.Count == 0)
            {
                _logger.LogDebug("Nenhuma pendência de execuções anteriores encontrada.");
                return new NormalizationResult(0, 0, 0);
            }

            _logger.LogInformation(
                "Encontrada(s) {Count} execução(ões) com linhas pendentes. Reprocessando...",
                pendingIds.Count);

            int totalAll = 0, sucessoAll = 0, erroAll = 0;
            foreach (var executionId in pendingIds)
            {
                _logger.LogInformation("Reprocessando pendências da execução {Id}.", executionId);
                var partial = NormalizePendingByExecutionId(executionId);
                totalAll   += partial.Total;
                sucessoAll += partial.Sucesso;
                erroAll    += partial.Erro;
            }

            return new NormalizationResult(totalAll, sucessoAll, erroAll);
        }

        // ---------------------------------------------------------------
        // LOOP PRINCIPAL — uma única Session ODBC abrange todas as linhas
        // ---------------------------------------------------------------

        private NormalizationResult NormalizeRows(string executionId, IEnumerable<PendingRow> pendingRows)
        {
            int total = 0, sucesso = 0, erro = 0;
            var sucessosBuffer = new List<string>(FlushBatchSize);

            // A Session encapsula conexão + transação + 3 prepared statements de INSERT.
            // Tudo é commitado periodicamente dentro da própria Session (a cada 1000 ops).
            using var session = _repository.BeginSession();

            foreach (var row in pendingRows)
            {
                total++;
                try
                {
                    NormalizeOneRow(executionId, row, session);
                    sucessosBuffer.Add(row.Aeronave);

                    if (sucessosBuffer.Count >= FlushBatchSize)
                        FlushSucessos(executionId, sucessosBuffer);

                    sucesso++;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex,
                        "Falha ao normalizar aeronave '{Marca}': {Message}",
                        row.Aeronave, ex.Message);

                    // Erros são individuais — mensagens diferentes por linha.
                    string mensagem = TruncateForColumn(ex.Message, 4000);
                    try
                    {
                        _repository.UpdateStatusErro(executionId, row.Aeronave, mensagem);
                    }
                    catch (Exception updEx)
                    {
                        _logger.LogError(updEx,
                            "Falha adicional ao tentar marcar '{Marca}' como E.", row.Aeronave);
                    }
                    erro++;
                }

                if (total % FlushBatchSize == 0)
                {
                    _logger.LogInformation(
                        "Normalização em progresso: {Total} processadas ({Sucesso} ok, {Erro} erros).",
                        total, sucesso, erro);
                }
            }

            // Flush dos sucessos remanescentes (último batch < 1000) + commit final da Session.
            if (sucessosBuffer.Count > 0)
                FlushSucessos(executionId, sucessosBuffer);

            session.Commit();

            _logger.LogInformation(
                "Normalização concluída. Total: {Total} | OK: {Sucesso} | Erros: {Erro}.",
                total, sucesso, erro);

            return new NormalizationResult(total, sucesso, erro);
        }

        /// <summary>
        /// Dispara o UPDATE em lote para o buffer de sucessos e limpa o buffer.
        /// </summary>
        private void FlushSucessos(string executionId, List<string> buffer)
        {
            try
            {
                _repository.UpdateStatusSucessoEmLote(executionId, buffer);
            }
            finally
            {
                buffer.Clear();
            }
        }

        // ---------------------------------------------------------------
        // NORMALIZAÇÃO DE UMA LINHA (usando Session ODBC)
        // ---------------------------------------------------------------

        private void NormalizeOneRow(string executionId, PendingRow row, AeronavesRepository.Session session)
        {
            JObject obj;
            try
            {
                obj = JObject.Parse(row.JsonOriginal);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"JSON_ORIGINAL inválido: {ex.Message}", ex);
            }

            string marca = obj.Value<string>("MARCA")?.Trim()
                ?? throw new InvalidOperationException("Campo 'MARCA' ausente no JSON.");

            // 1) Cabeçalho.
            var aeronave = MapAeronave(obj, marca);
            session.InsertAeronave(executionId, aeronave);

            // 2) Proprietários (sub-array com escapagem peculiar /""→").
            string? proprietariosRaw = obj.Value<string>("PROPRIETARIOSJSON");
            if (!string.IsNullOrWhiteSpace(proprietariosRaw))
            {
                JArray propArray = ParseInnerArray(proprietariosRaw, "PROPRIETARIOSJSON");
                short ordem = 0;
                foreach (var item in propArray.OfType<JObject>())
                {
                    var prop = MapProprietario(item, marca, ordem);
                    session.InsertProprietario(executionId, prop);
                    ordem++;
                }
            }

            // 3) Operadores.
            string? operadoresRaw = obj.Value<string>("OPERADORESJSON");
            if (!string.IsNullOrWhiteSpace(operadoresRaw))
            {
                JArray operArray = ParseInnerArray(operadoresRaw, "OPERADORESJSON");
                short ordem = 0;
                foreach (var item in operArray.OfType<JObject>())
                {
                    var oper = MapOperador(item, marca, ordem);
                    session.InsertOperador(executionId, oper);
                    ordem++;
                }
            }
        }

        // ---------------------------------------------------------------
        // MAPEAMENTO JSON → DTO COM TRANSFORMAÇÕES
        // ---------------------------------------------------------------

        private static AeronaveRow MapAeronave(JObject obj, string marca)
        {
            return new AeronaveRow
            {
                Marca                  = marca,
                NrCertMatricula        = FieldCleaner.CleanString(obj.Value<string>("NRCERTMATRICULA")),
                NrSerie                = FieldCleaner.CleanString(obj.Value<string>("NRSERIE")),
                CdTipo                 = FieldCleaner.CleanString(obj.Value<string>("CDTIPO")),
                DsModelo               = FieldCleaner.CleanString(obj.Value<string>("DSMODELO")),
                NmFabricante           = FieldCleaner.CleanString(obj.Value<string>("NMFABRICANTE")),
                CdCls                  = FieldCleaner.CleanString(obj.Value<string>("CDCLS")),
                NrPmd                  = FieldCleaner.ParseNullableInt(obj.Value<string>("NRPMD")),
                CdTipoIcao             = FieldCleaner.CleanString(obj.Value<string>("CDTIPOICAO")),
                NrTripulacaoMin        = FieldCleaner.ParseNullableShort(obj.Value<string>("NRTRIPULACAOMIN")),
                NrPassageirosMax       = FieldCleaner.ParseNullableShort(obj.Value<string>("NRPASSAGEIROSMAX")),
                NrAssentos             = FieldCleaner.ParseNullableShort(obj.Value<string>("NRASSENTOS")),
                NrAnoFabricacao        = FieldCleaner.ParseNullableShort(obj.Value<string>("NRANOFABRICACAO")),
                TpMotor                = FieldCleaner.CleanString(obj.Value<string>("TPMOTOR")),
                QtMotor                = FieldCleaner.ParseNullableShort(obj.Value<string>("QTMOTOR")),
                TpPouso                = FieldCleaner.CleanString(obj.Value<string>("TPPOUSO")),
                DtValidadeCva          = DateNormalizer.NormalizeValidadeCertificado(obj.Value<string>("DTVALIDADECVA")),
                DtValidadeCa           = DateNormalizer.NormalizeValidadeCertificado(obj.Value<string>("DTVALIDADECA")),
                DtMatricula            = DateNormalizer.NormalizeMatricula(obj.Value<string>("DT_MATRICULA")),
                TpCa                   = FieldCleaner.CleanString(obj.Value<string>("TPCA")),
                CdPropositoCave        = FieldCleaner.CleanString(obj.Value<string>("CDPROPOSITOCAVE")),
                CfOperacional          = FieldCleaner.CleanString(obj.Value<string>("CFOPERACIONAL")),
                DsCategoriaHomologacao = FieldCleaner.CleanString(obj.Value<string>("DSCATEGORIAHOMOLOGACAO")),
                DtCanc                 = DateNormalizer.NormalizeCancelamento(obj.Value<string>("DTCANC")),
                DsMotivoCanc           = FieldCleaner.CleanString(obj.Value<string>("DSMOTIVOCANC")),
                CdInterdicao           = FieldCleaner.CleanString(obj.Value<string>("CDINTERDICAO")) ?? string.Empty,
                DsGravame              = FieldCleaner.CleanString(obj.Value<string>("DSGRAVAME"))   ?? string.Empty,
                TpOperador             = FieldCleaner.CleanString(obj.Value<string>("TPOPERADOR")),
            };
        }

        private static ProprietarioRow MapProprietario(JObject item, string marca, short ordem)
        {
            string nome = FieldCleaner.CleanString(item.Value<string>("NOME"))
                ?? throw new InvalidOperationException("Proprietário sem campo 'NOME'.");

            return new ProprietarioRow
            {
                MarcaAeronave = marca,
                Nome          = nome,
                Documento     = FieldCleaner.CleanSpecialValueAware(item.Value<string>("DOCUMENTO")),
                Percentual    = FieldCleaner.CleanSpecialValueAware(item.Value<string>("PERCENTUAL")),
                Uf            = FieldCleaner.CleanSpecialValueAware(item.Value<string>("UF")),
                Ordem         = ordem,
            };
        }

        private static OperadorRow MapOperador(JObject item, string marca, short ordem)
        {
            string nome = FieldCleaner.CleanString(item.Value<string>("NOME"))
                ?? throw new InvalidOperationException("Operador sem campo 'NOME'.");

            return new OperadorRow
            {
                MarcaAeronave      = marca,
                Nome               = nome,
                Documento          = FieldCleaner.CleanSpecialValueAware(item.Value<string>("DOCUMENTO")),
                Uf                 = FieldCleaner.CleanSpecialValueAware(item.Value<string>("UF")),
                Operacao135        = FieldCleaner.CleanFlagSN(item.Value<string>("OPERACAO135")),
                TranspRegular135   = FieldCleaner.CleanFlagSN(item.Value<string>("TRANSPREGULAR135")),
                AutorizacaoPmac135 = FieldCleaner.CleanFlagSN(item.Value<string>("AUTORIZACAOPMAC135")),
                Operacao121        = FieldCleaner.CleanFlagSN(item.Value<string>("OPERACAO121")),
                TranspRegular121   = FieldCleaner.CleanFlagSN(item.Value<string>("TRANSPREGULAR121")),
                AutorizacaoPmac121 = FieldCleaner.CleanFlagSN(item.Value<string>("AUTORIZACAOPMAC121")),
                Sae                = FieldCleaner.CleanFlagSN(item.Value<string>("SAE")),
                AutHistRut         = FieldCleaner.CleanString(item.Value<string>("AUTHISTRUT")),
                Ordem              = ordem,
            };
        }

        // ---------------------------------------------------------------
        // PARSING DOS SUB-ARRAYS (PROPRIETARIOSJSON / OPERADORESJSON)
        // ---------------------------------------------------------------

        /// <summary>
        /// O dump da ANAC usa escapagem peculiar /"" no lugar de aspas duplas dentro
        /// dos arrays internos. Normalizamos antes do parse.
        /// </summary>
        private static JArray ParseInnerArray(string raw, string fieldName)
        {
            string normalized = raw.Replace("/\"\"", "\"");

            try
            {
                return JArray.Parse(normalized);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(
                    $"Não foi possível parsear o array {fieldName} após normalização. " +
                    $"Erro: {ex.Message}", ex);
            }
        }

        private static string TruncateForColumn(string text, int maxLen)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            return text.Length <= maxLen ? text : text.Substring(0, maxLen);
        }
    }
}
