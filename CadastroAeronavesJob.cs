using Microsoft.Extensions.Logging;
using Proar.CadastroAeronaves.Worker.SAP;
using Proar.CadastroAeronaves.Worker.SAP.Schema;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Odbc;
using System.Text;

namespace Proar.CadastroAeronaves.Worker.Integration.Normalization
{
    /// <summary>
    /// Repositório das tabelas normalizadas (ANAC_AERONAVE, ANAC_PROPRIETARIO, ANAC_OPERADOR)
    /// e UPDATE de STATUS em lote na KEEP_ANAC_DADOS, via ODBC.
    ///
    /// Diferenças importantes em relação à versão DI API anterior:
    ///   - Conexão é passada externamente (BeginSession) para aproveitar uma única conexão
    ///     em toda a normalização de um arquivo. Reduz overhead de abrir/fechar.
    ///   - INSERTs usam prepared statement reaproveitado entre iterações.
    ///   - UPDATE de STATUS é em LOTE: UPDATE ... WHERE AERONAVE IN (?, ?, ...) — uma única
    ///     chamada para milhares de aeronaves.
    /// </summary>
    public class AeronavesRepository
    {
        private readonly IHanaOdbcConnection _hana;
        private readonly ILogger<AeronavesRepository> _logger;

        public AeronavesRepository(IHanaOdbcConnection hana, ILogger<AeronavesRepository> logger)
        {
            _hana = hana;
            _logger = logger;
        }

        /// <summary>
        /// Abre uma sessão de trabalho. Devolve um IDisposable que mantém a conexão aberta
        /// e a transação inicial criada, junto com os 3 prepared statements de INSERT.
        ///
        /// Uso típico:
        ///   using var session = repo.BeginSession();
        ///   session.InsertAeronave(...);
        ///   session.InsertProprietario(...);
        ///   session.Commit();
        /// </summary>
        public Session BeginSession() => new Session(_hana.Open(), _logger);

        // =================================================================
        // LIMPEZA POR id_exec
        // =================================================================

        public void DeleteOtherIdsFromAllTables(string keepExecutionId)
        {
            using var conn = _hana.Open();
            DeleteOtherIdsFrom(conn, AeronavesSchemaInitializer.TableAeronave,     keepExecutionId);
            DeleteOtherIdsFrom(conn, AeronavesSchemaInitializer.TableProprietario, keepExecutionId);
            DeleteOtherIdsFrom(conn, AeronavesSchemaInitializer.TableOperador,     keepExecutionId);
        }

        private void DeleteOtherIdsFrom(OdbcConnection conn, string tableName, string keepExecutionId)
        {
            using var cmd = new OdbcCommand(
                $"DELETE FROM \"{tableName}\" WHERE \"id_exec\" <> ? OR \"id_exec\" IS NULL", conn);
            cmd.Parameters.AddWithValue("@p0", keepExecutionId);
            int affected = cmd.ExecuteNonQuery();
            _logger.LogInformation("Linhas antigas removidas de {Table}: {Count}.", tableName, affected);
        }

        // =================================================================
        // UPDATE STATUS EM LOTE (sucesso)
        // =================================================================

        /// <summary>
        /// Marca uma lista de MARCAS como 'C' (sucesso) com a mesma mensagem padrão.
        /// Usa cláusula IN com placeholders posicionais (?) para até alguns milhares
        /// de marcas por chamada. Para listas muito grandes, considere quebrar em
        /// chunks; HANA aceita expressões IN longas mas há limite prático de SQL.
        /// </summary>
        public void UpdateStatusSucessoEmLote(string executionId, IReadOnlyList<string> marcas)
        {
            if (marcas.Count == 0) return;

            using var conn = _hana.Open();

            // ODBC com cláusula IN: precisamos gerar N placeholders.
            var sb = new StringBuilder();
            sb.Append("UPDATE \"").Append(AnacDadosSchemaInitializer.TableName).Append("\" ");
            sb.Append("SET \"STATUS\" = 'C', \"MSG_DE_PROCESSAMENTO\" = 'Concluído com sucesso' ");
            sb.Append("WHERE \"ID\" = ? AND \"AERONAVE\" IN (");
            for (int i = 0; i < marcas.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append("?");
            }
            sb.Append(")");

            using var cmd = new OdbcCommand(sb.ToString(), conn);
            cmd.Parameters.AddWithValue("@p_id", executionId);
            foreach (var marca in marcas)
                cmd.Parameters.AddWithValue($"@m_{cmd.Parameters.Count}", marca);

            int affected = cmd.ExecuteNonQuery();
            _logger.LogInformation(
                "UPDATE STATUS='C' em lote: {Count} linhas afetadas (esperado {Expected}).",
                affected, marcas.Count);
        }

