using Azure.Data.Tables;
using Azure.Messaging.ServiceBus;
using Azure.Storage.Blobs;
using Azure.Storage.Files.Shares;
using Azure.Storage.Files.Shares.Models;
using GenerateEinvoice.Models;
using GenerateInvoice.Interfaces;
using iText.Kernel.Pdf;
using iText.Kernel.Pdf.Filespec;
using iText.Kernel.XMP;
using iText.Pdfa;
using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Text.Json;
using System.Text;
using System.Xml.Linq;

namespace GenerateEinvoice.Handlers
{
    public class CreateZugferdPdfDocumentHandler : ICreateZugferdPdfDocumentHandler
    {
        private readonly TableServiceClient _tableServiceClient;
        private readonly BlobServiceClient _blobServiceClientInterfaces;
        private readonly BlobServiceClient _blobServiceClientScreenPrint;
        private readonly ServiceBusClient _serviceBusClientInterfaces;
        private readonly ServiceBusClient _serviceBusClientAdvancedForms;
        private readonly ShareServiceClient _shareServiceClient;
        private readonly ZugferdHandlerOptions _options;

        public CreateZugferdPdfDocumentHandler(TableServiceClient tableServiceClient, IOptions<ZugferdHandlerOptions> zugferdHandlerOptions, ShareServiceClient shareServiceClient,
                        [FromKeyedServices(StorageAccountKey.Interfaces)] BlobServiceClient blobServiceClientInterfaces,
                        [FromKeyedServices(StorageAccountKey.ScreenPrint)] BlobServiceClient blobServiceClientScreenPrint,
                        [FromKeyedServices(ServiceBusKey.ScreenPrint)] ServiceBusClient serviceBusClientScreenPrint,
                        [FromKeyedServices(ServiceBusKey.Interfaces)] ServiceBusClient serviceBusClientInterfaces)
        {
            _tableServiceClient = tableServiceClient ?? throw new ArgumentNullException(nameof(tableServiceClient));
            _blobServiceClientInterfaces = blobServiceClientInterfaces ?? throw new ArgumentNullException(nameof(blobServiceClientInterfaces));
            _blobServiceClientScreenPrint = blobServiceClientScreenPrint ?? throw new ArgumentNullException(nameof(blobServiceClientScreenPrint));
            _serviceBusClientInterfaces = serviceBusClientInterfaces ?? throw new ArgumentNullException(nameof(serviceBusClientInterfaces));
            _serviceBusClientAdvancedForms = serviceBusClientScreenPrint ?? throw new ArgumentNullException(nameof(serviceBusClientScreenPrint));
            _shareServiceClient = shareServiceClient ?? throw new ArgumentNullException(nameof(shareServiceClient));
            _options = zugferdHandlerOptions?.Value ?? throw new ArgumentNullException(nameof(zugferdHandlerOptions));
        }

