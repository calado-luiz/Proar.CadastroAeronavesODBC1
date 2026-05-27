using System;
using System.Globalization;

namespace Proar.CadastroAeronaves.Worker.Integration.Normalization.DataCleaning
{
    /// <summary>
    /// Utilitários de limpeza de campos do JSON da ANAC.
    /// Reúne as transformações listadas na seção "Inconsistências e Melhorias Recomendadas"
    /// do documento de especificação, exceto as específicas a datas (ver DateNormalizer).
    ///
    /// Princípio: nunca lançar exceção — entradas inválidas viram NULL.
    /// Isso evita que um valor inesperado em um único campo invalide o registro inteiro.
    /// </summary>
    public static class FieldCleaner
    {
        /// <summary>
        /// Trata string vazia ("") ou whitespace puro como NULL e aplica Trim()
        /// para remover whitespace nas pontas. Item 3 e item 7 do documento.
        /// </summary>
        public static string? CleanString(string? value)
        {
            if (value == null) return null;
            string trimmed = value.Trim();
            return trimmed.Length == 0 ? null : trimmed;
        }

        /// <summary>
        /// Converte string numérica para int, lidando com:
        ///   - zeros à esquerda (ex: "004082" → 4082)
        ///   - strings vazias ou whitespace → null
        ///   - valores inválidos (não-numéricos) → null (sem exception)
        /// Item 1 do documento.
        /// </summary>
        public static int? ParseNullableInt(string? value)
        {
            string? cleaned = CleanString(value);
            if (cleaned == null) return null;

            if (int.TryParse(cleaned, NumberStyles.Integer, CultureInfo.InvariantCulture, out int result))
                return result;
            return null;
        }

        /// <summary>
        /// Converte string numérica para short (SMALLINT no banco).
        /// Mesma lógica de ParseNullableInt mas com faixa SMALLINT (-32768 a 32767).
        /// </summary>
        public static short? ParseNullableShort(string? value)
        {
            string? cleaned = CleanString(value);
            if (cleaned == null) return null;

            if (short.TryParse(cleaned, NumberStyles.Integer, CultureInfo.InvariantCulture, out short result))
                return result;
            return null;
        }

        /// <summary>
        /// Para campos como UF, DOCUMENTO, PERCENTUAL que aceitam "Indisponível" como
        /// valor especial (LGPD/estrangeiros). Mantém o valor como está — apenas
        /// aplica CleanString. Item 8 e item 10 do documento.
        /// </summary>
        public static string? CleanSpecialValueAware(string? value) => CleanString(value);

        /// <summary>
        /// Normaliza o valor para 1 char S/N + null. Usado em flags do operador
        /// (OPERACAO135, TRANSPREGULAR135, etc.).
        /// Aceita: "S", "N", "s", "n", null, vazio.
        /// Retorna em uppercase ou null para valores fora do esperado.
        /// </summary>
        public static string? CleanFlagSN(string? value)
        {
            string? cleaned = CleanString(value);
            if (cleaned == null) return null;

            string upper = cleaned.ToUpperInvariant();
            if (upper == "S" || upper == "N") return upper;
            return null;
        }
    }
}
