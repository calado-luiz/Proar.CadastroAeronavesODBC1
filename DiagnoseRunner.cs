using Microsoft.Extensions.Logging;
using Newtonsoft.Json.Linq;
using Proar.CadastroAeronaves.Worker.SAP;
using Proar.CadastroAeronaves.Worker.SAP.Schema;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Odbc;

namespace Proar.CadastroAeronaves.Worker.Integration
{
    /// <summary>
    /// Repositório da KEEP_ANAC_DADOS via ODBC.
    ///
    /// Estratégia de performance:
    ///   - Prepared statement reaproveitado entre iterações (compila o SQL uma vez no HANA).
    ///   - Commit por batch (default 500 linhas).
    ///   - Conexão única por chamada (não há pool aqui — ODBC gerencia internamente).
    ///
    /// Comparação com a implementação DI API anterior:
    ///   ~40 ms/linha   →   ~1 ms/linha (gain de ~40×)
    /// </summary>
    public class AnacDadosRepository
    {
        public const int BatchSize = 500;

        private readonly IHanaOdbcConnection _hana;
        private readonly ILogger<AnacDadosRepository> _logger;

        public AnacDadosRepository(IHanaOdbcConnection hana, ILogger<AnacDadosRepository> logger)
        {
            _hana = hana;
            _logger = logger;
        }

        /// <summary>
        /// Insere todos os JSONs da coleção, com o mesmo executionId, em batches transacionais.
        /// A coluna AERONAVE é populada com a MARCA extraída do JSON para permitir o UPDATE
        /// posterior do STATUS pelo normalizer.
        /// </summary>
        public int InsertBatch(string executionId, IEnumerable<string> jsonObjects)
        {
            if (string.IsNullOrWhiteSpace(executionId))
                throw new ArgumentException("executionId não pode ser vazio.", nameof(executionId));

            using var conn = _hana.Open();

            string sql =
                $"INSERT INTO \"{AnacDadosSchemaInitializer.TableName}\" " +
                "(\"ID\", \"JSON_ORIGINAL\", \"AERONAVE\", \"STATUS\", \"DATA_DE_INTG\", \"HORA_DE_INTG\") " +
                "VALUES (?, ?, ?, ?, ?, ?)";

            // Valores constantes do batch: timestamp gerado uma vez, todas as linhas iguais.
            DateTime now = DateTime.Now;

            int totalInserted = 0;
            int currentInBatch = 0;

            OdbcTransaction? tx = conn.BeginTransaction();
            OdbcCommand cmd = CreatePreparedInsert(conn, tx, sql);

            try
            {
                foreach (var json in jsonObjects)
                {
                    string marca = ExtractMarca(json);

                    cmd.Parameters[0].Value = executionId;
                    cmd.Parameters[1].Value = json;
                    cmd.Parameters[2].Value = string.IsNullOrEmpty(marca) ? DBNull.Value : marca;
                    cmd.Parameters[3].Value = "P";
                    cmd.Parameters[4].Value = now.Date;
                    cmd.Parameters[5].Value = now.TimeOfDay;
                    cmd.ExecuteNonQuery();

                    totalInserted++;
                    currentInBatch++;

                    if (currentInBatch >= BatchSize)
                    {
                        tx.Commit();
                        _logger.LogInformation(
                            "Commit de batch concluído. Linhas inseridas até agora: {Total}.", totalInserted);

                        tx.Dispose();
                        cmd.Dispose();

                        tx = conn.BeginTransaction();
                        cmd = CreatePreparedInsert(conn, tx, sql);

                        currentInBatch = 0;
                    }
                }

                if (currentInBatch > 0)
                {
                    tx.Commit();
                    _logger.LogInformation(
                        "Commit do batch final concluído. Total inserido: {Total}.", totalInserted);
                }
                else
                {
                    tx.Rollback();
                }

                return totalInserted;
            }
            catch (Exception ex)
            {
                try { tx?.Rollback(); }
                catch (Exception rbEx) { _logger.LogWarning(rbEx, "Falha no rollback após erro no INSERT."); }

                throw new InvalidOperationException(
                    $"Falha ao inserir registros em {AnacDadosSchemaInitializer.TableName}.", ex);
            }
            finally
            {
                cmd?.Dispose();
                tx?.Dispose();
            }
        }

        /// <summary>
        /// Apaga todas as linhas com ID diferente do informado.
        /// Mantida a estratégia legada (substituir limpeza por DELETE seletivo) — agora pode
        /// usar TRUNCATE/DROP livremente via ODBC, mas a regra de negócio segue por id_exec
        /// para manter o desenho consistente entre as 4 tabelas.
        /// </summary>
        public int DeleteOtherIds(string keepExecutionId)
        {
            using var conn = _hana.Open();

            using var count = new OdbcCommand(
                $"SELECT COUNT(*) FROM \"{AnacDadosSchemaInitializer.TableName}\" " +
                $"WHERE \"ID\" <> ? OR \"ID\" IS NULL", conn);
            count.Parameters.AddWithValue("@p0", keepExecutionId);
            int rowsBefore = Convert.ToInt32(count.ExecuteScalar());

            if (rowsBefore == 0)
            {
                _logger.LogInformation("Nenhuma linha antiga para remover de KEEP_ANAC_DADOS.");
                return 0;
            }

            _logger.LogInformation("Removendo {Count} linha(s) antiga(s) de KEEP_ANAC_DADOS...", rowsBefore);

            using var del = new OdbcCommand(
                $"DELETE FROM \"{AnacDadosSchemaInitializer.TableName}\" " +
                $"WHERE \"ID\" <> ? OR \"ID\" IS NULL", conn);
            del.Parameters.AddWithValue("@p0", keepExecutionId);
            del.ExecuteNonQuery();

            return rowsBefore;
        }

        // ---------------------------------------------------------------
        // HELPERS
        // ---------------------------------------------------------------

        private static OdbcCommand CreatePreparedInsert(OdbcConnection conn, OdbcTransaction tx, string sql)
        {
            var cmd = new OdbcCommand(sql, conn, tx);

            cmd.Parameters.Add("p_id",       OdbcType.NVarChar, 36);
            cmd.Parameters.Add("p_json",     OdbcType.NText);
            cmd.Parameters.Add("p_aeronave", OdbcType.NVarChar, 40);
            cmd.Parameters.Add("p_status",   OdbcType.NVarChar, 1);
            cmd.Parameters.Add("p_data",     OdbcType.Date);
            cmd.Parameters.Add("p_hora",     OdbcType.Time);

            cmd.Prepare();
            return cmd;
        }

        private static string ExtractMarca(string json)
        {
            try
            {
                var obj = JObject.Parse(json);
                return obj.Value<string>("MARCA") ?? string.Empty;
            }
            catch
            {
                return string.Empty;
            }
        }
    }
}