        public async Task Handle(ILogger<CreateZugferdPdfDocument> log, ServiceBusReceivedMessage serviceBusReceivedMessage, ServiceBusMessageActions messageActions, FunctionContext functionContext)
        {
            if (serviceBusReceivedMessage == null)
            {
                throw new ArgumentNullException(nameof(serviceBusReceivedMessage));
            }

            log.LogInformation("Handling ServiceBusReceivedMessage: {MessageId}", serviceBusReceivedMessage.MessageId);

            string localPdfPath = Path.GetTempFileName();
            string localIccPath = Path.GetTempFileName();
            string localOutputPath = Path.GetTempFileName();

            try
            {
                var rawBody = Encoding.UTF8.GetString(serviceBusReceivedMessage.Body);
                var incomingModel = JsonSerializer.Deserialize<IncomingServiceBusMessageModel>(rawBody);

                if (incomingModel == null)
                {
                    log.LogError("Failed to deserialize IncomingServiceBusMessageModel for MessageId: {MessageId}", serviceBusReceivedMessage.MessageId);
                    throw new InvalidOperationException("IncomingServiceBusMessageModel is null after deserialization.");
                }

                // Lade ZugferdMessageContent JSON über Blob-Link / Pfad
                var messageBody = await DownloadZugferdMessageContentAsync(incomingModel, log);

                if (string.IsNullOrWhiteSpace(messageBody.XmlContent))
                {
                    log.LogError("XmlContent fehlt im geladenen ZugferdMessageContent für BaseFilename='{BaseFilename}'", messageBody.BaseFilename);
                    throw new InvalidOperationException("XmlContent ist leer.");
                }

                var decodedBytes = Convert.FromBase64String(messageBody.XmlContent);

                log.LogInformation("Starting download of files from Blob Storage.");
                await DownloadFilesFromBlobStorage(messageBody.BaseFilename, localPdfPath, log);

                // Download the ICC profile from Azure File Share
                await DownloadIccProfile(localIccPath, log);

                // Create the ZUGFeRD PDF
                log.LogInformation("Starting creation of ZUGFeRD PDF.");
                await CreateZugferdPdf(localPdfPath, localIccPath, localOutputPath, decodedBytes, log);

                // Upload the processed PDF to Azure BlobStorage
                log.LogInformation("Starting upload of processed PDF.");
                string uploadedPdfUrl = await UploadProcessedPdf(localOutputPath, log, messageBody.BaseFilename, _options.GeneratedZugferdDocumentsContainerName);

                // Send message to AdvancedForms Service Bus Queue
                log.LogInformation("Sending message to response queue.");
                await SendMessageToQueueAsync(uploadedPdfUrl, messageBody.BaseFilename);


                // Send message to delete original files
                log.LogInformation("Sending delete message to response queue.");
                await SendMessageToQueueForDeleteAsync(messageBody.DeleteXmlFile, messageBody.DeletePdfFile);
                log.LogInformation("Delete message sent");


                //Download JSON file for Screen Print
                var screenPrintContent = await DownloadJsonFileFromBlobStorageForScreenPrint(messageBody.BaseFilename, log);

                // Send ZUGFeRD document to AdvancedForms for Screen Print
                await SendZugferdDocumentToScreenPrint(screenPrintContent.SessionId, screenPrintContent.FileName, localOutputPath, log);
                log.LogInformation("ZUGFeRD document sent to AdvancedForms for Screen Print.");

                log.LogInformation("Successfully processed message: {MessageId}", serviceBusReceivedMessage.MessageId);
            }
            catch (Exception ex)
            {
                log.LogError(ex, "An error occurred while processing message {MessageId}: {ErrorMessage}", serviceBusReceivedMessage.MessageId, ex.Message);
                await messageActions.DeadLetterMessageAsync(serviceBusReceivedMessage);
                throw;
            }
            finally
            {
                // Clean up temporary files
                if (File.Exists(localPdfPath)) File.Delete(localPdfPath);
                if (File.Exists(localIccPath)) File.Delete(localIccPath);
                if (File.Exists(localOutputPath)) File.Delete(localOutputPath);
            }
        }

        private async Task<ZugferdMessageContent> DownloadZugferdMessageContentAsync(IncomingServiceBusMessageModel incomingModel, ILogger log)
        {
            if (incomingModel == null) throw new ArgumentNullException(nameof(incomingModel));
            if (string.IsNullOrWhiteSpace(incomingModel.ContainerName))
                throw new ArgumentException("ContainerName darf nicht leer sein.", nameof(incomingModel.ContainerName));
            if (string.IsNullOrWhiteSpace(incomingModel.BlobPath))
                throw new ArgumentException("BlobPath darf nicht leer sein.", nameof(incomingModel.BlobPath));

            var containerClient = _blobServiceClientInterfaces.GetBlobContainerClient(incomingModel.ContainerName);

            string relativeBlobPath = incomingModel.BlobPath;
            if (Uri.TryCreate(incomingModel.BlobPath, UriKind.Absolute, out var uri) && uri.Scheme.StartsWith("http"))
            {
                var absolutePath = uri.AbsolutePath.Trim('/');
                var segments = absolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
                var containerIndex = Array.FindIndex(segments, s => s.Equals(containerClient.Name, StringComparison.OrdinalIgnoreCase));
                if (containerIndex >= 0 && containerIndex < segments.Length - 1)
                {
                    relativeBlobPath = string.Join('/', segments[(containerIndex + 1)..]);
                }
            }

            log.LogInformation("Downloading ZUGFeRD JSON blob '{Blob}' from container '{Container}'.", relativeBlobPath, containerClient.Name);

            var blobClient = containerClient.GetBlobClient(incomingModel.BlobName);
            if (!await blobClient.ExistsAsync().ConfigureAwait(false))
            {
                log.LogError("Blob '{Blob}' not found in container '{Container}'.", relativeBlobPath, containerClient.Name);
                throw new FileNotFoundException($"Blob '{relativeBlobPath}' nicht gefunden in Container '{containerClient.Name}'.");
            }

            var response = await blobClient.DownloadContentAsync().ConfigureAwait(false);
            var jsonContent = response.Value.Content.ToString();

            var zugferdContent = JsonSerializer.Deserialize<ZugferdMessageContent>(jsonContent);
            if (zugferdContent == null)
            {
                log.LogError("Failed to deserialize ZugferdMessageContent from blob '{Blob}'.", relativeBlobPath);
                throw new InvalidOperationException("Deserialisierung ZugferdMessageContent fehlgeschlagen.");
            }

            log.LogInformation("ZUGFeRD JSON geladen: BaseFilename={BaseFilename}", zugferdContent.BaseFilename);
            return zugferdContent;
        }

