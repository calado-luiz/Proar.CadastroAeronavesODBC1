using Microsoft.Extensions.Logging;
using Proar.CadastroAeronaves.Worker.Configuration;
using SAPbobsCOM;
using System;
using System.Runtime.InteropServices;

namespace Proar.CadastroAeronaves.Worker.SAP
{
    /// <summary>
    /// Implementação da conexão DI API com o SAP Business One.
    /// Lê as credenciais (já descriptografadas) de WorkerSettings e estabelece a conexão
    /// usando o tipo de servidor HANA.
    /// </summary>
    public sealed class SapConnection : ISapConnection
    {
        private readonly ILogger<SapConnection> _logger;
        private readonly object _lock = new();
        private Company? _company;
        private bool _disposed;

        public Company Company =>
            _company ?? throw new InvalidOperationException(
                "A conexão DI API não foi inicializada. Chame Connect() antes de usar.");

        public bool IsConnected => _company?.Connected == true;

        public SapConnection(ILogger<SapConnection> logger)
        {
            _logger = logger;
        }

        public bool Connect()
        {
            lock (_lock)
            {
                if (IsConnected)
                {
                    _logger.LogDebug("DI API já está conectada — reutilizando conexão existente.");
                    return true;
                }

                try
                {
                    _company ??= new Company();

                    _company.Server = WorkerSettings.GetHanaServer;
                    _company.CompanyDB = WorkerSettings.GetHanaDatabase;
                    _company.DbServerType = BoDataServerTypes.dst_HANADB;
                    _company.DbUserName = WorkerSettings.GetHanaUser;
                    _company.DbPassword = WorkerSettings.GetHanaPassword;
                    _company.UserName = WorkerSettings.GetSapUser;
                    _company.Password = WorkerSettings.GetSapPassword;
                    _company.language = BoSuppLangs.ln_Portuguese_Br;
                    _company.UseTrusted = false;

                    _logger.LogInformation(
                        "Conectando à DI API. " +
                        "Servidor=[{Server}] (len={ServerLen}), " +
                        "Database=[{Database}] (len={DbLen}), " +
                        "DbUser=[{DbUser}] (len={DbUserLen}), " +
                        "DbPassword=(len={DbPassLen}), " +
                        "SapUser=[{SapUser}] (len={SapUserLen}), " +
                        "SapPassword=(len={SapPassLen})",
                        _company.Server, _company.Server?.Length ?? 0,
                        _company.CompanyDB, _company.CompanyDB?.Length ?? 0,
                        _company.DbUserName, _company.DbUserName?.Length ?? 0,
                        _company.DbPassword?.Length ?? 0,
                        _company.UserName, _company.UserName?.Length ?? 0,
                        _company.Password?.Length ?? 0);

                    // Validação preventiva: se algum campo essencial está vazio,
                    // não tem como a DI API conectar. Aborta cedo com mensagem clara.
                    if (string.IsNullOrEmpty(_company.Server)
                        || string.IsNullOrEmpty(_company.CompanyDB)
                        || string.IsNullOrEmpty(_company.DbUserName)
                        || string.IsNullOrEmpty(_company.DbPassword)
                        || string.IsNullOrEmpty(_company.UserName)
                        || string.IsNullOrEmpty(_company.Password))
                    {
                        _logger.LogError(
                            "Um ou mais campos de conexão estão VAZIOS. " +
                            "Execute '--setup' novamente para preencher as credenciais, " +
                            "ou rode '--diagnose' para inspecionar a configuração.");
                        return false;
                    }

                    int result = _company.Connect();

                    if (result != 0)
                    {
                        var error = GetLastError();
                        _logger.LogError("Falha ao conectar DI API. {Error}", error);
                        return false;
                    }

                    _logger.LogInformation("Conexão DI API estabelecida com sucesso.");
                    return true;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Exceção inesperada ao conectar DI API.");
                    return false;
                }
            }
        }

        public bool EnsureConnection()
        {
            if (IsConnected) return true;
            return Connect();
        }

        public void Disconnect()
        {
            try
            {
                if (IsConnected)
                {
                    _company!.Disconnect();
                    _logger.LogInformation("DI API desconectada.");
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Erro ao desconectar DI API. Ignorando.");
            }
        }

        public string GetLastError()
        {
            if (_company == null) return "Company não inicializada.";
            _company.GetLastError(out int code, out string message);
            return $"Código {code}: {message}";
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            Disconnect();

            if (_company != null)
            {
                try { Marshal.ReleaseComObject(_company); }
                catch { /* ignorar erros de release */ }
                _company = null;
            }

            GC.SuppressFinalize(this);
        }
    }
}
