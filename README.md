# PaymentIntegration

PaymentIntegration is a .NET 8 RESTful payment processing API that demonstrates reliable payment orchestration in a distributed system. It combines **idempotency, optimistic concurrency control, transactional database operations, an immutable double-entry ledger, the transactional outbox pattern, and asynchronous message processing with RabbitMQ**.

Rather than performing the external gateway operation directly within the API request, the application persists the payment request and an associated outbox message in a single database transaction. A background publisher subsequently delivers the message to RabbitMQ, where a payment consumer processes it through an external payment gateway.

The application also maintains an immutable financial ledger that records payment movements and reversals using balanced debit and credit entries. Database-level enforcement protects posted ledger records against modification and deletion.

This architecture provides a foundation for reliable payment processing, asynchronous execution, financial record integrity, retry handling, compensation, and reconciliation.

## Overview

The application exposes a payment endpoint that:

- Validates payment requests and the required `Idempotency-Key` header.
- Checks sender and receiver account existence.
- Verifies sufficient sender account balance.
- Prevents duplicate payment requests using a client-generated idempotency key.
- Applies optimistic concurrency control to account balance updates.
- Persists payment, idempotency, and outbox records atomically.
- Records payment movements through balanced double-entry ledger transactions.
- Publishes payment initialization events asynchronously through RabbitMQ.
- Processes payment initialization messages using a background consumer.
- Uses the same idempotency key when communicating with the external payment gateway.
- Handles gateway processing outcomes and ambiguous responses.
- Supports payment compensation through reversal ledger transactions.
- Maintains immutable ledger transactions and entries.
- Provides opening-balance initialization for accounts that existed before ledger implementation.
- Provides ledger balance verification and account reconciliation.

## Architecture

The application follows an asynchronous payment processing architecture built around the transactional outbox pattern, with ledger operations integrated into the financial transaction lifecycle.

```text
                         Client
                           |
                           | POST /api/payment
                           | Idempotency-Key
                           v
                   PaymentController
                           |
                           v
                     PaymentService
                           |
                           v
               MySQL Database Transaction
               ---------------------------
               | Account Balance Updates |
               | Payment                 |
               | IdempotencyRecord       |
               | OutboxMessage           |
               | LedgerTransaction      |
               | LedgerEntries           |
               ---------------------------
                           |
                           | Pending Outbox Messages
                           v
                    OutboxPublisher
                      (Background)
                           |
                           | Persistent Message
                           | Publisher Confirmation
                           v
                        RabbitMQ
                           |
                           | payment.initialization
                           v
                    PaymentConsumer
                      (Background)
                           |
                           v
                PaymentMessageHandler
                           |
                           v
                External Payment Gateway
                           |
                           v
              Update Payment and Outbox Status
                           |
                           v
                 Compensation if Required
                           |
                           v
                  Ledger Reversal Entries
```

### Processing Flow

1. The client submits a payment request with an `Idempotency-Key`.
2. The API validates the request and checks account balances.
3. The application begins a database transaction.
4. Sender and receiver account balances are updated.
5. The payment, idempotency record, and outbox message are created.
6. A corresponding double-entry ledger transaction is created, recording a debit against the sender and a credit against the receiver.
7. All changes are committed atomically.
8. `OutboxPublisher` polls pending outbox messages and publishes them to RabbitMQ.
9. The publisher waits for broker confirmation before marking the corresponding outbox message as `Published`.
10. `PaymentConsumer` receives messages from the `payment.initialization` queue.
11. `PaymentMessageHandler` retrieves the associated outbox record and payment, validates the event, and invokes the external payment gateway.
12. Payment and outbox statuses are updated based on gateway processing outcomes.
13. Where a payment requires compensation, the application restores the affected account balances and creates a separate reversal ledger transaction.
14. Original ledger transactions and entries remain unchanged.

## Technology Stack

- **.NET 8**
- ASP.NET Core Web API
- C#
- Entity Framework Core 8
- Pomelo.EntityFrameworkCore.MySql
- MySQL
- RabbitMQ 4.x
- RabbitMQ.Client 7.x
- HTTP Client Factory / HttpClient
- Polly
- Swagger / OpenAPI
- Docker and Docker Compose

