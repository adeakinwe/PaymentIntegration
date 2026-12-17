using Microsoft.EntityFrameworkCore;
using PaymentLite.Api.Interface;
using PaymentLite.Api.Models;
using PaymentLite.Api.Data;

namespace PaymentLite.Api.Services
{
    public class OpeningBalanceService : IOpeningBalanceService
    {
        private const string SystemAccountNumber = "SYSTEM-OPENING-BALANCE";

        private readonly PaymentLiteDbContext _context;

        public OpeningBalanceService(PaymentLiteDbContext context)
        {
            _context = context;
        }

        public async Task InitializeOpeningBalanceAsync(
            CancellationToken cancellationToken = default)
        {
            await using var transaction =
                await _context.Database.BeginTransactionAsync(cancellationToken);

            try
            {
                var systemAccount = await _context.Accounts
                    .FirstOrDefaultAsync(
                        a => a.AccountNumber == SystemAccountNumber,
                        cancellationToken);

                if (systemAccount == null)
                {
                    throw new InvalidOperationException(
                        "The system opening balance account does not exist.");
                }

                //Get existing ledger balances: Credits - Debits.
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
                    
                    /*///////// XUNIT TEST ////////////////*/
                    /*
                    var ledgerEntries = await _context.LedgerEntries
                        .Select(e => new
                        {
                            e.AccountId,
                            e.EntryType,
                            e.Amount
                        })
                        .ToListAsync(cancellationToken);

                    var ledgerBalances = ledgerEntries
                        .GroupBy(e => e.AccountId)
                        .ToDictionary(
                            g => g.Key,
                            g => g.Sum(e =>
                                e.EntryType == "Credit"
                                    ? e.Amount
                                    : -e.Amount));

                    */

                // Identify accounts already initialised.
                var existingOpeningReferences = (await _context.LedgerTransactions
                    .Where(t => t.Type == "OpeningBalance")
                    .Select(t => t.Reference)
                    .ToListAsync(cancellationToken)).ToHashSet();

                var accounts = await _context.Accounts
                    .Where(a => a.AccountNumber != SystemAccountNumber)
                    .ToListAsync(cancellationToken);

                var now = DateTime.UtcNow;

                foreach (var account in accounts)
                {
                    var reference = $"OPENING-{account.Id}";

                    if (existingOpeningReferences.Contains(reference))
                        continue;

                    var existingLedgerBalance =
                        ledgerBalances.GetValueOrDefault(account.Id, 0m);

                    var openingAmount =
                        account.Balance - existingLedgerBalance;

                    if (openingAmount == 0m)
                        continue;

                    var amount = Math.Abs(openingAmount);

                    var customerEntryType =
                        openingAmount > 0 ? "Credit" : "Debit";

                    var systemEntryType =
                        openingAmount > 0 ? "Debit" : "Credit";

                    var ledgerTransaction = new LedgerTransaction
                    {
                        Reference = reference,
                        Type = "OpeningBalance",
                        PaymentId = null,
                        Description = $"Opening balance for account {account.AccountNumber}",
                        CreatedAt = now,
                        Entries = new List<LedgerEntry>
                        {
                            new LedgerEntry
                            {
                                AccountId = account.Id,
                                EntryType = customerEntryType,
                                Amount = amount,
                                CreatedAt = now
                            },
                            new LedgerEntry
                            {
                                AccountId = systemAccount.Id,
                                EntryType = systemEntryType,
                                Amount = amount,
                                CreatedAt = now
                            }
                        }
                    };

                    _context.LedgerTransactions.Add(ledgerTransaction);
                }

                await _context.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch
            {
                await transaction.RollbackAsync(CancellationToken.None);
                throw;
            }
        }
    }
}