        private async Task DownloadFilesFromBlobStorage(string fileBaseName, string localPdfPath, ILogger log)
        {
            ArgumentNullException.ThrowIfNull(fileBaseName);
            ArgumentNullException.ThrowIfNull(localPdfPath);
            ArgumentNullException.ThrowIfNull(log);

            var fileName = fileBaseName + ".pdf";
            log.LogInformation("Downloading document from Blob Storage: {DocumentRef}", fileBaseName);

            var blobContainer = _blobServiceClientInterfaces.GetBlobContainerClient(_options.OriginalPDFDocumentsContainerName);
            var blobClient = blobContainer.GetBlobClient(fileName);

            // Retry: it may take a short time until the blob is available (eventual consistency / async upload pipeline)
            const int maxAttempts = 6;
            var delay = TimeSpan.FromSeconds(1);

            for (var attempt = 1; attempt <= maxAttempts; attempt++)
            {
                try
                {
                    if (!await blobClient.ExistsAsync().ConfigureAwait(false))
                    {
                        throw new FileNotFoundException($"Blob '{fileName}' is not available yet.");
                    }

                    await blobClient.DownloadToAsync(localPdfPath).ConfigureAwait(false);
                    break;
                }
                catch (Exception ex) when (attempt < maxAttempts && IsTransientBlobReadError(ex))
                {
                    log.LogWarning(ex,
                        "PDF blob not available yet. Attempt {Attempt}/{MaxAttempts}. Waiting {Delay} before retry. Blob='{BlobName}', Container='{ContainerName}'.",
                        attempt, maxAttempts, delay, fileName, blobContainer.Name);

                    await Task.Delay(delay).ConfigureAwait(false);
                    delay = TimeSpan.FromMilliseconds(Math.Min(delay.TotalMilliseconds * 2, 8000));
                }
            }

            log.LogInformation("Document downloaded from Blob Storage to local path: {LocalPdfPath}", localPdfPath);

            // Upload the same file to Azure File Share (side-effect preserved) without re-downloading the blob
            var share = _shareServiceClient.GetShareClient(_options.FileShareName);
            var pdfDirectory = share.GetDirectoryClient(_options.DirectoryNameOriginalPdf);
            await pdfDirectory.CreateIfNotExistsAsync().ConfigureAwait(false);

            var pdfFileClient = pdfDirectory.GetFileClient(fileName);

            using (var localPdfReadStream = File.OpenRead(localPdfPath))
            {
                await pdfFileClient.CreateAsync(localPdfReadStream.Length).ConfigureAwait(false);
                await pdfFileClient.UploadAsync(localPdfReadStream).ConfigureAwait(false);
            }

            log.LogInformation("Document uploaded to Azure File Share from local copy.");
        }

        private static bool IsTransientBlobReadError(Exception ex)
        {
            return ex is FileNotFoundException
                || ex is Azure.RequestFailedException rfe && (rfe.Status == 404 || rfe.Status == 408 || rfe.Status == 429 || rfe.Status >= 500)
                || ex is IOException;
        }