## Solution Structure

```text
PaymentIntegration/
├── PaymentLite.Api/
│   ├── Controllers/
│   │   ├── PaymentController.cs
│   │   └── LedgerAdminController.cs
│   ├── Data/
│   ├── DTOs/
│   ├── Interface/
│   │   ├── ILedgerService.cs
│   │   ├── IOpeningBalanceService.cs
│   │   └── ...
│   ├── Migrations/
│   ├── Models/
│   │   ├── Account.cs
│   │   ├── Payment.cs
│   │   ├── LedgerTransaction.cs
│   │   ├── LedgerEntry.cs
│   │   ├── IdempotencyRecord.cs
│   │   └── OutboxMessage.cs
│   ├── Repository/
│   ├── Services/
│   │   ├── PaymentService.cs
│   │   ├── PaymentGateway.cs
│   │   ├── PaymentMessageHandler.cs
│   │   ├── LedgerService.cs
│   │   ├── OpeningBalanceService.cs
│   │   ├── OutboxPublisher.cs
│   │   ├── PaymentConsumer.cs
│   │   ├── RabbitMqPublisher.cs
│   │   └── RabbitMqConnectionService.cs
│   ├── appsettings.json
│   ├── appsettings.Development.json
│   ├── PaymentLite.Api.csproj
│   └── Program.cs
├── docker-compose.yml
├── PaymentLite.sln
├── SETUP.md
├── DOCKER.md
└── README.md
```

*The structure above highlights the principal components; exact filenames and folder locations may differ as the project evolves.*

## Core Components

### 1. API Layer

`PaymentController` exposes the payment initiation endpoint.

**Endpoint:** `POST /api/payment`

**Required header:** `Idempotency-Key`

The controller delegates payment processing to `PaymentService`, keeping HTTP concerns separate from business logic.

`LedgerAdminController` exposes administrative operations for:

- Initialising opening balances for existing accounts.
- Reconciling account balances against their ledger records.

These operations are separate from the normal payment processing workflow.

### 2. Payment Service

`PaymentService` handles the initial payment workflow.

Its responsibilities include:

- Validating the idempotency key and payment request.
- Checking whether the idempotency key has already been used.
- Validating sender and receiver accounts.
- Checking sufficient sender account balance.
- Applying account balance changes with optimistic concurrency control.
- Creating the payment record.
- Creating the idempotency record.
- Creating the corresponding outbox message.
- Posting the associated double-entry ledger transaction.
- Persisting all financial and payment records within a database transaction.

The external gateway initialization is deliberately separated from this initial API transaction and handled asynchronously by the message-processing pipeline.

### 3. Transactional Outbox

The `OutboxMessage` table provides reliable coordination between MySQL and RabbitMQ.

The payment record, idempotency record, account balance updates, ledger transaction, and outbox message are persisted in the same database transaction.

This prevents a situation where the payment is committed successfully but the corresponding message is lost because RabbitMQ is temporarily unavailable.

`OutboxPublisher` runs as a background service and:

- Polls pending outbox messages.
- Claims messages for processing.
- Publishes messages to RabbitMQ.
- Uses persistent message delivery.
- Waits for publisher confirmations.
- Marks successfully published messages as `Published`.
- Records publication errors.
- Applies retry delays using exponential backoff.
- Marks messages as `Failed` after the configured publication retry limit.

### 4. RabbitMQ Integration

RabbitMQ acts as the message broker between the API's database-backed outbox and the asynchronous payment processing service.

The application uses:

- A long-lived RabbitMQ connection.
- A publisher channel with publisher confirmations.
- Durable queue declaration.
- Persistent messages.
- Outbox record IDs as message identifiers.
- Manual consumer acknowledgements.
- Consumer prefetch configuration to control message delivery.
- Dead-letter handling for messages that exhaust their processing retries.

**Queue:** `payment.initialization`

Using the outbox record ID as the RabbitMQ `MessageId` allows the consumer to correlate a delivered message with its persisted database record.

### 5. Payment Consumer and Message Handler

