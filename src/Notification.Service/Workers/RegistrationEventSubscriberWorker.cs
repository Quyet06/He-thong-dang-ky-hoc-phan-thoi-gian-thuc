using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Notification.Service.Hubs;
using Notification.Service.Services;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using Registration.Contracts;

namespace Notification.Service.Workers;

/// <summary>
/// Subscribes to registration events on the RabbitMQ topic exchange and bridges updates to SignalR clients.
/// </summary>
public sealed class RegistrationEventSubscriberWorker(
    IConfiguration configuration,
    NotificationStore notificationStore,
    IHubContext<CourseCapacityHub> hubContext,
    CourseWatcherRegistry watcherRegistry,
    ILogger<RegistrationEventSubscriberWorker> logger) : BackgroundService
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
                    queue: MessagingNames.NotificationQueue,
                    durable: true,
                    exclusive: false,
                    autoDelete: false,
                    arguments: null,
                    cancellationToken: stoppingToken);

                await _channel.QueueBindAsync(
                    queue: MessagingNames.NotificationQueue,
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
                    queue: MessagingNames.NotificationQueue,
                    autoAck: false,
                    consumer: consumer,
                    cancellationToken: stoppingToken);

                logger.LogInformation(
                    "Notification.Service dang lang nghe exchange={Exchange}, pattern={Pattern}, queue={Queue} tai {Host}:{Port}",
                    MessagingNames.RegistrationEventsExchange,
                    _bindingPattern,
                    MessagingNames.NotificationQueue,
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
        logger.LogInformation("Notification.Service dang dung va dong ket noi RabbitMQ...");
        await base.StopAsync(cancellationToken);
        await CloseRabbitMqAsync();
    }

    private async Task HandleMessageAsync(
        IChannel channel,
        BasicDeliverEventArgs eventArgs,
        CancellationToken cancellationToken)
    {
        RegistrationEventMessage? evt;
        try
        {
            var json = Encoding.UTF8.GetString(eventArgs.Body.Span);
            evt = JsonSerializer.Deserialize<RegistrationEventMessage>(json);
        }
        catch (JsonException ex)
        {
            logger.LogError(
                ex,
                "Su kien JSON khong hop le (DeliveryTag={DeliveryTag}), loai bo khoi hang doi.",
                eventArgs.DeliveryTag);
            await channel.BasicNackAsync(eventArgs.DeliveryTag, multiple: false, requeue: false, cancellationToken);
            return;
        }

        if (evt is null)
        {
            logger.LogWarning("Su kien rong (DeliveryTag={DeliveryTag}), loai bo khoi hang doi.", eventArgs.DeliveryTag);
            await channel.BasicNackAsync(eventArgs.DeliveryTag, multiple: false, requeue: false, cancellationToken);
            return;
        }

        if (!notificationStore.TryBeginProcessing(evt.EventId))
        {
            logger.LogInformation("Bo qua su kien trung lap (idempotent): EventId={EventId}", evt.EventId);
            await channel.BasicAckAsync(eventArgs.DeliveryTag, multiple: false, cancellationToken);
            return;
        }

        try
        {
            var notification = notificationStore.SaveLatest(evt);

            await hubContext.Clients
                .Group(CourseGroups.AllCourses)
                .SendAsync("CourseCapacityUpdated", notification, cancellationToken);

            var excluded = watcherRegistry.GetAllCourseConnectionIds();
            await hubContext.Clients
                .GroupExcept(CourseGroups.ForCourse(notification.CourseId), excluded)
                .SendAsync("CourseCapacityUpdated", notification, cancellationToken);

            await channel.BasicAckAsync(eventArgs.DeliveryTag, multiple: false, cancellationToken);

            logger.LogInformation(
                "SignalR da day [{EventType}] v{Version} (key={RoutingKey}) cho lop {CourseCode}: con lai {RemainingSeats}/{Capacity} cho",
                notification.EventType,
                notification.Version,
                eventArgs.RoutingKey,
                notification.CourseCode,
                notification.RemainingSeats,
                notification.Capacity);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            notificationStore.ReleaseProcessing(evt.EventId);
            logger.LogError(
                ex,
                "Loi khi day thong bao SignalR cho EventId={EventId}, dua lai vao hang doi.",
                evt.EventId);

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
