using System.Globalization;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json.Serialization;

namespace StellarWorks.Core
{
    internal static class JsonData
    {
        private static readonly DefaultContractResolver Contracts = new DataContracts();
        private static readonly JsonLoadSettings LoadSettings = new()
        {
            DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error
        };

        internal static JsonSerializer Serializer() => JsonSerializer.Create(new JsonSerializerSettings
        {
            ContractResolver = Contracts,
            TypeNameHandling = TypeNameHandling.None,
            MetadataPropertyHandling = MetadataPropertyHandling.Ignore,
            MissingMemberHandling = MissingMemberHandling.Error,
            DateParseHandling = DateParseHandling.None,
            Culture = CultureInfo.InvariantCulture,
            MaxDepth = 64
        });

        internal static JObject ParseObject(string text)
        {
            using var reader = new JsonTextReader(new StringReader(text))
            {
                DateParseHandling = DateParseHandling.None,
                MaxDepth = 64
            };
            var result = JObject.Load(reader, LoadSettings);
            if (reader.Read())
            {
                throw new JsonSerializationException("Unexpected data after the JSON object.");
            }
            return result;
        }

        internal static string Encode(object? value)
        {
            using var text = new StringWriter(CultureInfo.InvariantCulture);
            using var writer = new JsonTextWriter(text);
            Serializer().Serialize(writer, value);
            writer.Flush();
            return text.ToString();
        }

        internal static T Decode<T>(string json)
        {
            using var reader = new JsonTextReader(new StringReader(json));
            return Serializer().Deserialize<T>(reader)!;
        }

        internal static JToken Canonical(JToken token) => token switch
        {
            JObject value => new JObject(value.Properties().OrderBy(property => property.Name, StringComparer.Ordinal)
                .Select(property => new JProperty(property.Name, Canonical(property.Value)))),
            JArray value => new JArray(value.Select(Canonical)),
            _ => token.DeepClone()
        };

        private sealed class DataContracts : DefaultContractResolver
        {
            protected override JsonContract CreateContract(Type objectType)
            {
                var assembly = objectType.Assembly.GetName().Name ?? "";
                if (assembly.StartsWith("UnityEngine", StringComparison.Ordinal) ||
                    assembly is "Ships" or "Ships.Interface" or "WorldTracking" or "WorldTracking.Interface" or
                        "Players" or "Players.Interface" or "Items.Model" or "Assembly-CSharp" or "FishNet.Runtime")
                {
                    throw new JsonSerializationException($"Use a data value instead of {objectType.FullName}.");
                }

                return base.CreateContract(objectType);
            }
        }
    }
}