`PaymentConsumer` is a background service responsible for receiving payment initialization messages.

It uses manual acknowledgements rather than automatically removing messages from the queue.

`PaymentMessageHandler` handles the actual payment workflow:

1. Retrieves the outbox record using the message ID.
2. Checks whether the message has already been processed.
3. Deserializes and validates the payment initialization payload.
4. Retrieves the associated payment record.
5. Verifies that the payment amount matches the event payload.
6. Calls the external payment gateway using the original idempotency key.
7. Handles successful, pending, and failed gateway responses.
8. Attempts to resolve ambiguous gateway outcomes by querying the gateway with the same idempotency key.
9. Updates payment and outbox records.
10. Allows the consumer to acknowledge successfully handled messages.

Failed message processing follows the configured retry and dead-letter handling strategy.

### 6. External Payment Gateway

`PaymentGateway` encapsulates communication with the external payment provider through `HttpClient`.

The gateway abstraction is defined by `IPaymentGateway`:

- `ProcessPaymentAsync()` initializes a payment.
- `GetPaymentStatusAsync()` retrieves the status of a previously initiated payment.

The gateway response is normalized into `PaymentGatewayResponse`, containing:

- `Success`
- `Reference`
- `Message`
- `Status`

The same idempotency key is used across retries to prevent repeated gateway initialization from creating duplicate transactions, subject to the gateway's idempotency guarantees and retention policy.

### 7. Immutable Double-Entry Ledger

The application implements an immutable double-entry ledger to maintain an accounting record of financial movements.

The ledger is built around two principal entities:

**`LedgerTransaction`**

Represents a financial event, such as:

- Payment
- Reversal
- OpeningBalance

Each transaction has a unique reference and may be associated with a payment or a parent ledger transaction.

**`LedgerEntry`**

Represents an individual debit or credit against an account.

Each ledger transaction contains corresponding entries, and the total debits must equal the total credits.

For example, a payment of ₦25,000 between two customer accounts produces:

| Account | Entry | Amount |
|---|---|---:|
| Sender | Debit | ₦25,000 |
| Receiver | Credit | ₦25,000 |
| **Total** | **Balanced** | **₦25,000 each** |

#### Ledger Principles

The implementation follows these principles:

- Every posted transaction must balance.
- Ledger entries are immutable after insertion.
- Posted transactions cannot be modified or deleted.
- Corrections are recorded through separate reversal transactions.
- Ledger posting and corresponding account balance updates occur within the same database transaction.
- Payment ledger posting is idempotent.
- Original ledger transactions remain available for audit purposes.

#### Database-Level Immutability

MySQL triggers enforce immutability by preventing `UPDATE` and `DELETE` operations against the `LedgerTransactions` and `LedgerEntries` tables.

This provides database-level protection beyond application-level validation and also blocks direct update/delete operations such as EF Core bulk operations.

#### Payment Reversals and Compensation

When a payment requires compensation, the application:

- Restores the sender's account balance.
- Reverses the receiver's account balance movement.
- Creates a separate reversal ledger transaction.
- Records entries opposite to those in the original payment transaction.
- Links the reversal to its original transaction through `ParentTransactionId`.

The original payment ledger entries remain unchanged.

### 8. Opening Balance Initialisation

The application supports the initialisation of ledger records for accounts that existed before ledger implementation.

A dedicated system account, `SYSTEM-OPENING-BALANCE`, acts as the balancing account for opening-balance transactions.

`OpeningBalanceService`:

- Retrieves existing customer accounts.
- Calculates their existing ledger balances.
- Determines the portion of each account balance not yet represented in the ledger.
- Creates an opening-balance transaction with corresponding debit and credit entries.
- Uses a unique account-specific reference to prevent duplicate initialisation.
- Does not modify existing account balances.

The opening amount is calculated as:

`Opening Amount = Current Account Balance - Existing Ledger Balance`

For customer accounts, the ledger balance is calculated as:

`Ledger Balance = Total Credits - Total Debits`

This allows the application to initialise historical balances without double-counting transactions already recorded in the ledger.

