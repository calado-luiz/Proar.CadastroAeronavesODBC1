using Microsoft.Extensions.Logging;
using System;
using System.Data.Odbc;

namespace Proar.CadastroAeronaves.Worker.SAP.Schema
{
    /// <summary>
    /// Garante a existência da tabela KEEP_ANAC_DADOS via ODBC direto no HANA.
    ///
    /// Estrutura:
    ///   ID                     NVARCHAR(36)  -- GUID da execução do worker
    ///   JSON_ORIGINAL          NCLOB
    ///   DATA                   TIMESTAMP
    ///   AERONAVE               NVARCHAR(40)  -- MARCA extraída do JSON no INSERT
    ///   SERIE                  INTEGER
    ///   DATA_DE_INTG           DATE       DEFAULT CURRENT_DATE
    ///   HORA_DE_INTG           TIME       DEFAULT CURRENT_TIME
    ///   STATUS                 NVARCHAR(1)  -- P / C / E
    ///   MSG_DE_PROCESSAMENTO   NCLOB
    /// </summary>
    public sealed class AnacDadosSchemaInitializer : ISchemaInitializer
    {
        public const string TableName = "KEEP_ANAC_DADOS";

        private readonly IHanaOdbcConnection _hana;
        private readonly ILogger<AnacDadosSchemaInitializer> _logger;

        public AnacDadosSchemaInitializer(
            IHanaOdbcConnection hana,
            ILogger<AnacDadosSchemaInitializer> logger)
        {
            _hana = hana;
            _logger = logger;
        }

        public bool EnsureSchema()
        {
            try
            {
                using var conn = _hana.Open();

                if (TableExists(conn))
                {
                    _logger.LogInformation("Tabela {Table} já existe — nenhuma ação necessária.", TableName);
                    return true;
                }

                _logger.LogInformation("Tabela {Table} não encontrada. Criando...", TableName);
                CreateTable(conn);
                _logger.LogInformation("Tabela {Table} criada com sucesso.", TableName);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Erro inesperado ao garantir schema da tabela {Table}.", TableName);
                return false;
            }
        }

        private bool TableExists(OdbcConnection conn)
        {
            using var cmd = new OdbcCommand(
                "SELECT COUNT(*) FROM SYS.TABLES " +
                "WHERE SCHEMA_NAME = CURRENT_SCHEMA AND TABLE_NAME = ?", conn);
            cmd.Parameters.AddWithValue("@p0", TableName);

            var result = cmd.ExecuteScalar();
            return Convert.ToInt32(result) > 0;
        }

        private void CreateTable(OdbcConnection conn)
        {
            string ddl =
                $"CREATE COLUMN TABLE \"{TableName}\" (" +
                "  \"ID\"                   NVARCHAR(36), " +
                "  \"JSON_ORIGINAL\"        NCLOB, " +
                "  \"DATA\"                 TIMESTAMP, " +
                "  \"AERONAVE\"             NVARCHAR(40), " +
                "  \"SERIE\"                INTEGER, " +
                "  \"DATA_DE_INTG\"         DATE   DEFAULT CURRENT_DATE, " +
                "  \"HORA_DE_INTG\"         TIME   DEFAULT CURRENT_TIME, " +
                "  \"STATUS\"               NVARCHAR(1), " +
                "  \"MSG_DE_PROCESSAMENTO\" NCLOB" +
                ")";

            using var cmd = new OdbcCommand(ddl, conn);
            cmd.ExecuteNonQuery();
        }
    }
}
