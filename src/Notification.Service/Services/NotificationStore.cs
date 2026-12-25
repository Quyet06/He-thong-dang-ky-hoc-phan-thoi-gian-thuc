using System.Collections.Concurrent;
using Registration.Contracts;

namespace Notification.Service.Services;

/// <summary>
/// In-memory notification cache and idempotency tracker for processed RabbitMQ events.
/// Note: in production, replace processed-ID tracking with durable DB/Redis TTL storage.
/// </summary>
public sealed class NotificationStore
{
    private readonly ConcurrentDictionary<Guid, byte> _processedEventIds = new();
    private readonly ConcurrentDictionary<int, CourseCapacityNotification> _latestByCourse = new();

    public bool TryBeginProcessing(Guid eventId) => _processedEventIds.TryAdd(eventId, 0);

    public void ReleaseProcessing(Guid eventId) => _processedEventIds.TryRemove(eventId, out _);

    public CourseCapacityNotification SaveLatest(RegistrationEventMessage evt)
    {
        var version = string.IsNullOrWhiteSpace(evt.Version)
            ? RegistrationEventVersions.V1
            : evt.Version;

        var notification = new CourseCapacityNotification(
            evt.EventId,
            evt.CourseId,
            evt.CourseCode,
            evt.CourseName,
            evt.Capacity,
            evt.EnrolledCount,
            evt.RemainingSeats,
            evt.EventType,
            version,
            evt.OccurredAt);

        return _latestByCourse.AddOrUpdate(
            evt.CourseId,
            notification,
            (_, existing) => notification.UpdatedAt >= existing.UpdatedAt ? notification : existing);
    }

    public CourseCapacityNotification? GetLatestForCourse(int courseId) =>
        _latestByCourse.GetValueOrDefault(courseId);

    public IReadOnlyList<CourseCapacityNotification> GetAllLatest() =>
        _latestByCourse.Values.OrderBy(n => n.CourseId).ToList();
}
