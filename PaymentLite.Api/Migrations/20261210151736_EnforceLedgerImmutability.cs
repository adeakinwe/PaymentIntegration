using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace PaymentLite.Api.Migrations
{
    /// <inheritdoc />
    public partial class EnforceLedgerImmutability : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
        CREATE TRIGGER prevent_ledger_transaction_update
        BEFORE UPDATE ON LedgerTransactions
        FOR EACH ROW
        SIGNAL SQLSTATE '45000'
        SET MESSAGE_TEXT = 'Ledger transactions are immutable';
        """);

            migrationBuilder.Sql("""
        CREATE TRIGGER prevent_ledger_transaction_delete
        BEFORE DELETE ON LedgerTransactions
        FOR EACH ROW
        SIGNAL SQLSTATE '45000'
        SET MESSAGE_TEXT = 'Ledger transactions cannot be deleted';
        """);

            migrationBuilder.Sql("""
        CREATE TRIGGER prevent_ledger_entry_update
        BEFORE UPDATE ON LedgerEntries
        FOR EACH ROW
        SIGNAL SQLSTATE '45000'
        SET MESSAGE_TEXT = 'Ledger entries are immutable';
        """);

            migrationBuilder.Sql("""
        CREATE TRIGGER prevent_ledger_entry_delete
        BEFORE DELETE ON LedgerEntries
        FOR EACH ROW
        SIGNAL SQLSTATE '45000'
        SET MESSAGE_TEXT = 'Ledger entries cannot be deleted';
        """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                "DROP TRIGGER IF EXISTS prevent_ledger_transaction_update;");

            migrationBuilder.Sql(
                "DROP TRIGGER IF EXISTS prevent_ledger_transaction_delete;");

            migrationBuilder.Sql(
                "DROP TRIGGER IF EXISTS prevent_ledger_entry_update;");

            migrationBuilder.Sql(
                "DROP TRIGGER IF EXISTS prevent_ledger_entry_delete;");
        }
    }
}
