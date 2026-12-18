using System.Text;
using System.Text.Json;
using RabbitMQ.Client;
using Registration.Contracts;

namespace Registration.Api.Services;

/// <summary>
/// Publishes registration lifecycle messages to a durable RabbitMQ queue using a shared long-lived connection.
/// </summary>
public sealed class RabbitMqQueuePublisher(
    IConfiguration configuration,
    ILogger<RabbitMqQueuePublisher> logger) : IAsyncDisposable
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

    public async Task<bool> PublishAuditEventAsync(
        RegistrationEventMessage message,
        CancellationToken cancellationToken)
    {
        try
        {
            var connection = await GetOrCreateConnectionAsync(cancellationToken);
            await using var channel = await connection.CreateChannelAsync(cancellationToken: cancellationToken);

            await channel.QueueDeclareAsync(
                queue: MessagingNames.AuditQueue,
                durable: true,
                exclusive: false,
                autoDelete: false,
                arguments: null,
                cancellationToken: cancellationToken);

            var body = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(message));
            var properties = new BasicProperties
            {
                ContentType = "application/json",
                MessageId = message.EventId.ToString(),
                Persistent = true
            };

            await channel.BasicPublishAsync(
                exchange: string.Empty,
                routingKey: MessagingNames.AuditQueue,
                mandatory: false,
                basicProperties: properties,
                body: body,
                cancellationToken: cancellationToken);

            logger.LogInformation(
                "RabbitMQ da gui su kien {EventType} ({EventId}) vao hang doi {Queue} cho dang ky {RegistrationId}",
                message.EventType,
                message.EventId,
                MessagingNames.AuditQueue,
                message.RegistrationId);

            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(
                ex,
                "Khong the gui su kien {EventType} cho dang ky {RegistrationId} toi RabbitMQ ({Host}:{Port}).",
                message.EventType,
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
