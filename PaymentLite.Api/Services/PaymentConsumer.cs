
using System.Text;
using Microsoft.Extensions.Options;
//using PaymentLite.Api.Configurations;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;

namespace PaymentLite.Api.Services
{
    public class PaymentConsumer : BackgroundService
    {
        private readonly RabbitMqConnectionService _connectionService;
        private readonly RabbitMqOptions _options;
        private readonly ILogger<PaymentConsumer> _logger;

        public PaymentConsumer(
            RabbitMqConnectionService connectionService,
            IOptions<RabbitMqOptions> options,
            ILogger<PaymentConsumer> logger)
        {
            _connectionService = connectionService;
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

            // Limit unacknowledged deliveries to one.
            await channel.BasicQosAsync(
                prefetchSize: 0,
                prefetchCount: 1,
                global: false,
                cancellationToken: stoppingToken);

            var consumer = new AsyncEventingBasicConsumer(channel);

            consumer.ReceivedAsync += async (_, eventArgs) =>
            {
                // Copy the message body before leaving the callback.
                var body = eventArgs.Body.ToArray();

                var message = Encoding.UTF8.GetString(body);

                _logger.LogInformation(
                    "RabbitMQ message received. " +
                    "MessageId: {MessageId}, Type: {MessageType}, " +
                    "Redelivered: {Redelivered}, Payload: {Payload}",
                    eventArgs.BasicProperties.MessageId,
                    eventArgs.BasicProperties.Type,
                    eventArgs.Redelivered,
                    message);

                // Deliberately no ACK or NACK yet.
                // We will acknowledge only after payment processing.
                await Task.CompletedTask;
            };

            await channel.BasicConsumeAsync(
                queue: _options.QueueName,
                autoAck: false,
                consumer: consumer,
                cancellationToken: stoppingToken);

            _logger.LogInformation(
                "Payment consumer listening on queue {QueueName}.",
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