Opening-balance initialisation is an administrative operation and should be executed with payment processing paused to avoid concurrent balance changes.

### 9. Ledger Balance Verification and Reconciliation

The application provides a read-only reconciliation operation to compare account balances against their corresponding ledger balances.

The reconciliation calculation is:

`Difference = Account Balance - Ledger Balance`

The result identifies:

- Reconciled accounts where the difference is zero.
- Accounts with positive discrepancies.
- Accounts with negative discrepancies.

The system opening-balance account is excluded from ordinary customer account reconciliation because it serves as a balancing account rather than a customer account.

Reconciliation does not automatically adjust account balances or modify ledger entries. Discrepancies require investigation before corrective accounting entries are considered.

### 10. Repository and Data Access Layers

The repository layer abstracts database operations through interfaces, including:

- `IAccountRepository`
- `IPaymentRepository`
- `IIdempotencyRepository`
- `IOutboxRepository`

`PaymentLiteDbContext` manages persistence using Entity Framework Core and MySQL.

The principal entities include:

- `Account`
- `Payment`
- `LedgerTransaction`
- `LedgerEntry`
- `IdempotencyRecord`
- `OutboxMessage`

## Request Contract

### `POST /api/payment`

**Headers**

```http
Idempotency-Key: <unique-client-generated-key>
Content-Type: application/json
```

**Request body**

```json
{
  "senderId": 1,
  "receiverId": 2,
  "amount": 250.50,
  "email": "customer@example.com"
}
```

The API persists the payment request and schedules asynchronous gateway initialization through the outbox and RabbitMQ pipeline.

The returned payment status represents the state at the time the API responds; it should not be interpreted as confirmation that the external gateway has completed the transaction.

## Idempotency

Idempotency is implemented at multiple boundaries.

**API boundary**

The client supplies an `Idempotency-Key`, which is persisted in the `IdempotencyRecords` table and protected by a unique constraint.

This prevents duplicate API requests from creating independent payment operations with the same key.

**Gateway boundary**

The same idempotency key is passed to the external payment gateway.

This protects against duplicate gateway initialization when messages are retried or a previous gateway response is ambiguous.

**Ledger boundary**

Ledger payment transactions use unique references to prevent duplicate ledger postings for the same payment.

Reversal and opening-balance transactions also use unique references to support idempotent execution.

The overall approach is designed around at-least-once message delivery: a message may be delivered more than once, so payment and ledger processing must remain safe under repeated delivery.

## Concurrency and Data Integrity

The application uses optimistic concurrency control through `Account.Version`.

Account updates are protected against concurrent modifications, helping prevent two simultaneous payment requests from incorrectly spending the same available balance.

The initial payment transaction ensures that the following database changes commit or roll back together:

- Account balance updates.
- Payment creation.
- Idempotency record creation.
- Outbox message creation.
- Ledger transaction and entry creation.

This preserves consistency between the payment request, account balances, accounting records, and the event scheduled for asynchronous processing.

The ledger's database triggers provide additional protection against modification or deletion of posted financial records.

## Message Delivery and Reliability

The RabbitMQ integration uses manual acknowledgements and publisher confirmations.

The intended delivery model is **at-least-once**, not exactly-once.

Consequently:

- A publisher may republish a message if it cannot confirm whether a previous publish succeeded.
- A consumer may receive a message again if the application stops before acknowledging it.
- The handler checks persisted outbox state to avoid reprocessing messages that have already reached a terminal state.
- Gateway idempotency provides an additional safeguard against duplicate initialization.
- Failed consumer processing follows retry and dead-letter handling.
- Compensation provides a controlled way to reverse the financial effects of payments that cannot complete successfully.

## Configuration

The application reads configuration from `appsettings.json`, environment-specific configuration files, and environment variables.

Example database configuration:

```json
{
  "ConnectionStrings": {
    "Conn": "Server=localhost;Port=3306;Database=PAYMENTLITEDB;User=your_user;Password=your_password;"
  }
}
```

Example RabbitMQ development configuration:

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

Keep real database credentials, RabbitMQ passwords, and gateway secrets out of source control. Use environment variables or a local secrets provider for sensitive configuration.

