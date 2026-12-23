# PaymentIntegration

PaymentIntegration is a .NET RESTful payment processing API demonstrating reliable payment orchestration in a distributed application architecture. It combines **idempotency, optimistic concurrency control, transactional database operations, an immutable double-entry ledger, the transactional outbox pattern, asynchronous message processing with RabbitMQ, and Redis-backed distributed rate limiting**.

Rather than performing the external gateway operation directly within the API request, the application persists the payment request and an associated outbox message in a single database transaction. A background publisher subsequently delivers the message to RabbitMQ, where a payment consumer processes it through an external payment gateway.

The application also maintains an immutable financial ledger that records payment movements and reversals using balanced debit and credit entries. Database-level enforcement protects posted ledger records against modification and deletion.

Additional application-hardening capabilities include JWT authentication, role-based authorization, centralized exception handling, structured logging with Serilog, and application health checks.

This architecture provides a foundation for reliable payment processing, asynchronous execution, financial record integrity, distributed request protection, retry handling, compensation, and reconciliation.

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
- Supports JWT authentication and role-based authorization.
- Applies global and endpoint-specific distributed rate limits using Redis.
- Uses centralized exception handling and structured application logging.
- Exposes separate liveness and readiness health-check endpoints.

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
              Redis Rate Limiting Middleware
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
               | LedgerTransaction       |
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

Redis provides a shared rate-limiting store for API instances. Authentication, authorization, exception handling, logging, and health checks operate as supporting application infrastructure.

### Processing Flow

1. The client submits a payment request with an `Idempotency-Key`.
2. The request passes through the Redis-backed rate-limiting middleware.
3. The API validates the request and checks account balances.
4. The application begins a database transaction.
5. Sender and receiver account balances are updated.
6. The payment, idempotency record, and outbox message are created.
7. A corresponding double-entry ledger transaction is created, recording a debit against the sender and a credit against the receiver.
8. All changes are committed atomically.
9. `OutboxPublisher` polls pending outbox messages and publishes them to RabbitMQ.
10. The publisher waits for broker confirmation before marking the corresponding outbox message as `Published`.
11. `PaymentConsumer` receives messages from the `payment.initialization` queue.
12. `PaymentMessageHandler` retrieves the associated outbox record and payment, validates the event, and invokes the external payment gateway.
13. Payment and outbox statuses are updated based on gateway processing outcomes.
14. Where a payment requires compensation, the application restores the affected account balances and creates a separate reversal ledger transaction.
15. Original ledger transactions and entries remain unchanged.

## Technology Stack

- **.NET 8**
- ASP.NET Core Web API
- C#
- Entity Framework Core 8
- Pomelo.EntityFrameworkCore.MySql
- MySQL
- RabbitMQ 4.x
- RabbitMQ.Client 7.x
- Redis 7
- StackExchange.Redis
- HTTP Client Factory / HttpClient
- Polly
- Serilog
- Swagger / OpenAPI
- JWT authentication and authorization
- Docker and Docker Compose

## Solution Structure

