using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using PaymentLite.Api.Data;
using PaymentLite.Api.Models;
using PaymentLite.Api.Services;

namespace PaymentLite.Api.Tests.Services
{
    public class OpeningBalanceServiceTests
    {
        [Fact]
        public async Task InitializeOpeningBalanceAsync_WhenAccountHasPositiveOpeningBalance_CreatesBalancedEntries()
        {
            // Arrange
            await using var connection =
                new SqliteConnection("Data Source=:memory:");

            await connection.OpenAsync();

            var options = new DbContextOptionsBuilder<PaymentLiteDbContext>()
                .UseSqlite(connection)
                .Options;

            await using var context = new PaymentLiteDbContext(options);

            await context.Database.EnsureCreatedAsync();

            var systemAccount = new Account
            {
                AccountNumber = "SYSTEM-OPENING-BALANCE",
                Balance = 0m
            };

            var customerAccount = new Account
            {
                AccountNumber = "100001",
                Balance = 1000m
            };

            context.Accounts.AddRange(systemAccount, customerAccount);
            await context.SaveChangesAsync();

            var service = new OpeningBalanceService(context);

            // Act
            await service.InitializeOpeningBalanceAsync();

            // Assert
            var transaction = await context.LedgerTransactions
                .Include(t => t.Entries)
                .SingleAsync(t =>
                    t.Reference == $"OPENING-{customerAccount.Id}");

            Assert.Equal("OpeningBalance", transaction.Type);
            Assert.Null(transaction.PaymentId);
            Assert.Equal(2, transaction.Entries.Count);

            var customerEntry = Assert.Single(
                transaction.Entries.Where(
                    e => e.AccountId == customerAccount.Id));

            var systemEntry = Assert.Single(
                transaction.Entries.Where(
                    e => e.AccountId == systemAccount.Id));

            Assert.Equal("Credit", customerEntry.EntryType);
            Assert.Equal("Debit", systemEntry.EntryType);

            Assert.Equal(1000m, customerEntry.Amount);
            Assert.Equal(1000m, systemEntry.Amount);

            // Account balances should remain unchanged.
            Assert.Equal(1000m, customerAccount.Balance);
            Assert.Equal(0m, systemAccount.Balance);
        }
    }
}