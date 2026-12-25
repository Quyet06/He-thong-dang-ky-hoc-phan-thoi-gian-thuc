using Notification.Service.Services;
using Registration.Contracts;

namespace CourseRegistration.Tests;

public sealed class NotificationStoreTests
{
    [Fact]
    public void TryBeginProcessing_RejectsDuplicateEventId_AndAllowsRetryAfterRelease()
    {
        var store = new NotificationStore();
        var eventId = Guid.NewGuid();

        Assert.True(store.TryBeginProcessing(eventId));
        Assert.False(store.TryBeginProcessing(eventId));

        store.ReleaseProcessing(eventId);
        Assert.True(store.TryBeginProcessing(eventId));
    }

    [Fact]
    public void SaveLatest_IgnoresOlderOutOfOrderEvent_AndDefaultsMissingVersion()
    {
        var store = new NotificationStore();
        var tNew = DateTimeOffset.UtcNow;
        var tOld = tNew.AddMinutes(-5);

        var newerEvent = new RegistrationEventMessage(
            Guid.NewGuid(),
            RegistrationEventTypes.Created,
            Guid.NewGuid(),
            "SV001",
            1,
            "INT3306-01",
            "Phat trien ung dung phan tan",
            3,
            2,
            1,
            tNew,
            "");

        var olderEvent = newerEvent with
        {
            EventId = Guid.NewGuid(),
            EventType = RegistrationEventTypes.Cancelled,
            EnrolledCount = 1,
            RemainingSeats = 2,
            OccurredAt = tOld,
            Version = "1.0"
        };

        var savedNew = store.SaveLatest(newerEvent);
        var afterOld = store.SaveLatest(olderEvent);

        Assert.Equal(RegistrationEventVersions.V1, savedNew.Version);
        Assert.Equal(newerEvent.EventId, afterOld.EventId);
        Assert.Equal(1, afterOld.RemainingSeats);

        var latest = store.GetLatestForCourse(1);
        Assert.NotNull(latest);
        Assert.Equal(newerEvent.EventId, latest.EventId);
        Assert.Single(store.GetAllLatest());
    }
}
