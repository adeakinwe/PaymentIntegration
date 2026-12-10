using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace PaymentLite.Api.Models
{
    public class LedgerTransaction
    {
        [Key]
        [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
        public long Id { get; set; }

        [Required]
        [MaxLength(100)]
        public string Reference { get; set; } = string.Empty;

        public long? PaymentId { get; set; }

        [Required]
        [MaxLength(30)]
        public string Type { get; set; } = string.Empty;

        [MaxLength(250)]
        public string? Description { get; set; }

        public DateTime CreatedAt { get; set; }

        // Original transaction, if this is a reversal.
        public long? ParentTransactionId { get; set; }

        public ICollection<LedgerEntry> Entries { get; set; }
            = new List<LedgerEntry>();
    }
}
