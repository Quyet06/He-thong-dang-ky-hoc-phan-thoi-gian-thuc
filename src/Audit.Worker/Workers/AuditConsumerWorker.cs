using System.Text;
using System.Text.Json;
using Audit.Worker.Data;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using Registration.Contracts;

namespace Audit.Worker.Workers;

/// <summary>
/// Background consumer listening to the durable audit queue and persisting registration history.
/// </summary>
public sealed class AuditConsumerWorker(
    IConfiguration configuration,
    AuditRepository repository,
    ILogger<AuditConsumerWorker> logger) : BackgroundService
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

    private readonly string _bindingPattern =
        configuration["RabbitMq:BindingPattern"] ?? RoutingKeys.AllRegistrationEvents;

    private IConnection? _connection;
    private IChannel? _channel;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                _connection = await _factory.CreateConnectionAsync(stoppingToken);
                _channel = await _connection.CreateChannelAsync(cancellationToken: stoppingToken);

                await _channel.ExchangeDeclareAsync(
                    exchange: MessagingNames.RegistrationEventsExchange,
                    type: ExchangeType.Topic,
                    durable: true,
                    autoDelete: false,
                    arguments: null,
                    cancellationToken: stoppingToken);

                await _channel.QueueDeclareAsync(
                    queue: MessagingNames.AuditQueue,
                    durable: true,
                    exclusive: false,
                    autoDelete: false,
                    arguments: null,
                    cancellationToken: stoppingToken);

                await _channel.QueueBindAsync(
                    queue: MessagingNames.AuditQueue,
                    exchange: MessagingNames.RegistrationEventsExchange,
                    routingKey: _bindingPattern,
                    arguments: null,
                    cancellationToken: stoppingToken);

                await _channel.BasicQosAsync(
                    prefetchSize: 0,
                    prefetchCount: 10,
                    global: false,
                    cancellationToken: stoppingToken);

                var consumer = new AsyncEventingBasicConsumer(_channel);
                consumer.ReceivedAsync += async (_, eventArgs) =>
                    await HandleMessageAsync(_channel, eventArgs, stoppingToken);

                await _channel.BasicConsumeAsync(
                    queue: MessagingNames.AuditQueue,
                    autoAck: false,
                    consumer: consumer,
                    cancellationToken: stoppingToken);

                logger.LogInformation(
                    "Audit.Worker dang lang nghe exchange={Exchange}, pattern={Pattern}, queue={Queue} tai {Host}:{Port}",
                    MessagingNames.RegistrationEventsExchange,
                    _bindingPattern,
                    MessagingNames.AuditQueue,
                    _factory.HostName,
                    _factory.Port);

                await Task.Delay(Timeout.InfiniteTimeSpan, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(
                    ex,
                    "Khong the ket noi RabbitMQ ({Host}:{Port}), thu lai sau 5 giay...",
                    _factory.HostName,
                    _factory.Port);

                await CloseRabbitMqAsync();
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        logger.LogInformation("Audit.Worker dang dung va dong ket noi RabbitMQ...");
        await base.StopAsync(cancellationToken);
        await CloseRabbitMqAsync();
    }

    private async Task HandleMessageAsync(
        IChannel channel,
        BasicDeliverEventArgs eventArgs,
        CancellationToken cancellationToken)
    {
        RegistrationEventMessage? message;
        try
        {
            var json = Encoding.UTF8.GetString(eventArgs.Body.Span);
            message = JsonSerializer.Deserialize<RegistrationEventMessage>(json);
        }
        catch (JsonException ex)
        {
            logger.LogError(ex, "Thong diep JSON khong hop le (DeliveryTag={DeliveryTag}), loai bo khoi hang doi.", eventArgs.DeliveryTag);
            await channel.BasicNackAsync(eventArgs.DeliveryTag, multiple: false, requeue: false, cancellationToken);
            return;
        }

        if (message is null)
        {
            logger.LogWarning("Thong diep rong (DeliveryTag={DeliveryTag}), loai bo khoi hang doi.", eventArgs.DeliveryTag);
            await channel.BasicNackAsync(eventArgs.DeliveryTag, multiple: false, requeue: false, cancellationToken);
            return;
        }

        try
        {
            var inserted = await repository.RecordEventAsync(message, cancellationToken);
            await channel.BasicAckAsync(eventArgs.DeliveryTag, multiple: false, cancellationToken);

            if (inserted)
            {
                var version = string.IsNullOrWhiteSpace(message.Version)
                    ? RegistrationEventVersions.V1
                    : message.Version;

                logger.LogInformation(
                    "Da luu lich su audit: [{EventType}] v{Version} (key={RoutingKey}) EventId={EventId} | SinhVien={StudentId} | Lop={CourseCode} | ConLai={RemainingSeats}",
                    message.EventType,
                    version,
                    eventArgs.RoutingKey,
                    message.EventId,
                    message.StudentId,
                    message.CourseCode,
                    message.RemainingSeats);
            }
            else
            {
                logger.LogInformation(
                    "Bo qua su kien trung lap (idempotent): EventId={EventId}",
                    message.EventId);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(
                ex,
                "Loi tam thoi khi luu audit cho EventId={EventId}, dua lai vao hang doi.",
                message.EventId);

            await channel.BasicNackAsync(eventArgs.DeliveryTag, multiple: false, requeue: true, cancellationToken);
        }
    }

    private async Task CloseRabbitMqAsync()
    {
        if (_channel is not null)
        {
            await _channel.DisposeAsync();
            _channel = null;
        }

        if (_connection is not null)
        {
            await _connection.DisposeAsync();
            _connection = null;
        }
    }
}
