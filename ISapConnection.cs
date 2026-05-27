using System;
using System.Security.Cryptography;
using System.Text;

namespace Proar.CadastroAeronaves.Worker.Security
{
    /// <summary>
    /// Serviço de criptografia usando DPAPI (Data Protection API) do Windows.
    /// Escopo: LocalMachine - Funciona com qualquer conta de serviço, incluindo LocalSystem.
    /// </summary>
    public static class EncryptionService
    {
        private const string EncryptedPrefix = "ENCRYPTED:";

        // Salt adicional para maior segurança - específico desta aplicação
        private static readonly byte[] _entropy = Encoding.UTF8.GetBytes("ProarCadastroAeronavesWorker2026");

        /// <summary>
        /// Criptografa um texto usando DPAPI com escopo LocalMachine.
        /// </summary>
        /// <param name="plainText">Texto em plain text para criptografar</param>
        /// <returns>Texto criptografado com prefixo ENCRYPTED:</returns>
        public static string Encrypt(string plainText)
        {
            if (string.IsNullOrEmpty(plainText))
                return plainText;

            try
            {
                byte[] plainBytes = Encoding.UTF8.GetBytes(plainText);

                byte[] encryptedBytes = ProtectedData.Protect(
                    plainBytes,
                    _entropy,
                    DataProtectionScope.LocalMachine
                );

                string base64 = Convert.ToBase64String(encryptedBytes);
                return EncryptedPrefix + base64;
            }
            catch (CryptographicException ex)
            {
                throw new InvalidOperationException(
                    "Falha ao criptografar dados. Verifique permissões do sistema.",
                    ex
                );
            }
        }

        /// <summary>
        /// Descriptografa um texto criptografado com DPAPI.
        /// </summary>
        /// <param name="encryptedText">Texto criptografado com prefixo ENCRYPTED:</param>
        /// <returns>Texto descriptografado em plain text</returns>
        public static string Decrypt(string encryptedText)
        {
            if (string.IsNullOrEmpty(encryptedText))
                return encryptedText;

            // Se não tiver prefixo, retornar como está (retrocompatibilidade)
            if (!encryptedText.StartsWith(EncryptedPrefix))
                return encryptedText;

            try
            {
                string base64 = encryptedText.Substring(EncryptedPrefix.Length);
                byte[] encryptedBytes = Convert.FromBase64String(base64);

                byte[] plainBytes = ProtectedData.Unprotect(
                    encryptedBytes,
                    _entropy,
                    DataProtectionScope.LocalMachine
                );

                return Encoding.UTF8.GetString(plainBytes);
            }
            catch (CryptographicException ex)
            {
                throw new InvalidOperationException(
                    $"Falha ao descriptografar dados. O valor pode ter sido criptografado em outra máquina. Erro: {ex.Message}",
                    ex
                );
            }
            catch (FormatException ex)
            {
                throw new InvalidOperationException(
                    "Formato de dados criptografados inválido. O valor pode estar corrompido.",
                    ex
                );
            }
        }

        /// <summary>
        /// Verifica se um texto está criptografado.
        /// </summary>
        public static bool IsEncrypted(string text)
        {
            return !string.IsNullOrEmpty(text) && text.StartsWith(EncryptedPrefix);
        }
    }
}
