namespace Registration.Contracts;

/// <summary>
/// Shared RabbitMQ exchange, queue, and event type names across publishers and subscribers.
/// </summary>
public static class MessagingNames
{
    public const string RegistrationEventsExchange = "registration.events";
    public const string AuditQueue = "registration.audit.events";
    public const string NotificationQueue = "registration.notifications.events";
}

/// <summary>
/// Hierarchical routing keys and wildcard patterns for RabbitMQ topic exchange routing.
/// </summary>
public static class RoutingKeys
{
    public const string RegistrationCreated = "registration.created";
    public const string RegistrationCancelled = "registration.cancelled";
    public const string AllRegistrationEvents = "registration.*";
}

/// <summary>
/// Supported schema versions for registration events.
/// </summary>
public static class RegistrationEventVersions
{
    public const string V1 = "1.0";
}

/// <summary>
/// Standard registration lifecycle event types.
/// </summary>
public static class RegistrationEventTypes
{
    public const string Created = "RegistrationCreated";
    public const string Cancelled = "RegistrationCancelled";
}

/// <summary>
/// Maps domain event types to topic exchange routing keys.
/// </summary>
public static class RegistrationEventRouting
{
    public static string GetRoutingKey(string eventType) =>
        eventType switch
        {
            RegistrationEventTypes.Created => RoutingKeys.RegistrationCreated,
            RegistrationEventTypes.Cancelled => RoutingKeys.RegistrationCancelled,
            _ => throw new ArgumentOutOfRangeException(
                nameof(eventType),
                eventType,
                $"Khong ho tro loai su kien '{eventType}'.")
        };
}

/// <summary>
/// Event contract published to the RabbitMQ topic exchange when a registration changes.
/// </summary>
public sealed record RegistrationEventMessage(
    Guid EventId,
    string EventType,
    Guid RegistrationId,
    string StudentId,
    int CourseId,
    string CourseCode,
    string CourseName,
    int Capacity,
    int EnrolledCount,
    int RemainingSeats,
    DateTimeOffset OccurredAt,
    string Version = RegistrationEventVersions.V1);

/// <summary>
/// Notification payload pushed over SignalR and exposed via Notification.Service query APIs.
/// </summary>
public sealed record CourseCapacityNotification(
    Guid EventId,
    int CourseId,
    string CourseCode,
    string CourseName,
    int Capacity,
    int EnrolledCount,
    int RemainingSeats,
    string EventType,
    string Version,
    DateTimeOffset UpdatedAt);
