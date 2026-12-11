# PaymentIntegration – Setup Guide

This guide explains how to set up, configure, build, and run the PaymentIntegration API locally, including its MySQL database, RabbitMQ integration, immutable double-entry ledger, and administrative ledger operations.

## 1. Prerequisites

Ensure the following are installed:

- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- MySQL Server
- [Docker Desktop](https://www.docker.com/products/docker-desktop/)
- Docker Compose
- Git

Verify the .NET installation:

```bash
dotnet --version
```

The installed SDK should be compatible with .NET 8.

## 2. Clone the Repository

```bash
git clone https://github.com/adeakinwe/PaymentIntegration.git

cd PaymentIntegration
```

## 3. Create the Solution and API Project (Optional)

Skip this section if you have cloned the existing repository. It is included for reference when recreating the solution.

Create the solution:

```bash
dotnet new sln -n PaymentLite
```

Create the ASP.NET Core Web API project:

```bash
dotnet new webapi -n PaymentLite.Api --framework net8.0
```

Add the API project to the solution:

```bash
dotnet sln add PaymentLite.Api/PaymentLite.Api.csproj
```

## 4. Install Dependencies

The project uses Entity Framework Core, Pomelo for MySQL integration, and RabbitMQ.Client for message processing.

Install the required packages if they are not already included in the project:

```bash
dotnet add PaymentLite.Api package Microsoft.EntityFrameworkCore --version 8.0.3

dotnet add PaymentLite.Api package Microsoft.EntityFrameworkCore.Design --version 8.0.3

dotnet add PaymentLite.Api package Pomelo.EntityFrameworkCore.MySql --version 8.0.2

dotnet add PaymentLite.Api package RabbitMQ.Client --version 7.3.0
```

Restore all dependencies:

```bash
dotnet restore
```

Use package versions compatible with the versions already defined in the project file.

## 5. Configure Environment Variables

The application requires database credentials and external payment gateway configuration.

For local development using macOS with Zsh, add the following to your `~/.zshrc`:

```bash
export MYSQL_ROOT_PASSWORD="your_mysql_password"
export RABBITMQ_DEFAULT_USER="paymentadmin"
export RABBITMQ_DEFAULT_PASS="your_rabbitmq_password"
```

Reload the shell configuration:

```bash
source ~/.zshrc
```

If the application uses a database connection string containing the `__DB_PASSWORD__` placeholder, ensure the environment variable matches the name expected by `Program.cs`.

**Security:** Never commit real passwords, gateway secrets, or production connection strings to Git.

## 6. Configure MySQL

Ensure MySQL is running and create the development database if it does not already exist.

Example:

```sql
CREATE DATABASE PAYMENTLITEDB;
```

Configure the connection string in `appsettings.Development.json`:

```json
{
  "ConnectionStrings": {
    "Conn": "Server=localhost;Port=3306;Database=PAYMENTLITEDB;User=your_user;Password=your_password;"
  }
}
```

Replace the example credentials with your actual local MySQL configuration.

The database contains the principal payment and accounting entities:

- `Account`
- `Payment`
- `IdempotencyRecord`
- `OutboxMessage`
- `LedgerTransaction`
- `LedgerEntry`

## 7. Configure and Start RabbitMQ

RabbitMQ is used to transport payment initialization messages from the transactional outbox publisher to the payment consumer.

The repository includes a `docker-compose.yml` file for running RabbitMQ locally.

Start the RabbitMQ container:

```bash
docker compose up -d
```

Verify that the container is running:

```bash
docker ps
```

The development configuration uses the following endpoints:

| Service | Address |
|---|---|
| AMQP | `localhost:5672` |
| RabbitMQ Management UI | `http://localhost:15672` |

Access the management dashboard using the RabbitMQ username and password configured in your Docker Compose environment.

The application is configured to use the `payment.initialization` queue.

To stop RabbitMQ:

```bash
docker compose down
```

To stop RabbitMQ and remove its persisted volume (this deletes the local broker data):

```bash
docker compose down -v
```

## 8. Configure the Payment Gateway

Configure the external payment gateway credentials using the configuration key expected by `PaymentGateway` and its dependency injection registration.

For example, if the implementation uses a `Gateway` configuration section:

```json
{
  "Gateway": {
    "SecretKey": "your-gateway-secret-key"
  }
}
```

Use the actual gateway configuration expected by the current implementation. Keep secret credentials outside source control.

## 9. Apply Entity Framework Migrations

Ensure MySQL is running and the database connection string is correct.

Apply the existing migrations:

```bash
dotnet ef database update --project PaymentLite.Api
```

If the EF Core CLI is not installed:

```bash
dotnet tool install --global dotnet-ef --version 8.0.3
```

If it is already installed, update it if necessary:

```bash
dotnet tool update --global dotnet-ef --version 8.0.3
```

To create a new migration after modifying the entity models:

```bash
dotnet ef migrations add MigrationName --project PaymentLite.Api
```

Apply the new migration:

```bash
dotnet ef database update --project PaymentLite.Api
```

### Ledger Database Configuration

The ledger implementation relies on database migrations to create:

- `LedgerTransactions`
- `LedgerEntries`
- Required foreign keys and indexes.
- A unique index on ledger transaction references.
- MySQL triggers enforcing ledger immutability.

The triggers prevent updates and deletions of existing ledger transactions and entries. They allow new ledger records to be inserted.

**Important:** Ensure all migrations have been applied before using the ledger functionality. A newly created database must receive the complete migration history, including the migrations that create the immutability triggers.

## 10. Build and Run the Application

Build the solution:

```bash
dotnet build
```

Start the API:

```bash
dotnet run --project PaymentLite.Api
```

Open Swagger UI or any other API testing platform using the URL displayed in the terminal. For example:

```text
http://localhost:5217/swagger
```

The exact URL depends on the project's launch settings.

## 11. Verify the RabbitMQ Integration

After the application starts, verify that:

1. The RabbitMQ connection is established.
2. The `payment.initialization` queue is declared.
3. The `OutboxPublisher` background service is running.
4. The `PaymentConsumer` background service is running.

You can inspect the queue through the RabbitMQ Management UI:

```text
http://localhost:15672
```

When a payment request is submitted:

1. The payment, idempotency record, account balance updates, ledger transaction, ledger entries, and outbox message are saved within the database transaction.
2. The outbox publisher publishes the message to RabbitMQ.
3. RabbitMQ confirms message receipt.
4. The outbox record transitions to `Published`.
5. The payment consumer receives and processes the message.
6. The payment and outbox records are updated according to the gateway response.
7. Successfully handled messages are acknowledged.
8. Failed messages follow the configured retry and dead-letter handling process.

## 12. Initialise Existing Account Opening Balances

This step is required when introducing the ledger into a database that already contains funded accounts.

The ledger must account for existing customer balances before reconciliation can accurately compare account balances against ledger balances.

### 12.1 Create the System Opening Balance Account

Create a dedicated system account with the following details:

| Field | Value |
|---|---|
| Account Number | `SYSTEM-OPENING-BALANCE` |
| Balance | `0.00` |

This account acts as the balancing account for opening-balance transactions.

Create it through your existing account creation mechanism or directly in the development database.

Ensure it is excluded from ordinary customer payment and reconciliation operations.

### 12.2 Pause Payment Processing

Temporarily pause payment processing while opening balances are being captured.

This prevents concurrent payment activity from changing account balances during initialisation.

### 12.3 Execute Opening Balance Initialisation

The application exposes an administrative endpoint:

```http
POST /api/admin/ledger/initialize-opening-balances
```

Call this endpoint through Swagger or Postman.

`OpeningBalanceService`:

1. Retrieves existing customer accounts.
2. Calculates each account's existing ledger balance.
3. Determines the balance not yet represented in the ledger.
4. Creates an opening-balance transaction with corresponding debit and credit entries.
5. Skips accounts that have already been initialised.
6. Does not modify existing account balances.

The calculation is:

```text
Opening Amount = Current Account Balance - Existing Ledger Balance
```

The ledger balance is calculated as:

```text
Ledger Balance = Total Credits - Total Debits
```

Each opening-balance transaction uses a unique reference:

```text
OPENING-{AccountId}
```

This prevents duplicate initialisation when the operation is executed again.

### 12.4 Verify Opening Balance Entries

Run the following SQL query in MySQL Workbench:

```sql
SELECT
    lt.Reference,
    lt.Type,
    le.AccountId,
    a.AccountNumber,
    le.EntryType,
    le.Amount
FROM LedgerTransactions lt
INNER JOIN LedgerEntries le
    ON le.LedgerTransactionId = lt.Id
INNER JOIN Accounts a
    ON a.Id = le.AccountId
WHERE lt.Type = 'OpeningBalance'
ORDER BY lt.Id, le.Id;
```

For each account with a positive opening amount, expect:

- One customer Credit entry.
- One system account Debit entry.
- Equal amounts for both entries.

For a negative opening amount, the debit and credit directions are reversed.

**Note:** Opening-balance initialisation is a one-time administrative operation. Do not run it automatically during application startup.

## 13. Verify Ledger Reconciliation

After opening-balance initialisation, verify that customer account balances agree with their ledger balances.

The application exposes:

```http
GET /api/admin/ledger/reconcile
```

The endpoint returns:

- Total customer accounts.
- Number of reconciled accounts.
- Number of accounts with discrepancies.
- Individual account reconciliation results.

The reconciliation calculation is:

```text
Difference = Account Balance - Ledger Balance
```

An account is reconciled when the difference is zero.

The system opening-balance account is excluded from ordinary customer reconciliation.

Reconciliation is read-only. It does not automatically modify account balances or ledger entries.

## 14. Ledger Immutability Verification

The database uses MySQL triggers to prevent updates and deletions of posted ledger transactions and entries.

You can verify this using SQL in your development environment.

For example, attempting to update a ledger entry:

```sql
UPDATE LedgerEntries
SET Amount = 100.00
WHERE Id = 1;
```

Or delete a ledger transaction:

```sql
DELETE FROM LedgerTransactions
WHERE Id = 1;
```

Both operations should fail with the corresponding trigger error.

Do not perform these tests against production data.

## 15. Build and Publish

Build the project:

```bash
dotnet build
```

Publish the application in Release configuration:

```bash
dotnet publish PaymentLite.Api -c Release
```

The published output is generated under:

```text
PaymentLite.Api/bin/Release/net8.0/publish/
```

## 16. Running the Application – Quick Reference

For subsequent development sessions, the following commands are generally sufficient.

Start RabbitMQ:

```bash
docker compose up -d
```

Restore dependencies:

```bash
dotnet restore
```

Apply migrations:

```bash
dotnet ef database update --project PaymentLite.Api
```

Build:

```bash
dotnet build
```

Run:

```bash
dotnet run --project PaymentLite.Api
```

---

## Troubleshooting

| Problem | Suggested action |
|---|---|
| MySQL connection failure | Verify MySQL is running and check the connection string and credentials |
| RabbitMQ connection failure | Check Docker status, port `5672`, and RabbitMQ credentials |
| RabbitMQ dashboard unavailable | Verify the container is running and port `15672` is accessible |
| EF Core migration failure | Check the connection string and installed EF Core tools |
| Ledger tables missing | Confirm that all database migrations have been applied |
| Ledger trigger creation failure | Check MySQL permissions and inspect the migration error |
| Opening balance initialisation fails | Confirm that `SYSTEM-OPENING-BALANCE` exists and payment processing is paused |
| Duplicate opening balance reference | Check whether the account has already been initialised |
| Account reconciliation discrepancy | Inspect the account's ledger entries and account balance; do not adjust automatically |
| Ledger update or deletion fails | This is expected when immutability triggers are active |
| Messages remain in the queue | Inspect consumer logs, message status, and unacknowledged messages |
| Gateway initialization failure | Verify gateway credentials, endpoint configuration, and network connectivity |

## Important Notes

- MySQL is the source of truth for payment, outbox, and ledger records.
- RabbitMQ is used for asynchronous message delivery.
- The transactional outbox ensures payment persistence and event creation occur within the same database transaction.
- RabbitMQ message delivery is at-least-once; consumers must account for duplicate delivery.
- The same idempotency key is reused when communicating with the external payment gateway.
- Ledger transactions and entries are immutable after insertion.
- Corrections to posted financial movements are recorded through reversal transactions rather than modifying original entries.
- Opening-balance initialisation should be performed once for existing accounts, with payment processing paused.
- Reconciliation identifies differences between account balances and ledger balances; it does not automatically correct them.
- Administrative ledger endpoints must be protected with appropriate authentication and authorization before production deployment.