        /// <summary>
        /// Marca uma única MARCA como 'E' (erro) com a respectiva mensagem.
        /// Erros não são agrupados — cada um tem mensagem diferente.
        /// </summary>
        public void UpdateStatusErro(string executionId, string marca, string mensagem)
        {
            using var conn = _hana.Open();
            using var cmd = new OdbcCommand(
                $"UPDATE \"{AnacDadosSchemaInitializer.TableName}\" " +
                "SET \"STATUS\" = 'E', \"MSG_DE_PROCESSAMENTO\" = ? " +
                "WHERE \"ID\" = ? AND \"AERONAVE\" = ?", conn);
            cmd.Parameters.AddWithValue("@msg",      mensagem);
            cmd.Parameters.AddWithValue("@id",       executionId);
            cmd.Parameters.AddWithValue("@aeronave", marca);
            cmd.ExecuteNonQuery();
        }

        // =================================================================
        // LEITURA da KEEP_ANAC_DADOS
        // =================================================================

        public IEnumerable<PendingRow> ReadPendingByExecution(string executionId)
        {
            using var conn = _hana.Open();
            using var cmd = new OdbcCommand(
                $"SELECT \"AERONAVE\", \"JSON_ORIGINAL\" " +
                $"FROM \"{AnacDadosSchemaInitializer.TableName}\" " +
                $"WHERE \"ID\" = ? AND \"STATUS\" = 'P'", conn);
            cmd.Parameters.AddWithValue("@p0", executionId);

            using var reader = cmd.ExecuteReader();

            // Materializamos em lista para liberar a conexão antes que o consumidor
            // comece a inserir nas outras tabelas (evita conexão aberta por horas).
            var list = new List<PendingRow>();
            while (reader.Read())
            {
                string aeronave = reader.IsDBNull(0) ? string.Empty : reader.GetString(0);
                string json     = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
                list.Add(new PendingRow(aeronave, json));
            }
            return list;
        }

        public IReadOnlyList<string> ListExecutionIdsWithPendingRows()
        {
            using var conn = _hana.Open();
            using var cmd = new OdbcCommand(
                $"SELECT DISTINCT \"ID\" FROM \"{AnacDadosSchemaInitializer.TableName}\" " +
                "WHERE \"STATUS\" = 'P' AND \"ID\" IS NOT NULL", conn);

            using var reader = cmd.ExecuteReader();
            var ids = new List<string>();
            while (reader.Read())
            {
                if (!reader.IsDBNull(0))
                    ids.Add(reader.GetString(0));
            }
            return ids;
        }

        // =================================================================
        // SESSÃO DE INSERÇÃO
        // =================================================================

        /// <summary>
        /// Sessão de inserção. Mantém uma conexão aberta + transação + 3 prepared statements
        /// (um para cada tabela). Permite milhares de INSERTs reutilizando o mesmo plano de
        /// execução compilado no HANA.
        /// </summary>
        public sealed class Session : IDisposable
        {
            private readonly OdbcConnection _conn;
            private readonly ILogger _logger;
            private OdbcTransaction _tx;
            private OdbcCommand _cmdAeronave;
            private OdbcCommand _cmdProprietario;
            private OdbcCommand _cmdOperador;
            private int _operationsInCurrentTx;
            private bool _disposed;

            /// <summary>Commit a cada N operações para evitar transações gigantes.</summary>
            public int OperationsPerCommit { get; set; } = 1000;

            public Session(OdbcConnection conn, ILogger logger)
            {
                _conn = conn;
                _logger = logger;
                _tx = _conn.BeginTransaction();
                _cmdAeronave     = CreateAeronaveCommand();
                _cmdProprietario = CreateProprietarioCommand();
                _cmdOperador     = CreateOperadorCommand();
            }

