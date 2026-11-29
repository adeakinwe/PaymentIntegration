
using PaymentLite.Api.Interface;

namespace PaymentLite.Api.Services
{
    public class OutboxPublisher : BackgroundService
    {
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly RabbitMqPublisher _rabbitMqPublisher;
        private readonly ILogger<OutboxPublisher> _logger;

        private const int BatchSize = 10;
        private const int MaxAttempts = 5;
        private const int InitialDelaySeconds = 5;
        private const int MaxDelaySeconds = 60;

        public OutboxPublisher(
            IServiceScopeFactory scopeFactory,
            RabbitMqPublisher rabbitMqPublisher,
            ILogger<OutboxPublisher> logger)
        {
            _scopeFactory = scopeFactory;
            _rabbitMqPublisher = rabbitMqPublisher;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(
            CancellationToken stoppingToken)
        {
            _logger.LogInformation(
                "Outbox Publisher started.");

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var processedCount =
                        await PublishPendingMessagesAsync(stoppingToken);

                    if (processedCount == 0)
                    {
                        await Task.Delay(
                            TimeSpan.FromSeconds(5),
                            stoppingToken);
                    }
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
                        "Error occurred while publishing outbox messages.");

                    await Task.Delay(
                        TimeSpan.FromSeconds(5),
                        stoppingToken);
                }
            }

            _logger.LogInformation(
                "Outbox Publisher stopped.");
        }

        private async Task<int> PublishPendingMessagesAsync(
            CancellationToken cancellationToken)
        {
            using var scope = _scopeFactory.CreateScope();

            var outboxRepo = scope.ServiceProvider
                .GetRequiredService<IOutboxRepository>();

            var messages = await outboxRepo.GetPendingMessagesAsync(
                BatchSize,
                cancellationToken);

            foreach (var message in messages)
            {
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    await _rabbitMqPublisher.PublishAsync(
                        message.Id,
                        message.Payload,
                        message.Type,
                        cancellationToken);

                    // Only mark as published after broker confirmation.
                    await outboxRepo.MarkAsPublishedAsync(
                        message,
                        cancellationToken);

                    _logger.LogInformation(
                        "Outbox message {MessageId} published to RabbitMQ.",
                        message.Id);
                }
                catch (OperationCanceledException)
                    when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    message.AttemptCount++;

                    message.LastError = ex.Message.Length > 2000
                        ? ex.Message[..2000]
                        : ex.Message;

                    if (message.AttemptCount < MaxAttempts)
                    {
                        var delay = CalculateRetryDelay(
                            message.AttemptCount);

                        message.Status = "Pending";
                        message.NextAttemptAt =
                            DateTime.UtcNow.Add(delay);

                        _logger.LogWarning(
                            ex,
                            "Publishing outbox message {MessageId} failed. " +
                            "Retry {AttemptCount}/{MaxAttempts} scheduled for {NextAttemptAt}.",
                            message.Id,
                            message.AttemptCount,
                            MaxAttempts,
                            message.NextAttemptAt);
                    }
                    else
                    {
                        message.Status = "Failed";
                        message.NextAttemptAt = null;

                        _logger.LogError(
                            ex,
                            "Outbox message {MessageId} permanently failed " +
                            "after {AttemptCount} publishing attempts.",
                            message.Id,
                            message.AttemptCount);
                    }

                    await outboxRepo.SaveChangesAsync(
                        cancellationToken);
                }
            }

            return messages.Count;
        }

        private static TimeSpan CalculateRetryDelay(int attemptCount)
        {
            var baseDelay = Math.Min(
                InitialDelaySeconds * Math.Pow(2, attemptCount - 1),
                MaxDelaySeconds);

            var jitter = Random.Shared.NextDouble() * 0.4 + 0.8;

            var delay = Math.Min(
                baseDelay * jitter,
                MaxDelaySeconds);

            return TimeSpan.FromSeconds(delay);
        }
    }
}
