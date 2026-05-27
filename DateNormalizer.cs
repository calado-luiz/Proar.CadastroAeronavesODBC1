using System.Data.Odbc;

namespace Proar.CadastroAeronaves.Worker.SAP
{
    /// <summary>
    /// Contrato para conexão ODBC com o HANA. Driver: HDBODBC (vem com SAP HANA Client).
    /// Substitui a DI API em todas as operações de banco em alto volume (DDL, DML, SELECT)
    /// porque a DI API não suporta prepared statements e tem overhead alto por chamada.
    /// </summary>
    public interface IHanaOdbcConnection
    {
        /// <summary>
        /// Abre uma nova conexão ODBC ao HANA usando credenciais do WorkerSettings.
        /// O chamador deve dispor com 'using'.
        /// </summary>
        OdbcConnection Open();
    }
}
