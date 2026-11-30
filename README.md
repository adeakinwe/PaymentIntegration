# PaymentIntegration

PaymentIntegration is a .NET RESTful payment processing API that demonstrates reliable payment orchestration in a distributed system. It combines **idempotency, optimistic concurrency control, transactional database operations, the transactional outbox pattern, and asynchronous message processing with RabbitMQ**.

Rather than performing the external gateway operation directly within the API request, the application persists the payment request and an associated outbox message in a single database transaction. A background publisher subsequently delivers the message to RabbitMQ, where a payment consumer processes it through an external payment gateway.

This architecture helps separate API availability from gateway processing and provides a foundation for reliable retries, message delivery, and payment reconciliation.

## Overview

The application exposes a payment endpoint that:

- Validates the payment request and required `Idempotency-Key` header.
- Checks sender and receiver account existence.
- Verifies sufficient sender account balance.
- Prevents duplicate payment requests using a client-generated idempotency key.
- Applies optimistic concurrency control to account balance updates.
- Persists payment, idempotency, and outbox records atomically.
- Publishes payment initialization events asynchronously through RabbitMQ.
- Processes payment initialization messages using a background consumer.
- Uses the same idempotency key when communicating with the external payment gateway.
- Updates payment and outbox statuses based on gateway processing outcomes.

## Architecture

