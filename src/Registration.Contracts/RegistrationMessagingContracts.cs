namespace Registration.Contracts;

/// <summary>
/// Shared RabbitMQ queue and event type names across producer and workers.
/// </summary>
public static class MessagingNames
{
    public const string AuditQueue = "registration.audit.events";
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
/// Asynchronous message contract published when a course registration is created or cancelled.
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
    DateTimeOffset OccurredAt);
