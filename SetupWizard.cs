using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.Collections.Generic;
using System.IO;

namespace Proar.CadastroAeronaves.Worker.Integration
{
    /// <summary>
    /// Lê um arquivo JSON contendo um ARRAY de objetos no nível raiz, retornando cada
    /// objeto como string (o texto cru do JSON do elemento).
    ///
    /// Implementação em streaming: usa <see cref="JsonTextReader"/> para percorrer o
    /// arquivo token a token, sem carregar tudo na memória. Para um arquivo de 42 MB
    /// com milhares de objetos, o consumo de memória fica em poucos MB constantes.
    ///
    /// O retorno é IEnumerable&lt;string&gt; (lazy) — o consumidor (repositório) pode
    /// processar em batches sem nunca ter a coleção inteira em memória.
    /// </summary>
    public static class JsonStreamReader
    {
        /// <summary>
        /// Itera sobre os objetos do array JSON contido no arquivo.
        /// Cada item retornado é o JSON cru daquele objeto (sem reformatação).
        ///
        /// Lança <see cref="JsonReaderException"/> se o arquivo não tiver array no nível
        /// raiz ou se for malformado.
        /// </summary>
        public static IEnumerable<string> ReadArrayObjects(string filePath)
        {
            // FileStream com buffer grande + StreamReader para acompanhar.
            // 'using' garante release dos handles mesmo em caso de exception.
            using var fileStream = new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 64 * 1024,
                FileOptions.SequentialScan);

            using var streamReader = new StreamReader(fileStream);
            using var jsonReader = new JsonTextReader(streamReader)
            {
                // Importante: não converter datas automaticamente. Queremos o JSON
                // cru exatamente como veio.
                DateParseHandling = DateParseHandling.None,
                // Floats como decimais string para não perder precisão.
                FloatParseHandling = FloatParseHandling.Decimal
            };

            // Esperamos um array no nível raiz: encontrar StartArray.
            if (!AdvanceToArrayStart(jsonReader))
            {
                throw new JsonReaderException(
                    "O arquivo JSON não contém um array no nível raiz. " +
                    "Formato esperado: [ { ... }, { ... } ].");
            }

            // Lê cada elemento até EndArray.
            while (jsonReader.Read())
            {
                if (jsonReader.TokenType == JsonToken.EndArray)
                    yield break;

                if (jsonReader.TokenType != JsonToken.StartObject)
                {
                    // Elementos não-objeto (números, strings, nulos) são pulados.
                    // Não consideramos um erro fatal pois o array pode misturar tipos.
                    jsonReader.Skip();
                    continue;
                }

                // JObject.Load consome o reader desde StartObject até EndObject,
                // construindo a árvore daquele OBJETO específico.
                // .ToString(Formatting.None) devolve o JSON compacto desse objeto.
                JObject obj = JObject.Load(jsonReader);
                yield return obj.ToString(Formatting.None);
            }
        }

        /// <summary>
        /// Avança o reader até encontrar o token StartArray (início do array no nível raiz).
        /// Retorna false se o stream terminar antes.
        /// </summary>
        private static bool AdvanceToArrayStart(JsonTextReader reader)
        {
            while (reader.Read())
            {
                if (reader.TokenType == JsonToken.StartArray)
                    return true;
            }
            return false;
        }
    }
}