            public void InsertAeronave(string executionId, AeronaveRow row)
            {
                var p = _cmdAeronave.Parameters;
                p[0].Value  = executionId;
                p[1].Value  = row.Marca;
                p[2].Value  = NullOr(row.NrCertMatricula);
                p[3].Value  = NullOr(row.NrSerie);
                p[4].Value  = NullOr(row.CdTipo);
                p[5].Value  = NullOr(row.DsModelo);
                p[6].Value  = NullOr(row.NmFabricante);
                p[7].Value  = NullOr(row.CdCls);
                p[8].Value  = NullOr(row.NrPmd);
                p[9].Value  = NullOr(row.CdTipoIcao);
                p[10].Value = NullOr(row.NrTripulacaoMin);
                p[11].Value = NullOr(row.NrPassageirosMax);
                p[12].Value = NullOr(row.NrAssentos);
                p[13].Value = NullOr(row.NrAnoFabricacao);
                p[14].Value = NullOr(row.TpMotor);
                p[15].Value = NullOr(row.QtMotor);
                p[16].Value = NullOr(row.TpPouso);
                p[17].Value = NullOr(row.DtValidadeCva);
                p[18].Value = NullOr(row.DtValidadeCa);
                p[19].Value = NullOr(row.DtMatricula);
                p[20].Value = NullOr(row.TpCa);
                p[21].Value = NullOr(row.CdPropositoCave);
                p[22].Value = NullOr(row.CfOperacional);
                p[23].Value = NullOr(row.DsCategoriaHomologacao);
                p[24].Value = NullOr(row.DtCanc);
                p[25].Value = NullOr(row.DsMotivoCanc);
                p[26].Value = row.CdInterdicao;
                p[27].Value = row.DsGravame;
                p[28].Value = NullOr(row.TpOperador);

                _cmdAeronave.ExecuteNonQuery();
                MaybeCommit();
            }

            public void InsertProprietario(string executionId, ProprietarioRow row)
            {
                var p = _cmdProprietario.Parameters;
                p[0].Value = executionId;
                p[1].Value = row.MarcaAeronave;
                p[2].Value = row.Nome;
                p[3].Value = NullOr(row.Documento);
                p[4].Value = NullOr(row.Percentual);
                p[5].Value = NullOr(row.Uf);
                p[6].Value = row.Ordem;

                _cmdProprietario.ExecuteNonQuery();
                MaybeCommit();
            }

            public void InsertOperador(string executionId, OperadorRow row)
            {
                var p = _cmdOperador.Parameters;
                p[0].Value  = executionId;
                p[1].Value  = row.MarcaAeronave;
                p[2].Value  = row.Nome;
                p[3].Value  = NullOr(row.Documento);
                p[4].Value  = NullOr(row.Uf);
                p[5].Value  = NullOr(row.Operacao135);
                p[6].Value  = NullOr(row.TranspRegular135);
                p[7].Value  = NullOr(row.AutorizacaoPmac135);
                p[8].Value  = NullOr(row.Operacao121);
                p[9].Value  = NullOr(row.TranspRegular121);
                p[10].Value = NullOr(row.AutorizacaoPmac121);
                p[11].Value = NullOr(row.Sae);
                p[12].Value = NullOr(row.AutHistRut);
                p[13].Value = row.Ordem;

                _cmdOperador.ExecuteNonQuery();
                MaybeCommit();
            }

            /// <summary>Commit final + libera recursos.</summary>
            public void Commit()
            {
                if (_disposed) return;
                _tx.Commit();
            }

            private void MaybeCommit()
            {
                _operationsInCurrentTx++;
                if (_operationsInCurrentTx >= OperationsPerCommit)
                {
                    _tx.Commit();
                    _tx.Dispose();

                    // Recria prepared statements vinculados à nova transação.
                    _cmdAeronave.Dispose();
                    _cmdProprietario.Dispose();
                    _cmdOperador.Dispose();

                    _tx = _conn.BeginTransaction();
                    _cmdAeronave     = CreateAeronaveCommand();
                    _cmdProprietario = CreateProprietarioCommand();
                    _cmdOperador     = CreateOperadorCommand();
                    _operationsInCurrentTx = 0;
                }
            }

