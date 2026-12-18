using PaymentLite.Api.Interface;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace PaymentLite.Api.Services
{
    public class DeadLetterCleanupConsumer : BackgroundService
    {
        private readonly RabbitMqConnectionService _connectionService;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly ILogger<DeadLetterCleanupConsumer> _logger;

        private const string DeadLetterQueue =
            "payment.initialization.dlq";

        private const int CheckIntervalSeconds = 10;

        public DeadLetterCleanupConsumer(
            RabbitMqConnectionService connectionService,
            IServiceScopeFactory scopeFactory,
            ILogger<DeadLetterCleanupConsumer> logger)
        {
            _connectionService = connectionService;
            _scopeFactory = scopeFactory;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(
            CancellationToken stoppingToken)
        {
            var connection = await _connectionService
                .WaitForConnectionAsync(stoppingToken);

            await using var channel =
                await connection.CreateChannelAsync(
                    new CreateChannelOptions(
                        publisherConfirmationsEnabled: true,
                        publisherConfirmationTrackingEnabled: true),
                    cancellationToken: stoppingToken);
                    
            await channel.BasicQosAsync(
                prefetchSize: 0,
                prefetchCount: 1,
                global: false,
                cancellationToken: stoppingToken);

            var consumer = new AsyncEventingBasicConsumer(channel);

            consumer.ReceivedAsync += async (_, eventArgs) =>
            {
                var messageId = eventArgs.BasicProperties.MessageId;

                if (!long.TryParse(messageId, out var outboxId))
                {
                    _logger.LogError(
                        "Invalid MessageId {MessageId} in DLQ.",
                        messageId);

                    // Leave unacknowledged for investigation.
                    return;
                }

                _logger.LogInformation(
                    "Checking resolution of DLQ message {MessageId}.",
                    outboxId);

                while (!stoppingToken.IsCancellationRequested)
                {
                    using var scope = _scopeFactory.CreateScope();

                    var outboxRepository =
                        scope.ServiceProvider.GetRequiredService<IOutboxRepository>();

                    var outboxMessage =
                        await outboxRepository.GetByIdAsync(
                            outboxId,
                            stoppingToken);

                    if (outboxMessage == null)
                    {
                        _logger.LogWarning(
                            "Outbox record {MessageId} not found. " +
                            "DLQ message remains unacknowledged.",
                            outboxId);
                    }
                    else if (outboxMessage.Status is "Processed" or "Failed")
                    {
                        await channel.BasicAckAsync(
                            eventArgs.DeliveryTag,
                            multiple: false,
                            cancellationToken: stoppingToken);

                        _logger.LogInformation(
                            "DLQ message {MessageId} acknowledged. " +
                            "Final status: {Status}.",
                            outboxId,
                            outboxMessage.Status);

                        return;
                    }

                    await Task.Delay(
                        TimeSpan.FromSeconds(CheckIntervalSeconds),
                        stoppingToken);
                }
            };

            await channel.BasicConsumeAsync(
                queue: DeadLetterQueue,
                autoAck: false,
                consumer: consumer,
                cancellationToken: stoppingToken);

            await Task.Delay(
                Timeout.Infinite,
                stoppingToken);
        }
    }
}