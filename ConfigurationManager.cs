namespace Proar.CadastroAeronaves.Worker.Integration
{
    /// <summary>
    /// Contrato do processador de arquivos JSON da pasta de integração.
    /// </summary>
    public interface IFileProcessor
    {
        /// <summary>
        /// Verifica a pasta de entrada e processa qualquer arquivo elegível encontrado.
        /// Operação idempotente: pode ser chamada sem efeitos colaterais se não houver arquivos.
        /// </summary>
        void ProcessPendingFiles();
    }
}