```text
PaymentIntegration/
├── PaymentLite.Api/
│   ├── Controllers/
│   │   ├── PaymentController.cs
│   │   ├── LedgerAdminController.cs
│   │   └── ...
│   ├── Data/
│   ├── DTOs/
│   ├── Exceptions/
│   ├── Filters/
│   ├── Interface/
│   ├── RateLimiting/
│   │   ├── RedisRateLimitingMiddleware.cs
│   │   │── RedisRateLimitAttribute.cs
│   │   ├── RateLimitPolicies.cs
|   |   └── ...
│   ├── Migrations/
│   ├── Models/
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
│   │   ├── RabbitMqConnectionService.cs
│   │   └── RateLimiting/
│   │       ├── RedisRateLimiter.cs
│   │       └── ...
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

*The structure above highlights principal components. Exact filenames and folder locations may differ as the project evolves.*

## Core Components

### 1. API Layer

`PaymentController` exposes the payment initiation endpoint.

**Endpoint:** `POST /api/payment`

**Required header:** `Idempotency-Key`

The controller delegates payment processing to `PaymentService`, keeping HTTP concerns separate from business logic.

`LedgerAdminController` exposes administrative operations for:

- Initialising opening balances for existing accounts.
- Reconciling account balances against their ledger records.

Administrative operations are protected through role-based authorization.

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
- Retry queues and dead-letter handling for messages that exhaust their processing retries.

**Main queue:** `payment.initialization`

**Dead-letter queue:** `payment.initialization.dlq`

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

### 10. Redis-Backed Distributed Rate Limiting

The application uses Redis and StackExchange.Redis to maintain shared rate-limit counters across API processes.

Unlike an in-memory rate limiter, Redis allows multiple application instances to use a common counter store. This helps enforce consistent limits when requests are distributed across instances.

The implementation uses:

- A shared Redis connection through `IConnectionMultiplexer`.
- A custom `IRedisRateLimiter` abstraction.
- Redis Lua scripting to atomically increment request counters and set expiration.
- A custom `RedisRateLimitingMiddleware`.
- Endpoint-specific rate-limit attributes.
- A global rate limit applied to incoming requests.

#### Rate-Limit Policies

| Policy | Request Limit | Window |
|---|---:|---|
| Global | 200 requests | 5 minute |
| WriteHeavy | 2 requests | 1 minute |
| Sensitive | 1 request | 1 minute |
| PublicRead | 100 requests | 5 minutes |

The policy limits are configurable in the middleware implementation.

The middleware identifies clients using their authenticated user ID where available, falling back to the remote IP address for anonymous requests.

Requests exceeding the applicable limit receive HTTP `429 Too Many Requests`, together with a `Retry-After` header.

The global limit is checked before any endpoint-specific policy. Consequently, a request must pass both the global limit and any applicable endpoint policy.

The shared-counter behaviour has been tested using multiple local API processes connected to the same Redis instance.

### 11. Authentication and Authorization

The application implements JWT-based authentication and role-based authorization.

Authentication endpoints support user registration, login, and retrieving user information.

Administrative operations are protected through authorization policies, including the `AdminOnly` policy.

This separates ordinary API access from privileged ledger administration and other restricted operations.

### 12. Centralized Exception Handling

The application uses ASP.NET Core's centralized exception-handling mechanism through `IExceptionHandler`.

`GlobalExceptionHandler` provides a consistent way to handle unhandled application exceptions.

It:

- Logs exceptions through the application's logging infrastructure.
- Returns standardized `ProblemDetails` responses.
- Maps known application exceptions to appropriate HTTP status codes.
- Avoids exposing internal exception details in production responses.
- Includes development-only diagnostic information where configured.

This keeps exception-handling logic out of individual controllers and promotes consistent API error responses.

### 13. Logging and Observability

The application uses Serilog for structured application logging.

Logging is configured to write to the console and rolling log files.

The file logging configuration includes:

- Daily rolling log files.
- A configurable retention limit.
- File-size limits and rolling.
- Timestamp and log-level information.
- Source context and exception details.

The logging infrastructure uses the standard `ILogger` abstraction within application components, allowing logging to remain decoupled from the underlying provider.

### 14. Application Health Checks

The application exposes separate liveness and readiness endpoints.

| Endpoint | Purpose |
|---|---|
| `/health/live` | Indicates whether the application process is alive. |
| `/health/ready` | Checks whether configured critical dependencies are available. |

The readiness checks include the database and RabbitMQ connection.

Liveness is kept separate from dependency readiness so that a temporary dependency outage does not automatically imply that the application process itself is unhealthy.

These endpoints provide a foundation for container orchestration platforms such as Kubernetes to monitor application availability.

### 15. Repository and Data Access Layers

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
- `User`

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
    "Conn": "Server=localhost;Port=3306;Database=PAYMENTLITEDB;User=your_user;Password=your_password;",
    "Redis": "localhost:6379,abortConnect=false"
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

Keep real database credentials, RabbitMQ passwords, JWT signing keys, Redis credentials where applicable, and gateway secrets out of source control. Use environment variables or a local secrets provider for sensitive configuration.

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

Configure the MySQL connection string, Redis connection string, RabbitMQ connection details, JWT settings, and external gateway credentials.

Use your local development configuration or environment variables.

### 3. Start infrastructure services

Start the Docker Compose services:

```bash
docker compose up -d
```

The development configuration exposes:

| Service | Address |
|---|---|
| RabbitMQ AMQP | `localhost:5672` |
| RabbitMQ Management UI | `http://localhost:15672` |
| Redis | `localhost:6379` |

Use the RabbitMQ credentials configured in your development environment to access the management dashboard.

To verify Redis is running:

```bash
docker exec -it paymentlite-redis redis-cli ping
```

Expected response:

```text
PONG
```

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

The project is being developed incrementally to explore distributed payment processing, accounting integrity, reliability patterns, and backend application hardening.

### Implemented Capabilities

- ASP.NET Core payment API.
- MySQL persistence with Entity Framework Core.
- JWT authentication and role-based authorization.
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
- Consumer retry and dead-letter handling.
- Payment compensation.
- Immutable double-entry ledger.
- Atomic payment ledger posting.
- Compensating ledger reversal transactions.
- Database-trigger enforcement of ledger immutability.
- Opening-balance initialisation for existing accounts.
- Ledger balance verification and account reconciliation.
- Redis-backed distributed rate limiting.
- Centralized exception handling.
- Structured logging with Serilog.
- Application liveness and readiness health checks.
- Docker Compose infrastructure for RabbitMQ and Redis.

### Future Improvements

- Redis failure handling and resilience testing.
- More comprehensive automated unit and integration tests covering payment processing, ledger invariants, concurrency, and message recovery.
- Stronger consumer-side concurrency protection and recovery testing.
- More comprehensive reconciliation and operational reporting.
- Metrics, distributed tracing, and enhanced observability.
- Modular monolith refactoring with clearer separation of Identity, Accounts, Payments, Ledger, and Messaging modules.
- Independent background worker deployment for message publishing and consumption.
- More explicit Saga orchestration and recovery for multi-step payment workflows.
- gRPC for selected synchronous service-to-service communication.
- Redis caching for appropriate reference and read-heavy data.
- Evaluation of independently deployable microservices where justified by system requirements.
- Automated CI/CD pipelines and deployment to Azure.
- Kubernetes deployment, monitoring, scaling, and operational management.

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
| `RedisRateLimiter.cs` | Redis-backed distributed rate-limit implementation |
| `RedisRateLimitingMiddleware.cs` | Applies global and endpoint-specific rate limits |
| `GlobalExceptionHandler.cs` | Centralized exception handling |
| `PaymentLiteDbContext.cs` | EF Core database configuration |
| `SETUP.md` | Supplementary setup instructions |

---

**PaymentIntegration** demonstrates how a conventional payment API can evolve into a reliable asynchronous payment processing system with transactional messaging, idempotency, optimistic concurrency, immutable double-entry accounting, compensation, financial reconciliation, and distributed infrastructure controls.