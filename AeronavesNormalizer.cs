using Microsoft.Extensions.Logging;
using System;
using System.Data.Odbc;

namespace Proar.CadastroAeronaves.Worker.SAP.Schema
{
    /// <summary>
    /// Cria via ODBC as 3 tabelas relacionais conforme seções 7.2-7.4 do documento:
    ///   ANAC_AERONAVE       — cabeçalho (28 campos do JSON + id_exec). PK = marca.
    ///   ANAC_PROPRIETARIO   — N por aeronave. PK surrogate IDENTITY.
    ///   ANAC_OPERADOR       — N por aeronave. PK surrogate IDENTITY + 7 flags.
    ///
    /// Convenções:
    ///   - Nomes snake_case minúsculo.
    ///   - Sem prefixo KEEP_ por decisão do cliente (apesar do risco em upgrades SBO).
    ///   - Coluna id_exec carrega o GUID da execução do worker (estratégia de cleanup).
    /// </summary>
    public sealed class AeronavesSchemaInitializer : ISchemaInitializer
    {
        public const string TableAeronave     = "ANAC_AERONAVE";
        public const string TableProprietario = "ANAC_PROPRIETARIO";
        public const string TableOperador     = "ANAC_OPERADOR";

        private readonly IHanaOdbcConnection _hana;
        private readonly ILogger<AeronavesSchemaInitializer> _logger;

        public AeronavesSchemaInitializer(
            IHanaOdbcConnection hana,
            ILogger<AeronavesSchemaInitializer> logger)
        {
            _hana = hana;
            _logger = logger;
        }

        public bool EnsureSchema()
        {
            try
            {
                using var conn = _hana.Open();

                EnsureTable(conn, TableAeronave,     CreateAeronaveDdl);
                EnsureTable(conn, TableProprietario, CreateProprietarioDdl);
                EnsureTable(conn, TableOperador,     CreateOperadorDdl);
                return true;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Erro inesperado ao garantir schema das tabelas de aeronaves.");
                return false;
            }
        }

        private void EnsureTable(OdbcConnection conn, string tableName, Func<string> ddlBuilder)
        {
            if (TableExists(conn, tableName))
            {
                _logger.LogInformation("Tabela {Table} já existe — nenhuma ação necessária.", tableName);
                return;
            }

            _logger.LogInformation("Tabela {Table} não encontrada. Criando...", tableName);

            using var cmd = new OdbcCommand(ddlBuilder(), conn);
            cmd.ExecuteNonQuery();

            _logger.LogInformation("Tabela {Table} criada com sucesso.", tableName);
        }

        private bool TableExists(OdbcConnection conn, string tableName)
        {
            using var cmd = new OdbcCommand(
                "SELECT COUNT(*) FROM SYS.TABLES " +
                "WHERE SCHEMA_NAME = CURRENT_SCHEMA AND TABLE_NAME = ?", conn);
            cmd.Parameters.AddWithValue("@p0", tableName);
            return Convert.ToInt32(cmd.ExecuteScalar()) > 0;
        }

        // ---------------------------------------------------------------
        // DDL
        // ---------------------------------------------------------------

        private static string CreateAeronaveDdl()
        {
            return
                $"CREATE COLUMN TABLE \"{TableAeronave}\" (" +
                "  \"id_exec\"                   NVARCHAR(36), " +
                "  \"marca\"                     VARCHAR(5)   NOT NULL, " +
                "  \"nr_cert_matricula\"         VARCHAR(10), " +
                "  \"nr_serie\"                  VARCHAR(20), " +
                "  \"cd_tipo\"                   VARCHAR(10), " +
                "  \"ds_modelo\"                 VARCHAR(40), " +
                "  \"nm_fabricante\"             VARCHAR(60), " +
                "  \"cd_cls\"                    CHAR(3), " +
                "  \"nr_pmd\"                    INTEGER, " +
                "  \"cd_tipo_icao\"              VARCHAR(6), " +
                "  \"nr_tripulacao_min\"         SMALLINT, " +
                "  \"nr_passageiros_max\"        SMALLINT, " +
                "  \"nr_assentos\"               SMALLINT, " +
                "  \"nr_ano_fabricacao\"         SMALLINT, " +
                "  \"tp_motor\"                  VARCHAR(25), " +
                "  \"qt_motor\"                  SMALLINT, " +
                "  \"tp_pouso\"                  VARCHAR(25), " +
                "  \"dt_validade_cva\"           VARCHAR(10), " +
                "  \"dt_validade_ca\"            VARCHAR(10), " +
                "  \"dt_matricula\"              TIMESTAMP, " +
                "  \"tp_ca\"                     VARCHAR(12), " +
                "  \"cd_proposito_cave\"         VARCHAR(15), " +
                "  \"cf_operacional\"            VARCHAR(12), " +
                "  \"ds_categoria_homologacao\"  VARCHAR(20), " +
                "  \"dt_canc\"                   VARCHAR(10), " +
                "  \"ds_motivo_canc\"            VARCHAR(30), " +
                "  \"cd_interdicao\"             VARCHAR(8)   NOT NULL, " +
                "  \"ds_gravame\"                VARCHAR(600) NOT NULL, " +
                "  \"tp_operador\"               VARCHAR(30), " +
                "  PRIMARY KEY (\"marca\")" +
                ")";
        }

        private static string CreateProprietarioDdl()
        {
            return
                $"CREATE COLUMN TABLE \"{TableProprietario}\" (" +
                "  \"id\"              BIGINT GENERATED ALWAYS AS IDENTITY, " +
                "  \"id_exec\"         NVARCHAR(36), " +
                "  \"marca_aeronave\"  VARCHAR(5)   NOT NULL, " +
                "  \"nome\"            VARCHAR(200) NOT NULL, " +
                "  \"documento\"       VARCHAR(20), " +
                "  \"percentual\"      VARCHAR(12), " +
                "  \"uf\"              VARCHAR(15), " +
                "  \"ordem\"           SMALLINT     NOT NULL, " +
                "  PRIMARY KEY (\"id\")" +
                ")";
        }

        private static string CreateOperadorDdl()
        {
            return
                $"CREATE COLUMN TABLE \"{TableOperador}\" (" +
                "  \"id\"                    BIGINT GENERATED ALWAYS AS IDENTITY, " +
                "  \"id_exec\"               NVARCHAR(36), " +
                "  \"marca_aeronave\"        VARCHAR(5)   NOT NULL, " +
                "  \"nome\"                  VARCHAR(200) NOT NULL, " +
                "  \"documento\"             VARCHAR(20), " +
                "  \"uf\"                    VARCHAR(15), " +
                "  \"operacao_135\"          CHAR(1), " +
                "  \"transp_regular_135\"    CHAR(1), " +
                "  \"autorizacao_pmac_135\"  CHAR(1), " +
                "  \"operacao_121\"          CHAR(1), " +
                "  \"transp_regular_121\"    CHAR(1), " +
                "  \"autorizacao_pmac_121\"  CHAR(1), " +
                "  \"sae\"                   CHAR(1), " +
                "  \"aut_hist_rut\"          VARCHAR(15), " +
                "  \"ordem\"                 SMALLINT     NOT NULL, " +
                "  PRIMARY KEY (\"id\")" +
                ")";
        }
    }
}
