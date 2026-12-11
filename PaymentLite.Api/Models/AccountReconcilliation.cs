namespace PaymentLite.Api.Models
{
    public class AccountReconciliation
    {
        public long AccountId { get; set; }
        public string AccountNumber { get; set; } = string.Empty;

        public decimal AccountBalance { get; set; }
        public decimal LedgerBalance { get; set; }

        public decimal Difference =>
            AccountBalance - LedgerBalance;

        public bool IsReconciled => Difference == 0;
    }
}