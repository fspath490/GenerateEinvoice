using Azure.Messaging.ServiceBus;
using Azure.Storage.Blobs;
using GenerateEinvoice.Functions;
using GenerateEinvoice.Interfaces;
using GenerateEinvoice.Models;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Text.Json;

namespace GenerateEinvoice.Handlers;

public sealed class CreateScreenPrintFileHandler : ICreateScreenPrintFileHandler
{
    private readonly BlobContainerClient _containerClient;
    private readonly Lazy<Task> _ensureContainerExists;
    private readonly JsonSerializerOptions _serializerOptions = new(JsonSerializerDefaults.Web);

    private readonly struct FileContent
    {
        public FileContent(string fileName, string sessionId)
        {
            FileName = fileName;
            SessionId = sessionId;
        }
        public string FileName { get; }
        public string SessionId { get; }
    }

    public CreateScreenPrintFileHandler(
        IOptions<ScreenPrintHandlerOptions> screenPrintHandlerOptions,
        [FromKeyedServices(StorageAccountKey.Interfaces)] BlobServiceClient blobServiceClientInterfaces)
    {
        if (screenPrintHandlerOptions is null) throw new ArgumentNullException(nameof(screenPrintHandlerOptions));
        if (blobServiceClientInterfaces is null) throw new ArgumentNullException(nameof(blobServiceClientInterfaces));

        var optionsValue = screenPrintHandlerOptions.Value ?? throw new ArgumentNullException(nameof(screenPrintHandlerOptions.Value));
        _containerClient = blobServiceClientInterfaces.GetBlobContainerClient(optionsValue.JsonFilesForScreenPrintContainerName);

        // Lazily ensure container existence only once across all executions.
        _ensureContainerExists = new Lazy<Task>(() => _containerClient.CreateIfNotExistsAsync());
    }

    public async Task Handle(
        ILogger<CreateScreenPrintFile> log,
        ServiceBusReceivedMessage serviceBusReceivedMessage,
        ServiceBusMessageActions messageActions,
        FunctionContext functionContext)
    {
        var cancellationToken = functionContext?.CancellationToken ?? CancellationToken.None;

        try
        {
            if (!serviceBusReceivedMessage.ApplicationProperties.TryGetValue("InvoiceId", out var invoiceIdObj) ||
                invoiceIdObj is not string invoiceId ||
                invoiceId.Length == 0)
            {
                log.LogError("Missing or invalid 'InvoiceId' application property.");
                await messageActions.DeadLetterMessageAsync(serviceBusReceivedMessage).ConfigureAwait(false);
                return;
            }

            var sessionId = serviceBusReceivedMessage.ReplyToSessionId;
            if (string.IsNullOrEmpty(sessionId))
            {
                log.LogWarning("Service Bus message is missing a SessionId.");
            }

            log.LogInformation("Processing message with FileName: {FileName} SessionId: {SessionId}", invoiceId, sessionId);

            // Ensure container exists once (network call avoided after first success).
            await _ensureContainerExists.Value.ConfigureAwait(false);

            var blobClient = _containerClient.GetBlobClient(invoiceId + ".json");

            // Serialize directly to UTF8 bytes
            var payloadBytes = JsonSerializer.SerializeToUtf8Bytes(new FileContent(invoiceId, sessionId), _serializerOptions);

            // Upload using BinaryData
            await blobClient.UploadAsync(BinaryData.FromBytes(payloadBytes), overwrite: true, cancellationToken).ConfigureAwait(false);

            log.LogInformation("Uploaded JSON file {FileName} to container {ContainerName}.", blobClient.Name, _containerClient.Name);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogError(ex, "Error while processing screen print file.");
            await messageActions.DeadLetterMessageAsync(serviceBusReceivedMessage).ConfigureAwait(false);
        }
    }
}