## Local Setup

### Prerequisites

- .NET 8 SDK
- MySQL Server
- Docker and Docker Compose
- Access to an external payment gateway or a configured gateway implementation

### 1. Clone the repository

```bash
git clone https://github.com/adeakinwe/PaymentIntegration.git

cd PaymentIntegration
```

### 2. Configure application settings

Configure the MySQL connection string, RabbitMQ connection details, and external gateway credentials.

Use your local development configuration or environment variables.

### 3. Start RabbitMQ

Start the RabbitMQ container:

```bash
docker compose up -d
```

The development configuration exposes:

| Service | Address |
|---|---|
| RabbitMQ AMQP | `localhost:5672` |
| RabbitMQ Management UI | `http://localhost:15672` |

Use the RabbitMQ credentials configured in your development environment to access the management dashboard.

### 4. Restore dependencies

```bash
dotnet restore
```

### 5. Apply database migrations

```bash
dotnet ef database update --project PaymentLite.Api
```

If migrations do not yet exist, create an initial migration:

```bash
dotnet ef migrations add InitialCreate --project PaymentLite.Api
```

### 6. Run the API

```bash
dotnet run --project PaymentLite.Api
```

Open Swagger UI using the URL displayed in the application startup output. The development URL may vary depending on `launchSettings.json`.

## Build and Publish

Build the solution:

```bash
dotnet build
```

Publish the API:

```bash
dotnet publish PaymentLite.Api -c Release
```

## Current Implementation and Future Improvements

The project is being developed incrementally to explore distributed payment processing, accounting integrity, and reliability patterns.

Implemented capabilities include:

- ASP.NET Core payment API.
- MySQL persistence with Entity Framework Core.
- Client-side idempotency records.
- Optimistic concurrency control.
- Transactional database operations.
- Transactional outbox persistence.
- Background outbox publisher.
- RabbitMQ connection and publisher integration.
- Publisher confirmations and persistent messages.
- RabbitMQ payment consumer with manual acknowledgements.
- Payment message handler.
- Gateway idempotency and ambiguous-outcome status lookup.
- Retry and exponential backoff for outbox publication.
- Dead-letter handling and payment compensation.
- Immutable double-entry ledger.
- Atomic payment ledger posting.
- Compensating ledger reversal transactions.
- Database-trigger enforcement of ledger immutability.
- Opening-balance initialisation for existing accounts.
- Ledger balance verification and account reconciliation.

Further improvements include:

- Automated unit and integration tests covering ledger invariants and concurrency.
- Stronger consumer-side concurrency protection.
- More comprehensive reconciliation and operational reporting.
- Monitoring, structured tracing, and operational metrics.
- Authentication and role-based authorization for administrative endpoints.
- Modular monolith refactoring and clearer separation of application, domain, and infrastructure responsibilities.
- Deployment automation and production-ready CI/CD.

## Reference Files

| File | Responsibility |
|---|---|
| `Program.cs` | Application startup and dependency injection |
| `PaymentController.cs` | Payment API endpoint |
| `LedgerAdminController.cs` | Administrative ledger operations |
| `PaymentService.cs` | Initial payment orchestration and database transaction |
| `PaymentGateway.cs` | External gateway communication |
| `PaymentMessageHandler.cs` | Asynchronous payment processing |
| `LedgerService.cs` | Ledger posting, reversals, and reconciliation |
| `OpeningBalanceService.cs` | Initialises opening balances for existing accounts |
| `OutboxPublisher.cs` | Publishes pending outbox messages |
| `PaymentConsumer.cs` | Consumes RabbitMQ messages |
| `RabbitMqPublisher.cs` | RabbitMQ message publishing |
| `RabbitMqConnectionService.cs` | RabbitMQ connection lifecycle |
| `PaymentLiteDbContext.cs` | EF Core database configuration |
| `SETUP.md` | Supplementary setup instructions |

---

**PaymentIntegration** demonstrates how a conventional payment API can evolve into a reliable asynchronous payment processing system with transactional messaging, idempotency, optimistic concurrency, immutable double-entry accounting, compensation, and financial reconciliation.