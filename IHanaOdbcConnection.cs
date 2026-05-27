using System;

namespace Proar.CadastroAeronaves.Worker.SAP
{
    /// <summary>
    /// Parseia o valor do campo "Servidor HANA" (formato DI API) em componentes
    /// individuais usados pela connection string ODBC.
    ///
    /// Formatos aceitos:
    ///   - "host:porta"           → host, port, tenant=null
    ///   - "TENANT@host:porta"    → host, port, tenant="TENANT"
    /// </summary>
    public static class HanaServerStringParser
    {
        public sealed record HanaServerInfo(string Host, int Port, string? Tenant);

        public static HanaServerInfo Parse(string serverString)
        {
            if (string.IsNullOrWhiteSpace(serverString))
                throw new FormatException("Servidor HANA não pode ser vazio.");

            string? tenant = null;
            string hostPort = serverString;

            int atIndex = serverString.IndexOf('@');
            if (atIndex >= 0)
            {
                tenant = serverString.Substring(0, atIndex);
                hostPort = serverString.Substring(atIndex + 1);

                if (string.IsNullOrWhiteSpace(tenant))
                    throw new FormatException("Tenant (parte antes do '@') está vazio.");
            }

            int colonIndex = hostPort.IndexOf(':');
            if (colonIndex < 0)
                throw new FormatException(
                    $"Servidor HANA deve estar no formato 'host:porta' ou 'TENANT@host:porta'. Recebido: '{serverString}'.");

            string host = hostPort.Substring(0, colonIndex);
            string portStr = hostPort.Substring(colonIndex + 1);

            if (string.IsNullOrWhiteSpace(host))
                throw new FormatException("Host está vazio.");
            if (!int.TryParse(portStr, out int port))
                throw new FormatException($"Porta '{portStr}' não é um número válido.");

            return new HanaServerInfo(host, port, tenant);
        }
    }
}
