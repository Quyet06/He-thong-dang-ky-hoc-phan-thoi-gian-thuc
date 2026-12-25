using System.Text;
using System.Text.Json;
using RabbitMQ.Client;
using Registration.Contracts;

namespace Registration.Api.Services;

/// <summary>
/// Publishes registration lifecycle events to the RabbitMQ topic exchange using a shared long-lived connection.
/// </summary>
public sealed class RabbitMqEventPublisher(
    IConfiguration configuration,
    ILogger<RabbitMqEventPublisher> logger) : IAsyncDisposable
{
    private readonly ConnectionFactory _factory = new()
    {
        HostName = configuration["RabbitMq:HostName"] ?? "localhost",
        Port = configuration.GetValue<int?>("RabbitMq:Port") ?? 5672,
        UserName = configuration["RabbitMq:UserName"] ?? "guest",
        Password = configuration["RabbitMq:Password"] ?? "guest",
        AutomaticRecoveryEnabled = true,
        NetworkRecoveryInterval = TimeSpan.FromSeconds(10)
    };

    private readonly SemaphoreSlim _connectionLock = new(1, 1);
    private IConnection? _connection;

    public async Task<bool> PublishAsync(
        RegistrationEventMessage message,
        CancellationToken cancellationToken)
    {
        var routingKey = RegistrationEventRouting.GetRoutingKey(message.EventType);

        try
        {
            var connection = await GetOrCreateConnectionAsync(cancellationToken);
            await using var channel = await connection.CreateChannelAsync(cancellationToken: cancellationToken);

            await channel.ExchangeDeclareAsync(
                exchange: MessagingNames.RegistrationEventsExchange,
                type: ExchangeType.Topic,
                durable: true,
                autoDelete: false,
                arguments: null,
                cancellationToken: cancellationToken);

            var body = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(message));
            var properties = new BasicProperties
            {
                ContentType = "application/json",
                MessageId = message.EventId.ToString(),
                Type = message.EventType,
                AppId = "Registration.Api",
                Persistent = true
            };

            await channel.BasicPublishAsync(
                exchange: MessagingNames.RegistrationEventsExchange,
                routingKey: routingKey,
                mandatory: false,
                basicProperties: properties,
                body: body,
                cancellationToken: cancellationToken);

            logger.LogInformation(
                "RabbitMQ da phat su kien {EventType} v{Version} ({EventId}) len exchange {Exchange} voi routing key {RoutingKey} cho dang ky {RegistrationId}",
                message.EventType,
                message.Version,
                message.EventId,
                MessagingNames.RegistrationEventsExchange,
                routingKey,
                message.RegistrationId);

            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(
                ex,
                "Khong the phat su kien {EventType} ({RoutingKey}) cho dang ky {RegistrationId} toi RabbitMQ ({Host}:{Port}).",
                message.EventType,
                routingKey,
                message.RegistrationId,
                _factory.HostName,
                _factory.Port);

            return false;
        }
    }

    private async Task<IConnection> GetOrCreateConnectionAsync(CancellationToken cancellationToken)
    {
        if (_connection is { IsOpen: true })
        {
            return _connection;
        }

        await _connectionLock.WaitAsync(cancellationToken);
        try
        {
            if (_connection is { IsOpen: true })
            {
                return _connection;
            }

            if (_connection is not null)
            {
                await _connection.DisposeAsync();
                _connection = null;
            }

            _connection = await _factory.CreateConnectionAsync(cancellationToken);
            logger.LogInformation(
                "Da ket noi RabbitMQ tai {Host}:{Port}",
                _factory.HostName,
                _factory.Port);

            return _connection;
        }
        finally
        {
            _connectionLock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_connection is not null)
        {
            await _connection.DisposeAsync();
            _connection = null;
        }

        _connectionLock.Dispose();
    }
}