        private async Task<ScreenPrintMessageContent> DownloadJsonFileFromBlobStorageForScreenPrint(string fileBaseName, ILogger log)
        {
            ArgumentNullException.ThrowIfNull(fileBaseName);
            ArgumentNullException.ThrowIfNull(log);

            var fileName = fileBaseName + ".json";
            log.LogInformation("Downloading document from Blob Storage: {DocumentRef}", fileBaseName);

            var blobContainer = _blobServiceClientInterfaces.GetBlobContainerClient(_options.JsonFilesForScreenPrintContainerName);
            var blobClient = blobContainer.GetBlobClient(fileName);

            var response = await blobClient.DownloadContentAsync();
            var jsonContent = response.Value.Content.ToString();

            var screenPrintContent = JsonSerializer.Deserialize<ScreenPrintMessageContent>(jsonContent);
            if (screenPrintContent == null)
            {
                log.LogError("Failed to deserialize screen print JSON for {FileBaseName}", fileBaseName);
                throw new InvalidOperationException("Screen print JSON content is null or invalid after deserialization.");
            }

            return screenPrintContent;
        }

        private async Task DownloadIccProfile(string localIccPath, ILogger log)
        {
            log.LogInformation("Downloading ICC profile from Azure File Share.");
            var share = _shareServiceClient.GetShareClient(_options.FileShareName);
            ShareDirectoryClient profileDirectory = share.GetDirectoryClient(_options.IccProfileDirectoryName);
            ShareFileClient iccProfileFileClient = profileDirectory.GetFileClient(_options.IccProfileFileName);

            using (FileStream iccStream = File.OpenWrite(localIccPath))
            {
                ShareFileDownloadInfo iccDownloadInfo = await iccProfileFileClient.DownloadAsync();
                await iccDownloadInfo.Content.CopyToAsync(iccStream);
            }

            log.LogInformation("ICC profile downloaded to local path: {LocalIccPath}", localIccPath);
        }

        private Task CreateZugferdPdf(string localPdfPath, string localIccPath, string localOutputPath, byte[] decodedBytes, ILogger log)
        {
            log.LogInformation("Creating ZUGFeRD PDF.");

            return Task.Run(() =>
            {
                // 1. Conformance Level aus XML lesen (verpflichtend für valide Factur-X)
                var conformanceLevel = ExtractConformanceLevelFromXml(decodedBytes, log);

                using FileStream pdfFileStream = File.OpenRead(localPdfPath);
                using FileStream iccFileStream = File.OpenRead(localIccPath);
                using FileStream outputStream = File.Open(localOutputPath, FileMode.Create, FileAccess.ReadWrite);
                using PdfWriter writer = new PdfWriter(outputStream);
                using PdfADocument pdfADoc = new PdfADocument(writer, PdfAConformance.PDF_A_3B,
                    new PdfOutputIntent("Custom", "", "http://www.color.org", "sRGB IEC61966-2.1", iccFileStream));

                using (PdfReader reader = new PdfReader(pdfFileStream).SetUnethicalReading(true))
                using (PdfDocument originalPdf = new PdfDocument(reader))
                {
                    originalPdf.CopyPagesTo(1, originalPdf.GetNumberOfPages(), pdfADoc);
                }

                // 2. Embedded File mit korrekten Parametern
                var fileSpec = PdfFileSpec.CreateEmbeddedFileSpec(
                    pdfADoc,
                    decodedBytes,
                    "ZUGFeRD/Factur-X Invoice Data",
                    "factur-x.xml",
                    new PdfName("text/xml"),
                    null,
                    null);

                // 3. AFRelationship MUSS "Alternative" sein für ZUGFeRD 2.x / Factur-X
                fileSpec.Put(PdfName.AFRelationship, new PdfName("Alternative"));

                pdfADoc.AddFileAttachment("factur-x.xml", fileSpec);

                // 4. XMP konsistent zum XML setzen
                AddZugferdMetadata(pdfADoc, conformanceLevel);

                log.LogInformation("ZUGFeRD PDF created successfully (Conformance: {Level}).", conformanceLevel);
            });
        }

