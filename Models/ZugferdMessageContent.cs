using System.Text.Json.Serialization;

namespace GenerateEinvoice.Models
{
    public class ZugferdMessageContent
    {
        [JsonPropertyName("xmlContent")]
        public required string XmlContent { get; set; }

        [JsonPropertyName("baseFilename")]
        public required string BaseFilename { get; set; }

        [JsonPropertyName("deleteXmlFile")]
        public required string DeleteXmlFile { get; set; }

        [JsonPropertyName("deletePdfFile")]
        public required string DeletePdfFile { get; set; }
    }
}
