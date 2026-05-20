using System.Text.Json.Serialization;

namespace GenerateEinvoice.Models
{
    public class IncomingServiceBusMessageModel
    {
        [JsonPropertyName("storageAccountName")]
        public string StorageAccountName { get; set; } = default!;

        [JsonPropertyName("containerName")]
        public string ContainerName { get; set; } = default!;

        [JsonPropertyName("blobPath")]
        public string BlobPath { get; set; } = default!;

        [JsonPropertyName("blobName")]
        public string BlobName { get; set; } = default!;

        [JsonPropertyName("eventTime")]
        public string EventTime { get; set; } = default!;
    }
}
