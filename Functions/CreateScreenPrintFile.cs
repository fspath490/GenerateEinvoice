using Azure.Messaging.ServiceBus;
using GenerateEinvoice.Interfaces;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace GenerateEinvoice.Functions;

public sealed class CreateScreenPrintFile
{
    private readonly ILogger<CreateScreenPrintFile> _logger;
    private readonly ICreateScreenPrintFileHandler _handler;

    public CreateScreenPrintFile(ILogger<CreateScreenPrintFile> logger, ICreateScreenPrintFileHandler handler)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _handler = handler ?? throw new ArgumentNullException(nameof(handler));
    }

    [Function(nameof(CreateScreenPrintFile))]
    public async Task Run(
        [ServiceBusTrigger("%ServiceBusQueueScreenPrintTrigger%", Connection = "ServiceBusConnection")]
        ServiceBusReceivedMessage message,
        ServiceBusMessageActions messageActions,
        FunctionContext functionContext)
    {
        // Avoid unnecessary work if the execution is already cancelled.
        var cancellationToken = functionContext?.CancellationToken ?? CancellationToken.None;
        if (cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Execution canceled before processing message ID: {MessageId}.", message?.MessageId);
            return;
        }

        try
        {
            ArgumentNullException.ThrowIfNull(messageActions);
            ArgumentNullException.ThrowIfNull(functionContext);

            _logger.LogInformation(
                "Processing message ID: {MessageId}, Content-Type: {ContentType}",
                message.MessageId,
                message.ContentType);

            await _handler.Handle(_logger, message, messageActions, functionContext).ConfigureAwait(false);

            _logger.LogInformation("Completed processing. Completing message ID: {MessageId}", message.MessageId);
            await messageActions.CompleteMessageAsync(message, cancellationToken).ConfigureAwait(false);

        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning("Processing canceled for message ID: {MessageId}.", message?.MessageId);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Unexpected error in CreateScreenPrintFile for message ID: {MessageId}. Abandoning message.",
                message?.MessageId);
        }
    }
}