            private OdbcCommand CreateAeronaveCommand()
            {
                string sql =
                    $"INSERT INTO \"{AeronavesSchemaInitializer.TableAeronave}\" (" +
                    "\"id_exec\", \"marca\", \"nr_cert_matricula\", \"nr_serie\", \"cd_tipo\", " +
                    "\"ds_modelo\", \"nm_fabricante\", \"cd_cls\", \"nr_pmd\", \"cd_tipo_icao\", " +
                    "\"nr_tripulacao_min\", \"nr_passageiros_max\", \"nr_assentos\", \"nr_ano_fabricacao\", " +
                    "\"tp_motor\", \"qt_motor\", \"tp_pouso\", \"dt_validade_cva\", \"dt_validade_ca\", " +
                    "\"dt_matricula\", \"tp_ca\", \"cd_proposito_cave\", \"cf_operacional\", " +
                    "\"ds_categoria_homologacao\", \"dt_canc\", \"ds_motivo_canc\", " +
                    "\"cd_interdicao\", \"ds_gravame\", \"tp_operador\"" +
                    ") VALUES (?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)";

                var c = new OdbcCommand(sql, _conn, _tx);
                c.Parameters.Add("id_exec",              OdbcType.NVarChar, 36);
                c.Parameters.Add("marca",                OdbcType.VarChar, 5);
                c.Parameters.Add("nr_cert_matricula",    OdbcType.VarChar, 10);
                c.Parameters.Add("nr_serie",             OdbcType.VarChar, 20);
                c.Parameters.Add("cd_tipo",              OdbcType.VarChar, 10);
                c.Parameters.Add("ds_modelo",            OdbcType.VarChar, 40);
                c.Parameters.Add("nm_fabricante",        OdbcType.VarChar, 60);
                c.Parameters.Add("cd_cls",               OdbcType.Char, 3);
                c.Parameters.Add("nr_pmd",               OdbcType.Int);
                c.Parameters.Add("cd_tipo_icao",         OdbcType.VarChar, 6);
                c.Parameters.Add("nr_tripulacao_min",    OdbcType.SmallInt);
                c.Parameters.Add("nr_passageiros_max",   OdbcType.SmallInt);
                c.Parameters.Add("nr_assentos",          OdbcType.SmallInt);
                c.Parameters.Add("nr_ano_fabricacao",    OdbcType.SmallInt);
                c.Parameters.Add("tp_motor",             OdbcType.VarChar, 25);
                c.Parameters.Add("qt_motor",             OdbcType.SmallInt);
                c.Parameters.Add("tp_pouso",             OdbcType.VarChar, 25);
                c.Parameters.Add("dt_validade_cva",      OdbcType.VarChar, 10);
                c.Parameters.Add("dt_validade_ca",       OdbcType.VarChar, 10);
                c.Parameters.Add("dt_matricula",         OdbcType.Timestamp);
                c.Parameters.Add("tp_ca",                OdbcType.VarChar, 12);
                c.Parameters.Add("cd_proposito_cave",    OdbcType.VarChar, 15);
                c.Parameters.Add("cf_operacional",       OdbcType.VarChar, 12);
                c.Parameters.Add("ds_categoria_homol",   OdbcType.VarChar, 20);
                c.Parameters.Add("dt_canc",              OdbcType.VarChar, 10);
                c.Parameters.Add("ds_motivo_canc",       OdbcType.VarChar, 30);
                c.Parameters.Add("cd_interdicao",        OdbcType.VarChar, 8);
                c.Parameters.Add("ds_gravame",           OdbcType.VarChar, 600);
                c.Parameters.Add("tp_operador",          OdbcType.VarChar, 30);
                c.Prepare();
                return c;
            }

            private OdbcCommand CreateProprietarioCommand()
            {
                string sql =
                    $"INSERT INTO \"{AeronavesSchemaInitializer.TableProprietario}\" (" +
                    "\"id_exec\", \"marca_aeronave\", \"nome\", \"documento\", \"percentual\", \"uf\", \"ordem\"" +
                    ") VALUES (?,?,?,?,?,?,?)";

                var c = new OdbcCommand(sql, _conn, _tx);
                c.Parameters.Add("id_exec",        OdbcType.NVarChar, 36);
                c.Parameters.Add("marca_aeronave", OdbcType.VarChar, 5);
                c.Parameters.Add("nome",           OdbcType.VarChar, 200);
                c.Parameters.Add("documento",      OdbcType.VarChar, 20);
                c.Parameters.Add("percentual",     OdbcType.VarChar, 12);
                c.Parameters.Add("uf",             OdbcType.VarChar, 15);
                c.Parameters.Add("ordem",          OdbcType.SmallInt);
                c.Prepare();
                return c;
            }

