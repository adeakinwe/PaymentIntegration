using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace PaymentLite.Api.Services;

public class RabbitMqConnectionService : BackgroundService
{
    private readonly RabbitMqOptions _options;
    private readonly ILogger<RabbitMqConnectionService> _logger;

    private IConnection? _connection;

    private readonly SemaphoreSlim _connectionLock = new(1, 1);

    private readonly TaskCompletionSource<bool> _connectionReady =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private const string DeadLetterExchange = "payment.dlx";
    private const string DeadLetterQueue = "payment.initialization.dlq";
    private const string DeadLetterRoutingKey = "payment.initialization.dead";
    private const string RetryQueue = "payment.initialization.retry";
    private const string RetryRoutingKey = "payment.initialization.retry";

    private const int RetryDelaySeconds = 10;

    public IConnection Connection =>
        _connection is { IsOpen: true } connection
            ? connection
            : throw new InvalidOperationException(
                "RabbitMQ connection is not available.");

    public RabbitMqConnectionService(
        IOptions<RabbitMqOptions> options,
        ILogger<RabbitMqConnectionService> logger)
    {
        _options = options.Value;
        _logger = logger;
    }

    public async Task<IConnection> WaitForConnectionAsync(
        CancellationToken cancellationToken = default)
    {
        await _connectionReady.Task.WaitAsync(cancellationToken);

        while (_connection is not { IsOpen: true })
        {
            await Task.Delay(
                TimeSpan.FromSeconds(1),
                cancellationToken);
        }

        return _connection!;
    }

    protected override async Task ExecuteAsync(
        CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ConnectAsync(stoppingToken);

                _logger.LogInformation(
                    "Successfully connected to RabbitMQ.");

                return;
            }
            catch (OperationCanceledException)
                when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "Unable to connect to RabbitMQ. Retrying in {Delay} seconds.",
                    RetryDelaySeconds);
            }

            try
            {
                await Task.Delay(
                    TimeSpan.FromSeconds(RetryDelaySeconds),
                    stoppingToken);
            }
            catch (OperationCanceledException)
                when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
        }
    }

    private async Task ConnectAsync(
        CancellationToken cancellationToken)
    {
        await _connectionLock.WaitAsync(cancellationToken);

        try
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

            var connection = await factory.CreateConnectionAsync(
                cancellationToken);

            try
            {
                await using var channel =
                    await connection.CreateChannelAsync(
                        cancellationToken: cancellationToken);

                // Main payment queue
                await channel.QueueDeclareAsync(
                    queue: _options.QueueName,
                    durable: true,
                    exclusive: false,
                    autoDelete: false,
                    arguments: new Dictionary<string, object?>
                    {
                        ["x-dead-letter-exchange"] = DeadLetterExchange,
                        ["x-dead-letter-routing-key"] = RetryRoutingKey
                    },
                    cancellationToken: cancellationToken);
                    
                // Dead-letter exchange
                await channel.ExchangeDeclareAsync(
                    exchange: DeadLetterExchange,
                    type: ExchangeType.Direct,
                    durable: true,
                    autoDelete: false,
                    arguments: null,
                    cancellationToken: cancellationToken);

                // Dead-letter queue
                await channel.QueueDeclareAsync(
                    queue: DeadLetterQueue,
                    durable: true,
                    exclusive: false,
                    autoDelete: false,
                    arguments: null,
                    cancellationToken: cancellationToken);

                // Bind Dead-letter queue to Exchange
                await channel.QueueBindAsync(
                    queue: DeadLetterQueue,
                    exchange: DeadLetterExchange,
                    routingKey: DeadLetterRoutingKey,
                    cancellationToken: cancellationToken);

                // Retry queue
                await channel.QueueDeclareAsync(
                    queue: RetryQueue,
                    durable: true,
                    exclusive: false,
                    autoDelete: false,
                    arguments: new Dictionary<string, object?>
                    {
                        ["x-message-ttl"] = RetryDelaySeconds * 1000,
                        ["x-dead-letter-exchange"] = "",
                        ["x-dead-letter-routing-key"] = _options.QueueName
                    },
                    cancellationToken: cancellationToken);

                // Bind Retry queue to Exchange
                await channel.QueueBindAsync(
                    queue: RetryQueue,
                    exchange: DeadLetterExchange,
                    routingKey: RetryRoutingKey,
                    cancellationToken: cancellationToken);

                _connection = connection;

                _connectionReady.TrySetResult(true);

                _logger.LogInformation(
                    "RabbitMQ topology initialized. Main queue: {QueueName}, DLQ: {DeadLetterQueue}",
                    _options.QueueName,
                    DeadLetterQueue);
            }
            catch
            {
                await connection.DisposeAsync();
                throw;
            }
        }
        finally
        {
            _connectionLock.Release();
        }
    }

    public override async Task StopAsync(
        CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);

        if (_connection is not null)
        {
            await _connection.DisposeAsync();
            _connection = null;
        }
    }
}