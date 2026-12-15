using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PaymentLite.Api.Data;
using PaymentLite.Api.Models;
using PaymentLite.Api.Services;

namespace PaymentLite.Api.Tests.Services
{
    public class LedgerServiceTests
    {
        private readonly ILogger<LedgerService> logger = NullLogger<LedgerService>.Instance;

        private async Task<PaymentLiteDbContext> CreateDbContextAsync(
            SqliteConnection connection)
        {
            var options = new DbContextOptionsBuilder<PaymentLiteDbContext>()
                .UseSqlite(connection)
                .Options;

            var context = new PaymentLiteDbContext(options);

            await context.Database.EnsureCreatedAsync();

            return context;
        }

        [Fact]
        public async Task PostPaymentEntriesToLedgerAsync_WhenCalledTwiceWithSamePaymentId_CreatesOnlyOneLedgerTransaction()
        {
            // Arrange
            await using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();

            await using var context = await CreateDbContextAsync(connection);

            var ledgerService = new LedgerService(context, logger);

            var sender = new Account
            {
                AccountNumber = "100001",
                Balance = 900m
            };

            var receiver = new Account
            {
                AccountNumber = "100002",
                Balance = 100m
            };

            context.Accounts.AddRange(sender, receiver);
            await context.SaveChangesAsync();

            // Act
            await ledgerService.PostPaymentEntriesToLedgerAsync(
                1, sender.Id, receiver.Id, 100m);

            await context.SaveChangesAsync();

            await ledgerService.PostPaymentEntriesToLedgerAsync(
                1, sender.Id, receiver.Id, 100m);

            await context.SaveChangesAsync();

            // Assert
            var transactions = await context.LedgerTransactions
                .Include(t => t.Entries)
                .Where(t => t.Reference == "PAYMENT-1")
                .ToListAsync();

            Assert.Single(transactions);
            Assert.Equal(2, transactions[0].Entries.Count);
            Assert.Contains(transactions[0].Entries, e => e.EntryType == "Debit");
            Assert.Contains(transactions[0].Entries, e => e.EntryType == "Credit");
        }

        [Fact]
        public async Task ReversePaymentLedgerEntriesAsync_WhenCalledTwice_CreatesOnlyOneReversal()
        {
            // Arrange
            await using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();

            await using var context = await CreateDbContextAsync(connection);

            var ledgerService = new LedgerService(context, logger);

            var sender = new Account
            {
                AccountNumber = "100001",
                Balance = 900m
            };

            var receiver = new Account
            {
                AccountNumber = "100002",
                Balance = 100m
            };

            context.Accounts.AddRange(sender, receiver);
            await context.SaveChangesAsync();

            await ledgerService.PostPaymentEntriesToLedgerAsync(
                1, sender.Id, receiver.Id, 100m);

            await context.SaveChangesAsync();

            // Act
            await ledgerService.ReversePaymentLedgerEntriesAsync(1);
            await context.SaveChangesAsync();

            await ledgerService.ReversePaymentLedgerEntriesAsync(1);
            await context.SaveChangesAsync();

            // Assert
            var transactions = await context.LedgerTransactions
                .Include(t => t.Entries)
                .ToListAsync();

            var original = Assert.Single(
                transactions.Where(t => t.Reference == "PAYMENT-1"));

            var reversal = Assert.Single(
                transactions.Where(t => t.Reference == "REVERSAL-1"));

            Assert.Equal(original.Id, reversal.ParentTransactionId);
            Assert.Equal(2, reversal.Entries.Count);

            foreach (var originalEntry in original.Entries)
            {
                var reversalEntry = Assert.Single(
                    reversal.Entries.Where(e =>
                        e.AccountId == originalEntry.AccountId));

                Assert.Equal(originalEntry.Amount, reversalEntry.Amount);

                Assert.NotEqual(
                    originalEntry.EntryType,
                    reversalEntry.EntryType);
            }

            Assert.Equal(2, transactions.Count);
        }

        [Fact]
        public async Task PostAndReversePaymentAsync_BothTransactionsRemainBalanced()
        {
            // Arrange
            await using var connection = new SqliteConnection("Data Source=:memory:");
            await connection.OpenAsync();

            await using var context = await CreateDbContextAsync(connection);

            var ledgerService = new LedgerService(context, logger);

            var sender = new Account { AccountNumber = "100001", Balance = 900m };
            var receiver = new Account { AccountNumber = "100002", Balance = 100m };

            context.Accounts.AddRange(sender, receiver);
            await context.SaveChangesAsync();

            // Act
            await ledgerService.PostPaymentEntriesToLedgerAsync(
                1, sender.Id, receiver.Id, 100m);

            await context.SaveChangesAsync();

            await ledgerService.ReversePaymentLedgerEntriesAsync(1);
            await context.SaveChangesAsync();

            // Assert
            var transactions = await context.LedgerTransactions
                .Include(t => t.Entries)
                .ToListAsync();

            Assert.Equal(2, transactions.Count);

            foreach (var transaction in transactions)
            {
                var totalDebits = transaction.Entries
                    .Where(e => e.EntryType == "Debit")
                    .Sum(e => e.Amount);

                var totalCredits = transaction.Entries
                    .Where(e => e.EntryType == "Credit")
                    .Sum(e => e.Amount);

                Assert.Equal(totalDebits, totalCredits);
            }
        }
    }
}