            private OdbcCommand CreateOperadorCommand()
            {
                string sql =
                    $"INSERT INTO \"{AeronavesSchemaInitializer.TableOperador}\" (" +
                    "\"id_exec\", \"marca_aeronave\", \"nome\", \"documento\", \"uf\", " +
                    "\"operacao_135\", \"transp_regular_135\", \"autorizacao_pmac_135\", " +
                    "\"operacao_121\", \"transp_regular_121\", \"autorizacao_pmac_121\", " +
                    "\"sae\", \"aut_hist_rut\", \"ordem\"" +
                    ") VALUES (?,?,?,?,?,?,?,?,?,?,?,?,?,?)";

                var c = new OdbcCommand(sql, _conn, _tx);
                c.Parameters.Add("id_exec",              OdbcType.NVarChar, 36);
                c.Parameters.Add("marca_aeronave",       OdbcType.VarChar, 5);
                c.Parameters.Add("nome",                 OdbcType.VarChar, 200);
                c.Parameters.Add("documento",            OdbcType.VarChar, 20);
                c.Parameters.Add("uf",                   OdbcType.VarChar, 15);
                c.Parameters.Add("operacao_135",         OdbcType.Char, 1);
                c.Parameters.Add("transp_regular_135",   OdbcType.Char, 1);
                c.Parameters.Add("autorizacao_pmac_135", OdbcType.Char, 1);
                c.Parameters.Add("operacao_121",         OdbcType.Char, 1);
                c.Parameters.Add("transp_regular_121",   OdbcType.Char, 1);
                c.Parameters.Add("autorizacao_pmac_121", OdbcType.Char, 1);
                c.Parameters.Add("sae",                  OdbcType.Char, 1);
                c.Parameters.Add("aut_hist_rut",         OdbcType.VarChar, 15);
                c.Parameters.Add("ordem",                OdbcType.SmallInt);
                c.Prepare();
                return c;
            }

            private static object NullOr<T>(T? value) where T : struct
                => value.HasValue ? (object)value.Value : DBNull.Value;

            private static object NullOr(string? value)
                => string.IsNullOrEmpty(value) ? DBNull.Value : value;

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;

                try { _cmdAeronave?.Dispose(); }      catch { }
                try { _cmdProprietario?.Dispose(); }  catch { }
                try { _cmdOperador?.Dispose(); }      catch { }
                try { _tx?.Dispose(); }               catch { }
                try { _conn?.Dispose(); }             catch { }
            }
        }
    }

    // =================================================================
    // DTOs (sem mudanças em relação à versão anterior)
    // =================================================================

    public class AeronaveRow
    {
        public string Marca { get; set; } = string.Empty;
        public string? NrCertMatricula { get; set; }
        public string? NrSerie { get; set; }
        public string? CdTipo { get; set; }
        public string? DsModelo { get; set; }
        public string? NmFabricante { get; set; }
        public string? CdCls { get; set; }
        public int? NrPmd { get; set; }
        public string? CdTipoIcao { get; set; }
        public short? NrTripulacaoMin { get; set; }
        public short? NrPassageirosMax { get; set; }
        public short? NrAssentos { get; set; }
        public short? NrAnoFabricacao { get; set; }
        public string? TpMotor { get; set; }
        public short? QtMotor { get; set; }
        public string? TpPouso { get; set; }
        public string? DtValidadeCva { get; set; }
        public string? DtValidadeCa { get; set; }
        public DateTime? DtMatricula { get; set; }
        public string? TpCa { get; set; }
        public string? CdPropositoCave { get; set; }
        public string? CfOperacional { get; set; }
        public string? DsCategoriaHomologacao { get; set; }
        public string? DtCanc { get; set; }
        public string? DsMotivoCanc { get; set; }
        public string CdInterdicao { get; set; } = string.Empty;
        public string DsGravame { get; set; } = string.Empty;
        public string? TpOperador { get; set; }
    }

    public class ProprietarioRow
    {
        public string MarcaAeronave { get; set; } = string.Empty;
        public string Nome { get; set; } = string.Empty;
        public string? Documento { get; set; }
        public string? Percentual { get; set; }
        public string? Uf { get; set; }
        public short Ordem { get; set; }
    }

    public class OperadorRow
    {
        public string MarcaAeronave { get; set; } = string.Empty;
        public string Nome { get; set; } = string.Empty;
        public string? Documento { get; set; }
        public string? Uf { get; set; }
        public string? Operacao135 { get; set; }
        public string? TranspRegular135 { get; set; }
        public string? AutorizacaoPmac135 { get; set; }
        public string? Operacao121 { get; set; }
        public string? TranspRegular121 { get; set; }
        public string? AutorizacaoPmac121 { get; set; }
        public string? Sae { get; set; }
        public string? AutHistRut { get; set; }
        public short Ordem { get; set; }
    }

    public record PendingRow(string Aeronave, string JsonOriginal);
}
