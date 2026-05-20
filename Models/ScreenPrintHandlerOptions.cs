using System.ComponentModel.DataAnnotations;

namespace GenerateEinvoice.Models
{
    public class ScreenPrintHandlerOptions
    {
        [Required]
        public string JsonFilesForScreenPrintContainerName { get; set; }
    }
}
