using Microsoft.EntityFrameworkCore;
using PaymentLite.Api.Data;
using PaymentLite.Api.Interface;
using PaymentLite.Api.Models;

namespace PaymentLite.Api.Services
{
    public class LedgerService : ILedgerService
    {
        private readonly PaymentLiteDbContext _context;

        public LedgerService(PaymentLiteDbContext context)
        {
            _context = context;
        }
        public async Task PostPaymentEntriesToLedgerAsync(long paymentId, long senderAccountId,
         long receiverAccountId, decimal amount, CancellationToken cancellationToken = default)
        {
            // Validate payment details.
            if (paymentId <= 0)
                throw new ArgumentException("Invalid payment ID.");

            if (senderAccountId <= 0 || receiverAccountId <= 0)
                throw new ArgumentException("Invalid account ID.");

            if (senderAccountId == receiverAccountId)
                throw new InvalidOperationException(
                    "Sender and receiver accounts must be different.");

            if (amount <= 0)
                throw new InvalidOperationException(
                    "Ledger amount must be greater than zero.");

            // Check that the payment has not already been posted.
            var alreadyPosted = await _context.LedgerTransactions
                .AnyAsync(
                    x => x.Reference == $"PAYMENT-{paymentId}",
                    cancellationToken);

            if (alreadyPosted)
                return;

            // Prepare debit and credit entries.
            var entries = new List<LedgerEntry>
            {
                new()
                {
                    AccountId = senderAccountId,
                    EntryType = "Debit",
                    Amount = amount,
                    CreatedAt = DateTime.UtcNow
                },
                new()
                {
                    AccountId = receiverAccountId,
                    EntryType = "Credit",
                    Amount = amount,
                    CreatedAt = DateTime.UtcNow
                }
            };

            // Validate double-entry balance.
            var totalDebits = entries
                .Where(x => x.EntryType == "Debit")
                .Sum(x => x.Amount);

            var totalCredits = entries
                .Where(x => x.EntryType == "Credit")
                .Sum(x => x.Amount);

            if (totalDebits != totalCredits)
                throw new InvalidOperationException(
                    "Ledger transaction is not balanced.");

            // Create ledger transaction and associate its entries.
            var ledgerTransaction = new LedgerTransaction
            {
                Reference = $"PAYMENT-{paymentId}",
                PaymentId = paymentId,
                Type = "Payment",
                Description = $"Payment posting for payment {paymentId}",
                CreatedAt = DateTime.UtcNow,
                Entries = entries
            };

            _context.LedgerTransactions.Add(ledgerTransaction);

            // Persistence and commitment are handled by the caller.
        }
    }
}