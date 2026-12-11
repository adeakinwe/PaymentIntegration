using Microsoft.EntityFrameworkCore;
using PaymentLite.Api.Data;
using PaymentLite.Api.Interface;
using PaymentLite.Api.Models;

namespace PaymentLite.Api.Services
{
    public class LedgerService : ILedgerService
    {
        private readonly PaymentLiteDbContext _context;
        private readonly ILogger<LedgerService> _logger;

        public LedgerService(PaymentLiteDbContext context, ILogger<LedgerService> logger)
        {
            _context = context;
            _logger = logger;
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
        public async Task ReversePaymentLedgerEntriesAsync(
            long paymentId,
            CancellationToken cancellationToken = default)
        {
            if (paymentId <= 0)
                throw new ArgumentException("Invalid payment ID.");

            var originalTransaction = await _context.LedgerTransactions
                .Include(x => x.Entries)
                .SingleOrDefaultAsync(
                    x => x.Reference == $"PAYMENT-{paymentId}",
                    cancellationToken);

            if (originalTransaction == null)
                throw new InvalidOperationException(
                    "Original ledger transaction not found.");

            // Prevent duplicate reversals.
            var alreadyReversed = await _context.LedgerTransactions
                .AnyAsync(
                    x => x.ParentTransactionId == originalTransaction.Id,
                    cancellationToken);

            if (alreadyReversed)
                return;

            var reversalEntries = originalTransaction.Entries
                .Select(entry => new LedgerEntry
                {
                    AccountId = entry.AccountId,
                    EntryType = entry.EntryType == "Debit"
                        ? "Credit"
                        : "Debit",
                    Amount = entry.Amount,
                    CreatedAt = DateTime.UtcNow
                })
                .ToList();

            var totalDebits = reversalEntries
                .Where(x => x.EntryType == "Debit")
                .Sum(x => x.Amount);

            var totalCredits = reversalEntries
                .Where(x => x.EntryType == "Credit")
                .Sum(x => x.Amount);

            if (totalDebits != totalCredits)
                throw new InvalidOperationException(
                    "Reversal transaction is not balanced.");

            var reversalTransaction = new LedgerTransaction
            {
                Reference = $"REVERSAL-{paymentId}",
                PaymentId = paymentId,
                ParentTransactionId = originalTransaction.Id,
                Type = "Reversal",
                Description = $"Reversal of payment {paymentId}",
                CreatedAt = DateTime.UtcNow,
                Entries = reversalEntries
            };

            _context.LedgerTransactions.Add(reversalTransaction);
        }

        public async Task<List<AccountReconciliation>>ReconcileAccountBalancesAsync(
        CancellationToken cancellationToken = default)
        {
            var systemAccountNumber = "SYSTEM-OPENING-BALANCE";

            var accounts = await _context.Accounts
                .Where(a => a.AccountNumber != systemAccountNumber)
                .ToListAsync(cancellationToken);

            var ledgerBalances = await _context.LedgerEntries
                .GroupBy(e => e.AccountId)
                .Select(g => new
                {
                    AccountId = g.Key,
                    Balance = g.Sum(e =>
                        e.EntryType == "Credit"
                            ? e.Amount
                            : -e.Amount)
                })
                .ToDictionaryAsync(
                    x => x.AccountId,
                    x => x.Balance,
                    cancellationToken);

            return accounts.Select(account =>
            {
                var ledgerBalance =
                    ledgerBalances.GetValueOrDefault(account.Id, 0m);

                return new AccountReconciliation
                {
                    AccountId = account.Id,
                    AccountNumber = account.AccountNumber,
                    AccountBalance = account.Balance,
                    LedgerBalance = ledgerBalance
                };
            }).ToList();
        }
    }
}