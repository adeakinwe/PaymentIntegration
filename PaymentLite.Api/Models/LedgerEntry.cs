
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace PaymentLite.Api.Models
{
    public class LedgerEntry
    {
        [Key]
        [DatabaseGenerated(DatabaseGeneratedOption.Identity)]
        public long Id { get; set; }

        public long LedgerTransactionId { get; set; }

        public long AccountId { get; set; }

        [Required]
        [MaxLength(10)]
        public string EntryType { get; set; } = string.Empty;

        [Column(TypeName = "decimal(18,2)")]
        public decimal Amount { get; set; }

        public DateTime CreatedAt { get; set; }

        public LedgerTransaction LedgerTransaction { get; set; }
            = null!;

        public Account Account { get; set; } = null!;
    }
}
