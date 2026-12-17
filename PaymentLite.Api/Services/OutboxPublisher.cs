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
                            TimeSpan.FromSeconds(10),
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

            var messages = await outboxRepo.ClaimPendingMessagesAsync(
                BatchSize,
                cancellationToken);

            foreach (var message in messages)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var claimId = message.ClaimId
                    ?? throw new InvalidOperationException(
                        $"Outbox message {message.Id} has no claim ID.");

                try
                {   /* Publish to RabbitMQ */
                    await _rabbitMqPublisher.PublishAsync(
                        message.Id,
                        message.Payload,
                        message.Type,
                        cancellationToken);

                    // Mark as published only if this publisher
                    // still owns the message claim.
                    var published =
                        await outboxRepo.MarkAsPublishedAsync(
                            message.Id,
                            claimId,
                            cancellationToken);

                    if (published)
                    {
                        _logger.LogInformation(
                            "Outbox message {MessageId} published to RabbitMQ.",
                            message.Id);
                    }
                    else
                    {
                        _logger.LogWarning(
                            "Outbox message {MessageId} was published, " +
                            "but its claim is no longer owned by this publisher.",
                            message.Id);
                    }
                }
                catch (OperationCanceledException)
                    when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    var attemptCount = message.AttemptCount + 1;

                    var error = ex.Message.Length > 2000
                        ? ex.Message[..2000]
                        : ex.Message;

                    DateTime? nextAttemptAt = null;

                    if (attemptCount < MaxAttempts)
                    {
                        var delay = CalculateRetryDelay(attemptCount);
                        nextAttemptAt = DateTime.UtcNow.Add(delay);
                    }

                    var updated =
                        await outboxRepo.RecordPublishFailureAsync(
                            message.Id,
                            claimId,
                            attemptCount,
                            error,
                            nextAttemptAt,
                            cancellationToken);

                    if (!updated)
                    {
                        _logger.LogWarning(
                            "Could not update failed outbox message {MessageId}. " +
                            "Its claim may have expired or been replaced.",
                            message.Id);

                        continue;
                    }

                    if (nextAttemptAt.HasValue)
                    {
                        _logger.LogWarning(
                            ex,
                            "Publishing outbox message {MessageId} failed. " +
                            "Retry {AttemptCount}/{MaxAttempts} scheduled for {NextAttemptAt}.",
                            message.Id,
                            attemptCount,
                            MaxAttempts,
                            nextAttemptAt);
                    }
                    else
                    {
                        _logger.LogError(
                            ex,
                            "Outbox message {MessageId} permanently failed " +
                            "after {AttemptCount} publishing attempts.",
                            message.Id,
                            attemptCount);
                    }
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