        private static string ExtractConformanceLevelFromXml(byte[] xmlBytes, ILogger log)
        {
            try
            {
                using var ms = new MemoryStream(xmlBytes);
                var doc = XDocument.Load(ms);

                string id = string.Empty;

                // 1. Prüfen ob es sich um UBL handelt (dein Beispiel)
                XNamespace ublInvoice = "urn:oasis:names:specification:ubl:schema:xsd:Invoice-2";
                XNamespace cbc = "urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2";

                var customizationIdElement = doc.Descendants(cbc + "CustomizationID").FirstOrDefault();

                if (customizationIdElement != null)
                {
                    id = customizationIdElement.Value;
                }
                else
                {
                    // 2. Fallback auf UN/CEFACT CII (Standard ZUGFeRD)
                    XNamespace ram = "urn:un:unece:uncefact:data:standard:ReusableAggregateBusinessInformationEntity:100";
                    id = doc.Descendants(ram + "GuidelineSpecifiedDocumentContextParameter")
                            .Descendants(ram + "ID")
                            .FirstOrDefault()?.Value ?? string.Empty;
                }

                if (string.IsNullOrWhiteSpace(id))
                {
                    log.LogWarning("Could not find CustomizationID (UBL) or Guideline ID (CII) in XML. Defaulting to EN 16931.");
                    return "EN 16931";
                }

                // Mapping der ID -> XMP Conformance Level
                // Wenn "xrechnung" im String auftaucht, fordern Validatoren oft den XRECHNUNG oder EN 16931 Level
                if (id.Contains("xrechnung", StringComparison.OrdinalIgnoreCase)) return "EN 16931";
                if (id.Contains("minimum", StringComparison.OrdinalIgnoreCase)) return "MINIMUM";
                if (id.Contains("basicwl", StringComparison.OrdinalIgnoreCase)) return "BASIC WL";
                if (id.Contains("basic", StringComparison.OrdinalIgnoreCase)) return "BASIC";
                if (id.Contains("en16931", StringComparison.OrdinalIgnoreCase) ||
                    id.Contains("comfort", StringComparison.OrdinalIgnoreCase)) return "EN 16931";
                if (id.Contains("extended", StringComparison.OrdinalIgnoreCase)) return "EXTENDED";

                log.LogWarning("Could not detect standard conformance level from ID '{Id}'. Defaulting to EN 16931.", id);
                return "EN 16931";
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "Failed to parse conformance level from XML. Defaulting to EN 16931.");
                return "EN 16931";
            }
        }

        private static void AddZugferdMetadata(PdfADocument pdfADoc, string conformanceLevel)
        {
            const string fxNamespace = "urn:factur-x:pdfa:CrossIndustryDocument:invoice:1p0#";
            XMPMetaFactory.GetSchemaRegistry().RegisterNamespace(fxNamespace, "fx");

            // Metadaten anlegen
            var xmp = XMPMetaFactory.Create();

            // Dublin Core als Language Alternative ("x-default") setzen
            xmp.SetProperty(XMPConst.NS_DC, "format", "application/pdf");
            xmp.SetLocalizedText(XMPConst.NS_DC, "title", null, "x-default", "ZUGFeRD Invoice");
            xmp.SetLocalizedText(XMPConst.NS_DC, "description", null, "x-default", "Rechnungsdaten im ZUGFeRD-Format");

            // Factur-X Properties – ConformanceLevel MUSS zum XML passen
            xmp.SetProperty(fxNamespace, "DocumentType", "INVOICE");
            xmp.SetProperty(fxNamespace, "DocumentFileName", "factur-x.xml");
            xmp.SetProperty(fxNamespace, "Version", "1.0");
            xmp.SetProperty(fxNamespace, "ConformanceLevel", conformanceLevel);

            pdfADoc.SetXmpMetadata(xmp);
        }

        private async Task<string> UploadProcessedPdf(string localOutputPath, ILogger log, string fileBaseName, string blobStorageContainerName)
        {
            log.LogInformation("Uploading processed PDF to Azure Blob Storage.");
            var containerClient = _blobServiceClientInterfaces.GetBlobContainerClient(blobStorageContainerName);
            await containerClient.CreateIfNotExistsAsync().ConfigureAwait(false);

            var blobClient = containerClient.GetBlobClient($"{fileBaseName}.pdf");
            await blobClient.UploadAsync(localOutputPath, overwrite: true).ConfigureAwait(false);

            log.LogInformation("Processed PDF uploaded to Azure Blob Storage: {BlobUri}", blobClient.Uri);

            return blobClient.Uri.ToString();
        }