The application follows an asynchronous payment processing architecture built around the transactional outbox pattern.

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
          | Payment                 |
          | IdempotencyRecord       |
          | OutboxMessage           |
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
```

### Processing Flow

1. The client submits a payment request with an `Idempotency-Key`.
2. The API validates the request and checks account balances.
3. The application creates the payment, idempotency record, and outbox message within one database transaction.
4. The transaction commits, and the API returns the persisted payment information.
5. `OutboxPublisher` polls pending outbox messages and publishes them to RabbitMQ.
6. The publisher waits for broker confirmation before marking the corresponding outbox message as `Published`.
7. `PaymentConsumer` receives messages from the `payment.initialization` queue.
8. `PaymentMessageHandler` retrieves the associated outbox record and payment, validates the event, and invokes the external gateway.
9. The handler updates payment and outbox statuses according to the gateway response.
10. The consumer acknowledges successfully handled messages. Failed processing is currently retried through message requeueing.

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
- Swagger / OpenAPI
- Docker and Docker Compose

## Solution Structure

```text
PaymentIntegration/
├── PaymentLite.Api/
│   ├── Controllers/
│   ├── Data/
│   ├── DTOs/
│   ├── Interface/
│   ├── Migrations/
│   ├── Models/
│   ├── Repository/
│   ├── Services/
│   │   ├── PaymentService.cs
│   │   ├── PaymentGateway.cs
│   │   ├── PaymentMessageHandler.cs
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
└── README.md
└── DOCKER.md
```

*The structure above highlights the principal components; exact filenames and folder locations may differ as the project evolves.*

## Core Components

### 1. API Layer

`PaymentController` exposes the payment initiation endpoint.

**Endpoint:** `POST /api/payment`

**Required header:** `Idempotency-Key`

The controller delegates payment processing to `PaymentService`, keeping HTTP concerns separate from business logic.

### 2. Payment Service

`PaymentService` handles the initial payment workflow.

Its responsibilities include:

- Validating the idempotency key and payment request.
- Checking whether the idempotency key has already been used.
- Validating sender and receiver accounts.
- Checking available account balance.
- Applying account balance changes with optimistic concurrency control.
- Creating the payment record.
- Creating the idempotency record.
- Creating the corresponding outbox message.
- Persisting these changes within a database transaction.

The external gateway initialization is deliberately separated from this initial API transaction and handled asynchronously by the message-processing pipeline.

### 3. Transactional Outbox

The `OutboxMessage` table provides reliable coordination between MySQL and RabbitMQ.

The payment record, idempotency record, and outbox message are persisted in the same database transaction.

This prevents a situation where the payment is committed successfully but the corresponding message is lost because RabbitMQ is temporarily unavailable.

`OutboxPublisher` runs as a background service and:

- Polls pending outbox messages.
- Publishes messages to RabbitMQ.
- Uses persistent message delivery.
- Waits for publisher confirmations.
- Marks successfully published messages as `Published`.
- Records publication errors and applies retry delays with exponential backoff and jitter.
- Marks messages as `Failed` after the configured publication retry limit.

The outbox status lifecycle includes:

| Status | Meaning |
|---|---|
| `Pending` | Awaiting publication to RabbitMQ |
| `Published` | Successfully published and confirmed by RabbitMQ |
| `Processed` | Payment initialization message handled |
| `Failed` | Processing or publication reached a terminal failure state |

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
8. Updates payment and outbox records.
9. Allows the consumer to acknowledge successfully handled messages.

The handler also attempts to resolve ambiguous gateway outcomes by querying the gateway with the same idempotency key.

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

### 7. Repository and Data Access Layers

The repository layer abstracts database operations through interfaces, including:

- `IAccountRepository`
- `IPaymentRepository`
- `IIdempotencyRepository`
- `IOutboxRepository`

`PaymentLiteDbContext` manages persistence using Entity Framework Core and MySQL.

The principal entities include:

- `Account`
- `Payment`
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

Idempotency is implemented at two boundaries:

**API boundary**

The client supplies an `Idempotency-Key`, which is persisted in the `IdempotencyRecords` table and protected by a unique constraint.

This prevents duplicate API requests from creating independent payment operations with the same key.

**Gateway boundary**

The same idempotency key is passed to the external payment gateway.

This protects against duplicate gateway initialization when messages are retried or a previous gateway response is ambiguous.

The approach is designed around at-least-once message delivery: a message may be delivered more than once, so payment processing must remain safe under repeated delivery.

## Concurrency and Data Integrity

The application uses optimistic concurrency control through `Account.Version`.

Account updates are protected against concurrent modifications, helping prevent two simultaneous payment requests from incorrectly spending the same available balance.

The initial payment transaction ensures that the following database changes commit or roll back together:

- Account balance updates.
- Payment creation.
- Idempotency record creation.
- Outbox message creation.

This preserves consistency between the payment request and the event scheduled for asynchronous processing.

## Message Delivery and Reliability

The RabbitMQ integration uses manual acknowledgements and publisher confirmations.

The intended delivery model is **at-least-once**, not exactly-once.

Consequently:

- A publisher may republish a message if it cannot confirm whether a previous publish succeeded.
- A consumer may receive a message again if the application stops before acknowledging it.
- The handler checks persisted outbox state to avoid reprocessing messages that have already reached a terminal state.
- Gateway idempotency provides an additional safeguard against duplicate initialization.

The current consumer uses delayed requeueing when processing throws an exception. A dedicated dead-letter queue and more granular retry policies remain further reliability improvements.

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
- An external payment gateway account and credentials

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

The project is being developed incrementally to explore distributed payment processing and reliability patterns.

Implemented components include:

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

Further improvements include:

- Dead-letter exchange and dead-letter queue.
- Dedicated retry queues with controlled retry policies.
- Atomic outbox message claiming for multiple publisher instances.
- Stronger consumer-side concurrency protection.
- Idempotent compensation and reconciliation workflows.
- Automated integration and failure-recovery testing.
- Monitoring, structured tracing, and operational metrics.

## Reference Files

| File | Responsibility |
|---|---|
| `Program.cs` | Application startup and dependency injection |
| `PaymentController.cs` | Payment API endpoint |
| `PaymentService.cs` | Initial payment orchestration and database transaction |
| `PaymentGateway.cs` | External gateway communication |
| `PaymentMessageHandler.cs` | Asynchronous payment processing |
| `OutboxPublisher.cs` | Publishes pending outbox messages |
| `PaymentConsumer.cs` | Consumes RabbitMQ messages |
| `RabbitMqPublisher.cs` | RabbitMQ message publishing |
| `RabbitMqConnectionService.cs` | RabbitMQ connection lifecycle |
| `PaymentLiteDbContext.cs` | EF Core database configuration |
| `SETUP.md` | Supplementary setup instructions |

---

**PaymentIntegration** demonstrates how a conventional payment API can evolve into an asynchronous, message-driven system using transactional outbox, RabbitMQ, idempotency, and optimistic concurrency control.