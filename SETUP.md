# PaymentIntegration – Setup Guide

This guide explains how to set up, configure, build, and run the PaymentIntegration API locally.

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

1. The payment, idempotency record, and outbox message are saved in MySQL.
2. The outbox publisher publishes the message to RabbitMQ.
3. RabbitMQ confirms message receipt.
4. The outbox record transitions to `Published`.
5. The payment consumer receives and processes the message.
6. The payment and outbox records are updated according to the gateway response.
7. Successfully handled messages are acknowledged.

## 12. Build and Publish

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

## 13. Running the Application – Quick Reference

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
| Messages remain in the queue | Inspect consumer logs, message status, and unacknowledged messages |
| Gateway initialization failure | Verify gateway credentials, endpoint configuration, and network connectivity |

## Important Notes

- MySQL is the source of truth for payment and outbox records.
- RabbitMQ is used for asynchronous message delivery.
- The transactional outbox ensures payment persistence and event creation occur within the same database transaction.
- RabbitMQ message delivery is at-least-once; consumers must account for duplicate delivery.
- The same idempotency key is reused when communicating with the external payment gateway.
- The current consumer uses delayed requeueing for processing failures. Dedicated retry queues and dead-letter handling are future improvements.