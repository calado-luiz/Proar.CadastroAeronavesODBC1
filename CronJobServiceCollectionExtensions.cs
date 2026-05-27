namespace Proar.CadastroAeronaves.Worker.Integration.Normalization
{
    /// <summary>
    /// Contrato do normalizador de aeronaves: lê os registros pendentes da KEEP_ANAC_DADOS,
    /// parseia os JSONs, distribui os dados nas 3 tabelas normalizadas e atualiza o STATUS
    /// de cada linha ('C' em sucesso, 'E' em erro com mensagem).
    /// </summary>
    public interface IAeronavesNormalizer
    {
        /// <summary>
        /// Processa as linhas com STATUS='P' de uma execução específica.
        /// Uso típico: imediatamente após o INSERT de um novo arquivo.
        /// </summary>
        NormalizationResult NormalizePendingByExecutionId(string executionId);

        /// <summary>
        /// Processa TODAS as linhas com STATUS='P' atualmente na KEEP_ANAC_DADOS,
        /// independente de qual execução originou. Útil como rotina de retry para
        /// pendências que ficaram pelo caminho (ex: worker reiniciado no meio de
        /// uma normalização anterior).
        ///
        /// Em fluxo normal, executa rapidamente porque a tabela em geral não
        /// terá pendentes (todos viram 'C' ou 'E' no fluxo principal).
        /// </summary>
        NormalizationResult NormalizeAllPending();
    }

    /// <summary>
    /// Resumo do que foi feito pelo normalizador em uma execução.
    /// </summary>
    public record NormalizationResult(int Total, int Sucesso, int Erro);
}
