using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace PaymentLite.Api.Services
{
    public class RabbitMqPublisher : IAsyncDisposable
    {
        private readonly RabbitMqConnectionService _connectionService;
        private readonly RabbitMqOptions _options;

        private IChannel? _channel;
        private readonly SemaphoreSlim _publishLock = new(1, 1);

        public RabbitMqPublisher(
            RabbitMqConnectionService connectionService,
            IOptions<RabbitMqOptions> options)
        {
            _connectionService = connectionService;
            _options = options.Value;
        }

        public async Task PublishAsync(
            long outboxMessageId,
            string payload,
            string messageType,
            CancellationToken cancellationToken = default)
        {
            await _publishLock.WaitAsync(cancellationToken);

            try
            {
                if (_channel == null || !_channel.IsOpen)
                {
                    var connection = await _connectionService
                        .WaitForConnectionAsync(cancellationToken);

                    var channelOptions = new CreateChannelOptions(
                        publisherConfirmationsEnabled: true,
                        publisherConfirmationTrackingEnabled: true);

                    _channel = await connection.CreateChannelAsync(
                        channelOptions,
                        cancellationToken);
                }
                
                var body = Encoding.UTF8.GetBytes(payload);

                var properties = new BasicProperties
                {
                    ContentType = "application/json",
                    Persistent = true,
                    MessageId = outboxMessageId.ToString(),
                    Type = messageType
                };

                await _channel.BasicPublishAsync(
                    exchange: string.Empty,
                    routingKey: _options.QueueName,
                    mandatory: true,
                    basicProperties: properties,
                    body: body,
                    cancellationToken: cancellationToken);
            }
            finally
            {
                _publishLock.Release();
            }
        }

        // Test publish
        public Task PublishTestMessageAsync(
            CancellationToken cancellationToken = default)
        {
            var payload = JsonSerializer.Serialize(new
            {
                Message = "Hello from PaymentIntegration",
                CreatedAt = DateTime.UtcNow
            });

            return PublishAsync(
                0,
                payload,
                "TestMessage",
                cancellationToken);
        }

        public async ValueTask DisposeAsync()
        {
            if (_channel != null)
            {
                await _channel.DisposeAsync();
                _channel = null;
            }

            _publishLock.Dispose();
        }

        public async Task PublishToDeadLetterQueueAsync(
            byte[] body,
            IReadOnlyBasicProperties originalProperties,
            CancellationToken cancellationToken = default)
        {
            var connection = await _connectionService
                .WaitForConnectionAsync(cancellationToken);

            await using var channel =
                await connection.CreateChannelAsync(
                    new CreateChannelOptions(
                        publisherConfirmationsEnabled: true,
                        publisherConfirmationTrackingEnabled: true),
                    cancellationToken: cancellationToken);
            var properties = new BasicProperties
            {
                Persistent = true,
                MessageId = originalProperties.MessageId,
                Type = originalProperties.Type,
                ContentType = originalProperties.ContentType,
                Headers = originalProperties.Headers is null
                    ? new Dictionary<string, object?>()
                    : new Dictionary<string, object?>(
                        originalProperties.Headers)
            };

            properties.Headers["x-terminal-reason"] =
                "Maximum retry attempts exceeded";

            await channel.BasicPublishAsync(
                exchange: "payment.dlx",
                routingKey: "payment.initialization.dead",
                mandatory: true,
                basicProperties: properties,
                body: body,
                cancellationToken: cancellationToken);
        }
    }
}