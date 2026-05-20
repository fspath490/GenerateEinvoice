using System.ComponentModel.DataAnnotations;

namespace GenerateEinvoice.Models
{
    public class ZugferdHandlerOptions
    {
        [Required]
        public string ServiceBusConnectionString { get; set; }
        [Required]
        public string ServiceBusQueueTrigger { get; set; }
        [Required]
        public string ServiceBusQueueResponse { get; set; }

        [Required]
        public string ServiceBusQueueCleanUpFiles { get; set; }

        [Required]
        public string StorageAccountConnectionString { get; set; }
        [Required]
        public string GeneratedZugferdDocumentsContainerName { get; set; }
        [Required]
        public string FileShareName { get; set; }
        [Required]
        public string DirectoryNameOriginalPdf { get; set; }
        [Required]
        public string OriginalPDFDocumentsContainerName { get; set; }
        [Required]
        public string IccProfileDirectoryName { get; set; }
        [Required]
        public string IccProfileFileName { get; set; }
        [Required]
        public string AdvancedFormsContainerName { get; set; }

        [Required]
        public string AdvancedFormsServiceBusResponseQueueName { get; set; }

        [Required]
        public string AdvancedFormsServiceBusConnectionString { get; set; }

        [Required]
        public string JsonFilesForScreenPrintContainerName { get; set; }

        [Required]
        public string AdvancedFormsStorageAccountConnString { get; set; }
    }
}