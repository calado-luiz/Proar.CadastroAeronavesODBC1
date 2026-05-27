using Microsoft.Extensions.Logging;
using Proar.CadastroAeronaves.Worker.Configuration;
using System;
using System.Data.Odbc;

namespace Proar.CadastroAeronaves.Worker.SAP
{
    /// <summary>
    /// Implementação ODBC. Monta a connection string a partir dos valores em WorkerSettings,
    /// tratando o formato HANA multi-tenant (TENANT@host:porta) que vimos na instalação SAP B1.
    ///
    /// Driver usado: HDBODBC (instalado junto com o SAP HANA Client).
    /// </summary>
    public sealed class HanaOdbcConnection : IHanaOdbcConnection
    {
        private readonly ILogger<HanaOdbcConnection> _logger;

        public HanaOdbcConnection(ILogger<HanaOdbcConnection> logger)
        {
            _logger = logger;
        }

        public OdbcConnection Open()
        {
            string connectionString = BuildConnectionString();

            _logger.LogDebug("Abrindo conexão ODBC ao HANA...");

            var connection = new OdbcConnection(connectionString);
            try
            {
                connection.Open();
                _logger.LogDebug("Conexão ODBC aberta com sucesso.");
                return connection;
            }
            catch
            {
                connection.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Constrói a connection string ODBC.
        ///
        /// Parâmetros HDBODBC:
        ///   - SERVERNODE: host:porta do indexserver HANA.
        ///   - DATABASENAME: nome da tenant (obrigatório em HANA MDC).
        ///   - UID/PWD: credenciais do banco.
        ///   - CURRENTSCHEMA: schema padrão para resolução de nomes não-qualificados.
        ///   - ENCRYPT/sslValidateCertificate: TLS desativado por padrão para ambiente interno.
        /// </summary>
        private static string BuildConnectionString()
        {
            string serverString = WorkerSettings.GetHanaServer;
            var parsed = HanaServerStringParser.Parse(serverString);

            string baseStr =
                "Driver={HDBODBC};" +
                $"SERVERNODE={parsed.Host}:{parsed.Port};" +
                $"UID={WorkerSettings.GetHanaUser};" +
                $"PWD={WorkerSettings.GetHanaPassword};" +
                $"CURRENTSCHEMA={WorkerSettings.GetHanaDatabase};";

            if (!string.IsNullOrEmpty(parsed.Tenant))
            {
                baseStr += $"DATABASENAME={parsed.Tenant};";
            }

            return baseStr;
        }
    }
}
