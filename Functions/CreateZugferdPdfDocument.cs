using Azure.Messaging.ServiceBus;
using GenerateInvoice.Interfaces;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace GenerateEinvoice;

public sealed class CreateZugferdPdfDocument
{
    private readonly ILogger<CreateZugferdPdfDocument> _logger;
    private readonly ICreateZugferdPdfDocumentHandler _handler;

    public CreateZugferdPdfDocument(
        ILogger<CreateZugferdPdfDocument> logger,
        ICreateZugferdPdfDocumentHandler handler)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _handler = handler ?? throw new ArgumentNullException(nameof(handler));
    }

    [Function(nameof(CreateZugferdPdfDocument))]
    public async Task Run(
        [ServiceBusTrigger("%ServiceBusQueueTrigger%", Connection = "ServiceBusConnection")]
        ServiceBusReceivedMessage message,
        ServiceBusMessageActions messageActions,
        FunctionContext context)
    {
        var cancellationToken = context?.CancellationToken ?? CancellationToken.None;
        if (cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Execution cancelled before handling message ID: {MessageId}.", message?.MessageId);
            return;
        }

        ArgumentNullException.ThrowIfNull(messageActions);
        ArgumentNullException.ThrowIfNull(context);

        _logger.LogInformation(
            "Starting processing for message ID: {MessageId}, Content-Type: {ContentType}",
            message.MessageId,
            message.ContentType);

        try
        {
            await _handler.Handle(_logger, message, messageActions, context).ConfigureAwait(false);

            _logger.LogInformation("Completed processing. Completing message ID: {MessageId}", message.MessageId);
            await messageActions.CompleteMessageAsync(message, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("Processing canceled for message ID: {MessageId}.", message.MessageId);
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failure processing message ID: {MessageId}. Abandoning.", message.MessageId);
        }
    }
}