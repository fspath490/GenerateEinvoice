using System.Text.Json.Serialization;

namespace GenerateEinvoice.Models
{
    public class ScreenPrintMessageContent
    {
        [JsonPropertyName("sessionId")]
        public required string SessionId { get; set; }
        [JsonPropertyName("fileName")]
        public required string FileName { get; set; }
    }
}
