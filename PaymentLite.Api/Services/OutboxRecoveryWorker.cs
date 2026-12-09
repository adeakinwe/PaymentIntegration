using System.Text.Json;
using PaymentLite.Api.Interface;
using PaymentLite.Api.Models;
using PaymentLite.Api.DTOs;
using PaymentLite.Api.Common;
using PaymentLite.Api.Data;

namespace PaymentLite.Api.Services
{
    public class OutboxRecoveryWorker : BackgroundService
    {
        private readonly PaymentLiteDbContext _context;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<OutboxRecoveryWorker> _logger;

        private const int BatchSize = 10;
        private const int PollingIntervalSeconds = 30;

        public OutboxRecoveryWorker(
            PaymentLiteDbContext context,
            IServiceScopeFactory scopeFactory,
            ILogger<OutboxRecoveryWorker> logger)
        {
            _context = context;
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
            var claimId = Guid.NewGuid().ToString("N");

            var claimed = await paymentRepo.TryClaimPaymentAsync(
                payment.Id,
                claimId,
                cancellationToken);

            if (!claimed)
            {
                _logger.LogInformation(
                    "Skipping recovery for payment {PaymentId}. " +
                    "It is already being processed or has reached a terminal state.",
                    payment.Id);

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

                    var updated = await paymentRepo.UpdateClaimedPaymentAsync(
                        payment.Id,
                        claimId,
                        PaymentStatus.Initialized,
                        gatewayResult.Reference,
                        cancellationToken);

                    if (!updated)
                        throw new InvalidOperationException(
                            $"Processing claim lost for payment {payment.Id}.");

                    message.Status = "Processed";
                    message.ProcessedAt = DateTime.UtcNow;
                    break;

                case "Pending":

                    var updated_ = await paymentRepo.UpdateClaimedPaymentAsync(
                        payment.Id,
                        claimId,
                        PaymentStatus.Pending,
                        null,
                        cancellationToken);

                    if (!updated_)
                        throw new InvalidOperationException(
                            $"Processing claim lost for payment {payment.Id}.");

                    message.Status = "Processed";
                    message.ProcessedAt = DateTime.UtcNow;
                    break;

                case "Failed":

                    var updated__ = await paymentRepo.UpdateClaimedPaymentAsync(
                        payment.Id,
                        claimId,
                        PaymentStatus.InitializationFailed,
                        null,
                        cancellationToken);

                    if (!updated__)
                        throw new InvalidOperationException(
                            $"Processing claim lost for payment {payment.Id}.");

                    await _context.Entry(payment).ReloadAsync(cancellationToken);
                    await paymentService.CompensatePaymentAsync(
                        payment.Id,
                        cancellationToken);

                    message.Status = "Failed";
                    message.ProcessedAt = DateTime.UtcNow;

                    break;

                case "Not Found":

                    var updated___ = await paymentRepo.UpdateClaimedPaymentAsync(
                        payment.Id,
                        claimId,
                        PaymentStatus.InitializationFailed,
                        null,
                        cancellationToken);

                    if (!updated___)
                        throw new InvalidOperationException(
                            $"Processing claim lost for payment {payment.Id}.");

                    await _context.Entry(payment).ReloadAsync(cancellationToken);
                    await paymentService.CompensatePaymentAsync(
                        payment.Id,
                        cancellationToken);

                    message.Status = "Failed";
                    message.LastError = "Gateway transaction not found.";
                    message.ProcessedAt = DateTime.UtcNow;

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
