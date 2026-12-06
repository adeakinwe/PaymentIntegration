using System.Text.Json;
using PaymentLite.Api.Interface;
using PaymentLite.Api.Models;
using PaymentLite.Api.DTOs;

namespace PaymentLite.Api.Services
{
    public class OutboxRecoveryWorker : BackgroundService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<OutboxRecoveryWorker> _logger;

        private const int BatchSize = 10;
        private const int PollingIntervalSeconds = 30;

        public OutboxRecoveryWorker(
            IServiceScopeFactory scopeFactory,
            ILogger<OutboxRecoveryWorker> logger)
        {
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(
            CancellationToken stoppingToken)
        {
            _logger.LogInformation(
                "Outbox Recovery Worker started.");

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await RecoverFailedMessagesAsync(stoppingToken);
                }
                catch (OperationCanceledException)
                    when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(
                        ex,
                        "Error occurred during outbox recovery.");
                }

                await Task.Delay(
                    TimeSpan.FromSeconds(PollingIntervalSeconds),
                    stoppingToken);
            }

            _logger.LogInformation(
                "Outbox Recovery Worker stopped.");
        }

        private async Task RecoverFailedMessagesAsync(CancellationToken cancellationToken)
        {
            using var scope = _scopeFactory.CreateScope();

            var outboxRepo = scope.ServiceProvider
                .GetRequiredService<IOutboxRepository>();

            var publishFailedMessages =
                await outboxRepo.GetPublishFailedMessagesAsync(
                    BatchSize,
                    cancellationToken);

            var consumerFailedMessages =
                await outboxRepo.GetConsumerFailedMessagesAsync(
                    BatchSize,
                    cancellationToken);

            var messages = publishFailedMessages
                .Concat(consumerFailedMessages)
                .ToList();

            foreach (var message in messages)
            {
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    await RecoverPaymentAsync(
                        message,
                        scope.ServiceProvider,
                        cancellationToken);
                }
                catch (OperationCanceledException)
                    when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogError(
                        ex,
                        "Recovery failed for outbox message {MessageId}.",
                        message.Id);
                }
            }
        }
        private async Task RecoverPaymentAsync(
            OutboxMessage message,
            IServiceProvider services,
            CancellationToken cancellationToken)
        {
            var outboxRepo =
                services.GetRequiredService<IOutboxRepository>();

            var paymentRepo =
                services.GetRequiredService<IPaymentRepository>();

            var gateway =
                services.GetRequiredService<IPaymentGateway>();

            var paymentService =
                services.GetRequiredService<IPaymentService>();

            var paymentEvent =
                JsonSerializer.Deserialize<PaymentInitRequestDTO>(
                    message.Payload)
                ?? throw new InvalidOperationException(
                    "Invalid payment event payload.");

            var payment = await paymentRepo.GetByIdAsync(
                paymentEvent.PaymentId);

            if (payment == null)
            {
                throw new InvalidOperationException(
                    $"Payment {paymentEvent.PaymentId} not found.");
            }

            // Do not recover a payment that has already progressed.
            if (payment.Status != "Pending")
            {
                _logger.LogInformation(
                    "Skipping recovery for payment {PaymentId}. " +
                    "Current status: {Status}.",
                    payment.Id,
                    payment.Status);

                return;
            }

            var gatewayResult =
                await gateway.GetPaymentStatusAsync(
                    paymentEvent.IdempotencyKey,
                    cancellationToken);

            if (gatewayResult == null)
            {
                payment.Status = "InitializationFailed";

                await paymentService.CompensatePaymentAsync(
                    payment.Id,
                    cancellationToken);

                message.Status = "Failed";
                message.ProcessedAt = DateTime.UtcNow;

                message.NextAttemptAt = null;
                message.LastError = null;

                await outboxRepo.SaveChangesAsync(cancellationToken);

                _logger.LogWarning(
                    "No gateway transaction found for payment {PaymentId}. " +
                    "Compensation completed.",
                    payment.Id);

                return;
            }
            switch (gatewayResult.Status?.Trim())
            {
                case "Successful":

                    if (string.IsNullOrWhiteSpace(
                        gatewayResult.Reference))
                    {
                        throw new InvalidOperationException(
                            "Gateway reported success without a reference.");
                    }

                    payment.Status = "Initialized";
                    payment.GatewayReference =
                        gatewayResult.Reference;

                    message.Status = "Processed";
                    message.ProcessedAt = DateTime.UtcNow;

                    break;

                case "Pending":

                    payment.Status = "Pending";

                    message.Status = "Processed";
                    message.ProcessedAt = DateTime.UtcNow;

                    break;

                case "Failed":

                    payment.Status = "InitializationFailed";

                    await paymentService.CompensatePaymentAsync(
                        payment.Id,
                        cancellationToken);

                    message.Status = "Failed";
                    message.ProcessedAt = DateTime.UtcNow;

                    _logger.LogWarning(
                        "Payment {PaymentId} failed at the gateway. " +
                        "Compensation completed.",
                        payment.Id);

                    break;

                    case "Not Found":

                    payment.Status = "InitializationFailed";

                    await paymentService.CompensatePaymentAsync(
                        payment.Id,
                        cancellationToken);

                    message.Status = "Failed";
                    message.LastError = "Gateway transaction not found.";
                    message.ProcessedAt = DateTime.UtcNow;

                    _logger.LogWarning(
                        "Payment {PaymentId} not found at the gateway. " +
                        "Compensation completed.",
                        payment.Id);

                break;

                default:

                    throw new InvalidOperationException(
                        $"Unknown gateway status: {gatewayResult.Status}");
            }

            message.NextAttemptAt = null;
            message.LastError = null;

            await outboxRepo.SaveChangesAsync(cancellationToken);

            _logger.LogInformation(
                "Recovery completed for payment {PaymentId}. " +
                "Gateway status: {GatewayStatus}.",
                payment.Id,
                gatewayResult.Status);
        }
    }
}
