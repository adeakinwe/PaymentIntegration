# PaymentIntegration – Setup Guide

This guide explains how to configure, build, and run the PaymentIntegration API locally, including its MySQL database, RabbitMQ messaging infrastructure, Redis-backed distributed rate limiting, immutable double-entry ledger, and application-hardening components.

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

## 3. Solution and Project Structure

The repository already contains the solution and API project.

The main project is:

```text
PaymentLite.Api/
```

You do not need to recreate the solution or project when cloning the existing repository.

## 4. Restore Dependencies

The project uses Entity Framework Core, Pomelo for MySQL integration, RabbitMQ.Client, StackExchange.Redis, and Serilog.

Restore the dependencies defined in the project file:

```bash
dotnet restore
```

If the Entity Framework Core CLI is not installed, install a compatible version:

```bash
dotnet tool install --global dotnet-ef --version 8.0.3
```

If it is already installed:

```bash
dotnet tool update --global dotnet-ef --version 8.0.3
```

Use package versions compatible with the versions defined in the project file.

## 5. Configure Application Settings

The application reads configuration from `appsettings.json`, `appsettings.Development.json`, and environment variables.

For local development, configure the following:

- MySQL connection string.
- Redis connection string.
- RabbitMQ connection details.
- JWT authentication settings.
- External payment gateway settings.

### 5.1 MySQL Configuration

Example:

```json
{
  "ConnectionStrings": {
    "Conn": "Server=localhost;Port=3306;Database=PAYMENTLITEDB;User=your_user;Password=your_password;"
  }
}
```

### 5.2 Redis Configuration

Add the Redis connection string under `ConnectionStrings`:

```json
{
  "ConnectionStrings": {
    "Redis": "localhost:6379,abortConnect=false"
  }
}
```

The `abortConnect=false` option allows the Redis connection multiplexer to be created even when Redis is temporarily unavailable, rather than immediately failing because the initial connection cannot be established.

Redis is used by the custom rate-limiting implementation to maintain shared request counters across API processes.

### 5.3 RabbitMQ Configuration

Example development configuration:

```json
{
  "RabbitMQ": {
    "HostName": "localhost",
    "Port": 5672,
    "UserName": "paymentadmin",
    "Password": "your_rabbitmq_password",
    "QueueName": "payment.initialization"
  }
}
```

Use the configuration section and property names expected by the current application implementation.

### 5.4 JWT Configuration

Configure the JWT settings expected by the authentication and token-generation implementation.

Keep signing keys and other sensitive authentication settings outside source control. Use environment variables or a local secrets provider.

### 5.5 Payment Gateway Configuration

Configure the external payment gateway credentials using the configuration key expected by `PaymentGateway` and its dependency injection registration.

For example, if the implementation uses a `Gateway` configuration section:

```json
{
  "Gateway": {
    "SecretKey": "your-gateway-secret-key"
  }
}
```

Use the actual gateway configuration expected by the current implementation.

### 5.6 Security

Never commit real database credentials, RabbitMQ passwords, JWT signing keys, Redis credentials where applicable, or gateway secrets to Git.

For local development, use environment-specific configuration or a secrets provider.

## 6. Start Infrastructure Services

The repository includes a `docker-compose.yml` file for running RabbitMQ and Redis.

Start the infrastructure services:

```bash
docker compose up -d
```

Verify the containers:

```bash
docker ps
```

### 6.1 RabbitMQ

The development configuration exposes:

| Service | Address |
|---|---|
| AMQP | `localhost:5672` |
| RabbitMQ Management UI | `http://localhost:15672` |

Access the management dashboard using the RabbitMQ username and password configured in your Docker Compose environment.

The application uses the `payment.initialization` queue for payment initialization messages.

### 6.2 Redis

Redis is exposed on:

| Service | Address |
|---|---|
| Redis | `localhost:6379` |

Verify Redis connectivity:

```bash
docker exec -it paymentlite-redis redis-cli ping
```

Expected response:

```text
PONG
```

Redis stores shared rate-limit counters used by the API middleware.

### 6.3 Starting Individual Services

To start only RabbitMQ:

```bash
docker compose up -d rabbitmq
```

To start only Redis:

```bash
docker compose up -d redis
```

To stop the infrastructure containers:

```bash
docker compose down
```

To stop the containers and remove their persisted volumes:

```bash
docker compose down -v
```

**Warning:** The `-v` option deletes the persisted local RabbitMQ and Redis data. Do not use it unless you intend to reset those services.

## 7. Configure MySQL

Ensure MySQL is running and create the development database if it does not already exist.

Example:

```sql
CREATE DATABASE PAYMENTLITEDB;
```

Configure the connection string in `appsettings.Development.json` as described in Section 5.

The database contains the principal application entities:

- `Account`
- `Payment`
- `User`
- `IdempotencyRecord`
- `OutboxMessage`
- `LedgerTransaction`
- `LedgerEntry`

## 8. Apply Entity Framework Migrations

Ensure MySQL is running and the database connection string is correct.

Apply the existing migrations:

```bash
dotnet ef database update --project PaymentLite.Api
```

To create a new migration after modifying entity models:

```bash
dotnet ef migrations add MigrationName --project PaymentLite.Api
```

Apply the migration:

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

## 9. Build and Run the Application

Build the solution:

```bash
dotnet build
```

Start the API:

```bash
dotnet run --project PaymentLite.Api
```

Open Swagger UI or another API testing platform using the URL displayed in the terminal.

For example:

```text
http://localhost:5217/swagger
```

The exact URL depends on the project's launch settings.

## 10. Verify Application Infrastructure

After the application starts, verify the following:

### RabbitMQ

1. The RabbitMQ connection is established.
2. The `payment.initialization` queue is declared.
3. The `OutboxPublisher` background service is running.
4. The `PaymentConsumer` background service is running.

You can inspect RabbitMQ through:

```text
http://localhost:15672
```

### Redis

Verify that the Redis container is running:

```bash
docker ps
```

Test connectivity:

```bash
docker exec -it paymentlite-redis redis-cli ping
```

Expected response:

```text
PONG
```

The API uses Redis for distributed rate limiting. Multiple API processes connected to the same Redis instance share rate-limit counters.

### MySQL

Verify that the database is available and that the application has successfully applied its migrations.

## 11. Authentication and Authorization

The application implements JWT-based authentication and role-based authorization.

The authentication endpoints support:

- User registration.
- User login.
- Retrieving user information.

Administrative operations are protected through authorization policies, including the `AdminOnly` policy.

### Testing Authentication

1. Open Swagger UI.
2. Register a user through the registration endpoint.
3. Log in using the registered credentials.
4. Obtain the JWT returned by the login endpoint.
5. Use the Swagger **Authorize** functionality to provide the token.
6. Access endpoints according to the user's assigned role and authorization policy.

Administrative ledger endpoints require the appropriate administrative authorization.

Ensure that an administrative user is available in the development database before testing protected ledger operations.

## 12. Redis-Backed Distributed Rate Limiting

The application uses Redis to maintain shared request counters across API processes.

The custom `RedisRateLimitingMiddleware` applies a global rate limit and endpoint-specific policies.

### Configured Policies

| Policy | Request Limit | Window |
|---|---:|---|
| Global | 200 requests | 5 minute |
| WriteHeavy | 2 requests | 1 minute |
| Sensitive | 1 request | 1 minute |
| PublicRead | 100 requests | 5 minutes |

The global limit applies to incoming requests. Endpoint-specific limits are applied where the corresponding `RedisRateLimit` attribute is configured.

The middleware identifies authenticated clients using their user ID and falls back to the remote IP address for anonymous requests.

When a request exceeds an applicable limit, the API returns:

```http
429 Too Many Requests
```

The response also includes a `Retry-After` header.

### Testing Rate Limiting

You can test rate limiting through Postman, Swagger, or a command-line HTTP client.

For example, to send repeated requests to an endpoint:

```bash
for i in {1..25}; do
  curl -s -o /dev/null \
    -w "Request $i: %{http_code}\n" \
    http://localhost:5217/api/auth/user/test
done
```

The endpoint and port should match your local application configuration.

The global limit is checked before endpoint-specific policies. Therefore, when testing a specific policy, ensure the global limit does not block the requests first.

To test the distributed behaviour:

1. Start Redis.
2. Run two API processes using different ports.
3. Send requests from both processes using the same client identity.
4. Observe that both processes share the Redis-backed counter.

This verifies shared rate-limit state across application processes.

## 13. Verify RabbitMQ Payment Processing

When a payment request is submitted:

1. The payment, idempotency record, account balance updates, ledger transaction, ledger entries, and outbox message are saved within the database transaction.
2. The outbox publisher publishes the message to RabbitMQ.
3. RabbitMQ confirms message receipt.
4. The outbox record transitions to `Published`.
5. The payment consumer receives and processes the message.
6. The payment and outbox records are updated according to the gateway response.
7. Successfully handled messages are acknowledged.
8. Failed messages follow the configured retry and dead-letter handling process.

Inspect the RabbitMQ Management UI to monitor queue activity and message delivery.

## 14. Application Health Checks

The application exposes separate liveness and readiness endpoints.

| Endpoint | Purpose |
|---|---|
| `/health/live` | Indicates whether the application process is alive. |
| `/health/ready` | Checks the availability of configured critical dependencies. |

The readiness checks include MySQL and RabbitMQ.

Liveness is independent of these dependency checks. This allows the application process to remain live even when a dependency is temporarily unavailable.

Test the endpoints using Swagger, Postman, or curl:

```bash
curl -i http://localhost:5217/health/live
```

```bash
curl -i http://localhost:5217/health/ready
```

The application can use these endpoints for container-orchestration health monitoring.

## 15. Centralized Exception Handling and Logging

### Centralized Exception Handling

The application uses `GlobalExceptionHandler`, implementing ASP.NET Core's `IExceptionHandler`, to handle unhandled exceptions centrally.

The handler:

