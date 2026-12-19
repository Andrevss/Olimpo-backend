using System.Text.Json;
using System.Text.Json.Serialization;

namespace Olimpo.ProductAPI.Model.DTOs
{
    public class MercadoPagoNotification
    {
        public string Type { get; set; } = string.Empty;
        public string Action { get; set; } = string.Empty;
        public NotificationData? Data { get; set; }
    }

    public class NotificationData
    {
        // O MP às vezes manda o id como texto ("123") e às vezes como número (123).
        [JsonConverter(typeof(StringOrNumberConverter))]
        public string Id { get; set; } = string.Empty;
    }

    public class StringOrNumberConverter : JsonConverter<string>
    {
        public override string Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            return reader.TokenType switch
            {
                JsonTokenType.String => reader.GetString() ?? string.Empty,
                JsonTokenType.Number => reader.TryGetInt64(out var l) ? l.ToString() : reader.GetDouble().ToString(System.Globalization.CultureInfo.InvariantCulture),
                JsonTokenType.Null => string.Empty,
                _ => throw new JsonException($"Valor inesperado para id: {reader.TokenType}")
            };
        }

        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options)
            => writer.WriteStringValue(value);
    }
}
