using SAPbobsCOM;
using System;

namespace Proar.CadastroAeronaves.Worker.SAP
{
    /// <summary>
    /// Contrato de gerenciamento da conexão DI API com o SAP Business One.
    /// Encapsula a obtenção/liberação da Company COM e a recuperação do último erro.
    /// </summary>
    public interface ISapConnection : IDisposable
    {
        /// <summary>Instância da Company DI API (válida apenas quando IsConnected = true).</summary>
        Company Company { get; }

        /// <summary>Indica se a conexão está ativa.</summary>
        bool IsConnected { get; }

        /// <summary>
        /// Estabelece a conexão DI API com base nas credenciais salvas (HANA + usuário SAP).
        /// Implementação deve ser idempotente: se já conectada, retorna true sem reconectar.
        /// </summary>
        bool Connect();

        /// <summary>Garante que a conexão esteja ativa, tentando reconectar se necessário.</summary>
        bool EnsureConnection();

        /// <summary>Desconecta da DI API, se conectada.</summary>
        void Disconnect();

        /// <summary>Obtém a descrição do último erro reportado pela Company.</summary>
        string GetLastError();
    }
}
