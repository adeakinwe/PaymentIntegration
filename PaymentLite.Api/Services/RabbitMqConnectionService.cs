using Microsoft.Extensions.Options;
using PaymentLite.Api;
using RabbitMQ.Client;

public class RabbitMqConnectionService : IHostedService, IAsyncDisposable
{
    private readonly RabbitMqOptions _options;
    private readonly ILogger<RabbitMqConnectionService> _logger;

    private IConnection? _connection;

    private const string DeadLetterExchange = "payment.dlx";
    private const string DeadLetterQueue = "payment.initialization.dlq";
    private const string DeadLetterRoutingKey = "payment.initialization.dead";
    private const string RetryQueue = "payment.initialization.retry";
    private const string RetryRoutingKey = "payment.initialization.retry";
    private const int RetryDelayMilliseconds = 10000;

    public IConnection Connection =>
        _connection ?? throw new InvalidOperationException(
            "RabbitMQ connection has not been established.");

    public RabbitMqConnectionService(
        IOptions<RabbitMqOptions> options,
        ILogger<RabbitMqConnectionService> logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var factory = new ConnectionFactory
        {
            HostName = _options.HostName,
            Port = _options.Port,
            UserName = _options.UserName,
            Password = _options.Password,

            AutomaticRecoveryEnabled = true,
            NetworkRecoveryInterval = TimeSpan.FromSeconds(10),

            ClientProvidedName = "PaymentIntegration.API"
        };

        _connection = await factory.CreateConnectionAsync(
            cancellationToken);

        await using var channel =
            await _connection.CreateChannelAsync(
                cancellationToken: cancellationToken);

        // 1. Declare the existing main payment queue.
        await channel.QueueDeclareAsync(
            queue: _options.QueueName,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: null,
            cancellationToken: cancellationToken);

        // 2. Declare the dead-letter exchange.
        await channel.ExchangeDeclareAsync(
            exchange: DeadLetterExchange,
            type: ExchangeType.Direct,
            durable: true,
            autoDelete: false,
            arguments: null,
            cancellationToken: cancellationToken);

        // 3. Declare the dead-letter queue.
        await channel.QueueDeclareAsync(
            queue: DeadLetterQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: null,
            cancellationToken: cancellationToken);

        // 4. Bind the dead-letter queue to the exchange.
        await channel.QueueBindAsync(
            queue: DeadLetterQueue,
            exchange: DeadLetterExchange,
            routingKey: DeadLetterRoutingKey,
            cancellationToken: cancellationToken);

        // 5. Declare the retry queue
        await channel.QueueDeclareAsync(
            queue: RetryQueue,
            durable: true,
            exclusive: false,
            autoDelete: false,
            arguments: new Dictionary<string, object?>
            {
                ["x-message-ttl"] = RetryDelayMilliseconds,
                ["x-dead-letter-exchange"] = "",
                ["x-dead-letter-routing-key"] = _options.QueueName
            },
            cancellationToken: cancellationToken);

        // 6. Bind the retry queue to the exchange
        await channel.QueueBindAsync(
            queue: RetryQueue,
            exchange: DeadLetterExchange,
            routingKey: RetryRoutingKey,
            cancellationToken: cancellationToken);

        _logger.LogInformation(
            "Connected to RabbitMQ. Main queue: {QueueName}, DLQ: {DeadLetterQueue}",
            _options.QueueName,
            DeadLetterQueue);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await DisposeAsync();
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null)
        {
            await _connection.DisposeAsync();
            _connection = null;
        }
    }
}