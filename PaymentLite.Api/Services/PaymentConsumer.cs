using Microsoft.Extensions.Options;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace PaymentLite.Api.Services
{
    public class PaymentConsumer : BackgroundService
    {
        private readonly RabbitMqConnectionService _connectionService;
        private readonly IServiceScopeFactory _scopeFactory;
        private readonly RabbitMqOptions _options;
        private readonly ILogger<PaymentConsumer> _logger;

        public PaymentConsumer(
            RabbitMqConnectionService connectionService,
            IServiceScopeFactory scopeFactory,
            IOptions<RabbitMqOptions> options,
            ILogger<PaymentConsumer> logger)
        {
            _connectionService = connectionService;
            _scopeFactory = scopeFactory;
            _options = options.Value;
            _logger = logger;
        }

        protected override async Task ExecuteAsync(
            CancellationToken stoppingToken)
        {
            await using var channel =
                await _connectionService.Connection
                    .CreateChannelAsync(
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
                        "Processing failed for message {MessageId}.",
                        messageId);

                    try
                    {
                        // Temporary retry strategy.
                        await Task.Delay(
                            TimeSpan.FromSeconds(5),
                            stoppingToken);

                        await channel.BasicNackAsync(
                            deliveryTag: eventArgs.DeliveryTag,
                            multiple: false,
                            requeue: false,
                            cancellationToken: stoppingToken);

                        _logger.LogWarning(
                            "Message {MessageId} rejected and requeued.",
                            messageId);
                    }
                    catch (OperationCanceledException)
                        when (stoppingToken.IsCancellationRequested)
                    {
                        throw;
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
    }
}
