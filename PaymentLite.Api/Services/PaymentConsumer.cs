using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using System.Collections;
using System.Text;
using PaymentLite.Api.Interface;

namespace PaymentLite.Api.Services
{
    public class PaymentConsumer : BackgroundService
    {
        private readonly RabbitMqConnectionService _connectionService;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly RabbitMqOptions _options;
        private readonly ILogger<PaymentConsumer> _logger;
        private readonly RabbitMqPublisher _publisher;
        private const string RetryQueueName = "payment.initialization.retry";

        public PaymentConsumer(
            RabbitMqConnectionService connectionService,
            IServiceScopeFactory scopeFactory,
            IOptions<RabbitMqOptions> options,
            ILogger<PaymentConsumer> logger,
            RabbitMqPublisher publisher)
        {
            _connectionService = connectionService;
            _scopeFactory = scopeFactory;
            _options = options.Value;
            _logger = logger;
            _publisher = publisher;
        }

        protected override async Task ExecuteAsync(
            CancellationToken stoppingToken)
        {
            var connection = await _connectionService
                .WaitForConnectionAsync(stoppingToken);

            await using var channel =
                await connection.CreateChannelAsync(
                    cancellationToken: stoppingToken);
                    
            // Process one message at a time.
            await channel.BasicQosAsync(
                prefetchSize: 0,
                prefetchCount: 1,
                global: false,
                cancellationToken: stoppingToken);

            var consumer = new AsyncEventingBasicConsumer(channel);

            consumer.ReceivedAsync += async (_, eventArgs) =>
            {
                var messageId = eventArgs.BasicProperties.MessageId;

                _logger.LogInformation(
                    "Received RabbitMQ message {MessageId}. Redelivered: {Redelivered}",
                    messageId,
                    eventArgs.Redelivered);

                try
                {
                    if (string.IsNullOrWhiteSpace(messageId))
                    {
                        throw new InvalidOperationException(
                            "RabbitMQ message has no MessageId.");
                    }

                    // Create a fresh scope for this delivery.
                    using var scope = _scopeFactory.CreateScope();

                    var handler = scope.ServiceProvider
                        .GetRequiredService<PaymentMessageHandler>();

                    await handler.HandleAsync(
                        messageId,
                        stoppingToken);

                    // ACK only after the handler has completed.
                    await channel.BasicAckAsync(
                        deliveryTag: eventArgs.DeliveryTag,
                        multiple: false,
                        cancellationToken: stoppingToken);

                    _logger.LogInformation(
                        "Message {MessageId} successfully acknowledged.",
                        messageId);
                }
                catch (OperationCanceledException)
                    when (stoppingToken.IsCancellationRequested)
                {
                    // Leave unacknowledged.
                    // RabbitMQ will redeliver when the channel closes.
                    throw;
                }
                catch (Exception ex)
                {
                    _logger.LogError(
                        ex,
                        "Failed to process payment message {MessageId}",
                        messageId);

                    var retryCount = GetRetryCount(
                        eventArgs.BasicProperties.Headers);

                    _logger.LogInformation(
                        "Processing message {MessageId}. Retry count: {RetryCount}",
                        messageId,
                        retryCount);

                    if (retryCount >= 3)
                    {
                        // First, publish to DLQ and await broker confirmation.
                        await _publisher.PublishToDeadLetterQueueAsync(
                            eventArgs.Body.ToArray(),
                            eventArgs.BasicProperties,
                            stoppingToken);

                        // Update the corresponding database outbox record.
                        if (long.TryParse(messageId, out var outboxId))
                        {
                            using var scope = _scopeFactory.CreateScope();

                            var outboxRepo = scope.ServiceProvider
                                .GetRequiredService<IOutboxRepository>();

                            var outboxMessage = await outboxRepo.GetByIdAsync(
                                outboxId,
                                stoppingToken);

                            if (outboxMessage != null &&
                                outboxMessage.Status == "Published")
                            {
                                outboxMessage.Status = "ConsumerFailed";

                                outboxMessage.LastError = ex.Message.Length > 2000
                                    ? ex.Message[..2000]
                                    : ex.Message;

                                outboxMessage.NextAttemptAt = null;

                                await outboxRepo.SaveChangesAsync(stoppingToken);
                            }
                        }

                        // Acknowledge only after DLQ publication and DB update.
                        await channel.BasicAckAsync(
                            eventArgs.DeliveryTag,
                            multiple: false,
                            cancellationToken: stoppingToken);

                        _logger.LogWarning(
                            "Message {MessageId} moved to DLQ after {RetryCount} retries.",
                            messageId,
                            retryCount);
                    }
                    else
                    {
                        await channel.BasicNackAsync(
                            deliveryTag: eventArgs.DeliveryTag,
                            multiple: false,
                            requeue: false);
                    }
                }
            };

            await channel.BasicConsumeAsync(
                queue: _options.QueueName,
                autoAck: false,
                consumer: consumer,
                cancellationToken: stoppingToken);

            _logger.LogInformation(
                "Payment consumer listening on {QueueName}.",
                _options.QueueName);

            try
            {
                await Task.Delay(
                    Timeout.Infinite,
                    stoppingToken);
            }
            catch (OperationCanceledException)
                when (stoppingToken.IsCancellationRequested)
            {
                // Normal application shutdown.
            }
        }

        private static int GetRetryCount(IDictionary<string, object?>? headers)
        {
            if (headers is null ||
                !headers.TryGetValue("x-death", out var deathHeader) ||
                deathHeader is not IEnumerable deaths)
            {
                return 0;
            }

            long retryCount = 0;

            foreach (var death in deaths)
            {
                if (death is not IDictionary entry)
                    continue;

                var queue = GetHeaderText(entry["queue"]);
                var reason = GetHeaderText(entry["reason"]);

                if (queue == RetryQueueName &&
                    reason == "expired" &&
                    entry["count"] is not null)
                {
                    retryCount += Convert.ToInt64(entry["count"]);
                }
            }

            return (int)Math.Min(retryCount, int.MaxValue);
        }

        private static string? GetHeaderText(object? value)
        {
            return value switch
            {
                byte[] bytes => Encoding.UTF8.GetString(bytes),
                string text => text,
                _ => null
            };
        }
    }
}