        private async Task SendMessageToQueueAsync(string blobUrl, string fileBaseName)
        {
            var payload = new { BlobUrl = blobUrl };
            var json = JsonSerializer.Serialize(payload);
            var serviceBusMessage = new ServiceBusMessage(Encoding.UTF8.GetBytes(json))
            {
                ContentType = "application/json"
            };
            serviceBusMessage.ApplicationProperties.Add("FileName", $"{fileBaseName}.pdf");

            ServiceBusSender sender = _serviceBusClientInterfaces.CreateSender(_options.ServiceBusQueueResponse);
            await sender.SendMessageAsync(serviceBusMessage).ConfigureAwait(false);
        }

        private async Task SendMessageToQueueForDeleteAsync(string xmlFile, string pdfFile)
        {
            var payload = new { XmlFile = xmlFile, PdfFile = pdfFile };
            var json = JsonSerializer.Serialize(payload);
            var serviceBusMessage = new ServiceBusMessage(Encoding.UTF8.GetBytes(json))
            {
                ContentType = "application/json",
            };

            ServiceBusSender sender = _serviceBusClientInterfaces.CreateSender(_options.ServiceBusQueueCleanUpFiles);
            await sender.SendMessageAsync(serviceBusMessage).ConfigureAwait(false);
        }

        private async Task SendZugferdDocumentToScreenPrint(string sessionId, string fileNameServiceBusIn, string localOutputPath, ILogger log)
        {
            // Validate input
            if (string.IsNullOrWhiteSpace(sessionId))
                throw new ArgumentException("SessionId must not be null or empty.", nameof(sessionId));
            if (string.IsNullOrWhiteSpace(fileNameServiceBusIn))
                throw new ArgumentException("FileNameServiceBusIn must not be null or empty.", nameof(fileNameServiceBusIn));
            if (string.IsNullOrWhiteSpace(localOutputPath) || !File.Exists(localOutputPath))
                throw new ArgumentException("LocalOutputPath must not be null, empty, or non-existent.", nameof(localOutputPath));

            // Ensure .pdf suffix is present
            var finalFileName = fileNameServiceBusIn.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)
                ? fileNameServiceBusIn
                : fileNameServiceBusIn + ".pdf";

            // Upload the file to Azure Blob Storage for AdvancedForms screen print
            try
            {
                var containerClient = _blobServiceClientScreenPrint.GetBlobContainerClient(_options.AdvancedFormsContainerName);
                await containerClient.CreateIfNotExistsAsync();

                var blobClient = containerClient.GetBlobClient(finalFileName);
                await using (FileStream finalFileStream = File.OpenRead(localOutputPath))
                {
                    await blobClient.UploadAsync(finalFileStream, overwrite: true);
                }
                log.LogInformation("Uploaded file '{FileName}' to blob container '{ContainerName}'.", finalFileName, _options.AdvancedFormsContainerName);
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Error uploading file '{FileName}' to blob storage.", finalFileName);
                throw new InvalidOperationException($"Error uploading file '{finalFileName}' to blob storage.", ex);
            }

            // Send Service Bus message
            try
            {
                var serviceBusMessage = new ServiceBusMessage
                {
                    SessionId = sessionId,
                    ReplyToSessionId = sessionId
                };

                // Set custom properties
                serviceBusMessage.ApplicationProperties["ContainerName"] = _options.AdvancedFormsContainerName;
                serviceBusMessage.ApplicationProperties["FileName"] = finalFileName; // Ensure .pdf suffix present

                ServiceBusSender sender = _serviceBusClientAdvancedForms.CreateSender(_options.AdvancedFormsServiceBusResponseQueueName);
                await sender.SendMessageAsync(serviceBusMessage);

                log.LogInformation("Sent ServiceBusMessage to queue '{QueueName}' with SessionId '{SessionId}' and FileName '{FileName}'.", _options.AdvancedFormsServiceBusResponseQueueName, sessionId, finalFileName);
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Error sending ServiceBusMessage to queue '{QueueName}'.", _options.AdvancedFormsServiceBusResponseQueueName);
                throw new InvalidOperationException($"Error sending ServiceBusMessage to queue '{_options.AdvancedFormsServiceBusResponseQueueName}'.", ex);
            }
        }
    }
}