- Logs exceptions.
- Returns standardized `ProblemDetails` responses.
- Maps known application exceptions to appropriate HTTP status codes.
- Avoids exposing internal exception details in production responses.
- Provides development-only diagnostic information where configured.

### Serilog Logging

Serilog is configured as the application's logging provider.

The current configuration writes logs to:

- Console.
- Rolling log files.

Log files are written under:

```text
PaymentLite.Api/Logs/
```

The configuration includes daily rolling, file-size limits, and retention settings.

When investigating application behaviour, inspect the console output and the generated log files.

## 16. Initialise Existing Account Opening Balances

This step is required when introducing the ledger into a database that already contains funded accounts.

The ledger must account for existing customer balances before reconciliation can accurately compare account balances against ledger balances.

### 16.1 Create the System Opening Balance Account

Create a dedicated system account with the following details:

| Field | Value |
|---|---|
| Account Number | `SYSTEM-OPENING-BALANCE` |
| Balance | `0.00` |

This account acts as the balancing account for opening-balance transactions.

Create it through your existing account creation mechanism or directly in the development database.

Ensure it is excluded from ordinary customer payment and reconciliation operations.

### 16.2 Pause Payment Processing

Temporarily pause payment processing while opening balances are being captured.

This prevents concurrent payment activity from changing account balances during initialisation.

### 16.3 Execute Opening Balance Initialisation

The application exposes an administrative endpoint:

```http
POST /api/admin/ledger/initialize-opening-balances
```

Call this endpoint through Swagger or Postman using an appropriately authorized administrative account.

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

### 16.4 Verify Opening Balance Entries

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

## 17. Verify Ledger Reconciliation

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

## 18. Ledger Immutability Verification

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

## 19. Build and Publish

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

## 20. Running the Application – Quick Reference

For subsequent development sessions, the following commands are generally sufficient.

Start RabbitMQ and Redis:

```bash
docker compose up -d
```

Verify Redis:

```bash
docker exec -it paymentlite-redis redis-cli ping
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

## 21. Troubleshooting

| Problem | Suggested action |
|---|---|
| MySQL connection failure | Verify MySQL is running and check the connection string and credentials. |
| RabbitMQ connection failure | Check Docker status, port `5672`, and RabbitMQ credentials. |
| RabbitMQ dashboard unavailable | Verify the container is running and port `15672` is accessible. |
| Redis connection failure | Check that the Redis container is running and port `6379` is accessible. |
| Redis rate-limit requests return `429` unexpectedly | Check the global and endpoint-specific counters. Allow the configured window to expire before repeating tests. |
| Redis rate-limit state appears inconsistent | Verify that the API processes are connected to the same Redis instance and are using the expected client identity. |
| EF Core migration failure | Check the connection string and installed EF Core tools. |
| Ledger tables missing | Confirm that all database migrations have been applied. |
| Ledger trigger creation failure | Check MySQL permissions and inspect the migration error. |
| Opening balance initialisation fails | Confirm that `SYSTEM-OPENING-BALANCE` exists and payment processing is paused. |
| Duplicate opening balance reference | Check whether the account has already been initialised. |
| Account reconciliation discrepancy | Inspect the account's ledger entries and account balance; do not adjust automatically. |
| Ledger update or deletion fails | This is expected when immutability triggers are active. |
| Messages remain in the queue | Inspect consumer logs, message status, and unacknowledged messages. |
| Gateway initialization failure | Verify gateway credentials, endpoint configuration, and network connectivity. |
| JWT authentication fails | Verify token configuration, signing key, token expiry, and the authorization header. |
| Health readiness check fails | Inspect the configured database and RabbitMQ dependencies. |
| Log files are not generated | Verify the Serilog configuration and the application's write permissions for the log directory. |

## 22. Important Notes

- MySQL is the source of truth for payment, outbox, and ledger records.
- RabbitMQ is used for asynchronous message delivery.
- Redis provides shared rate-limit counters across API processes.
- The transactional outbox ensures payment persistence and event creation occur within the same database transaction.
- RabbitMQ message delivery is at-least-once; consumers must account for duplicate delivery.
- The same idempotency key is reused when communicating with the external payment gateway.
- Ledger transactions and entries are immutable after insertion.
- Corrections to posted financial movements are recorded through reversal transactions rather than modifying original entries.
- Opening-balance initialisation should be performed once for existing accounts, with payment processing paused.
- Reconciliation identifies differences between account balances and ledger balances; it does not automatically correct them.
- Administrative ledger endpoints must be protected with appropriate authentication and authorization.
- Redis-backed rate limiting depends on Redis availability. Redis failure handling should be validated before production deployment.
- Health-check readiness currently covers the configured MySQL and RabbitMQ dependencies.
- Sensitive configuration values must not be committed to source control.

---

**PaymentIntegration** demonstrates reliable asynchronous payment processing through transactional messaging, idempotency, optimistic concurrency, immutable double-entry accounting, compensation, financial reconciliation, Redis-backed distributed rate limiting, and application-level reliability controls.