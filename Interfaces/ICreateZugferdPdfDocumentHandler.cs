using Azure.Messaging.ServiceBus;
using GenerateEinvoice;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Logging;

namespace GenerateInvoice.Interfaces
{
    public interface ICreateZugferdPdfDocumentHandler
    {
        /// <summary>
        /// Handles the processing of the Service Bus message and creates a ZUGFeRD PDF document.
        /// </summary>
        /// <param name="log">The logger instance.</param>
        /// <param name="serviceBusReceivedMessage">The received Service Bus message.</param>
        /// <param name="messageActions">The message actions instance.</param>
        /// <param name="functionContext">The function context instance.</param>
        /// <returns>A task that represents the asynchronous operation.</returns>
        Task Handle(ILogger<CreateZugferdPdfDocument> log, ServiceBusReceivedMessage serviceBusReceivedMessage, ServiceBusMessageActions messageActions, FunctionContext functionContext);
    }
}
