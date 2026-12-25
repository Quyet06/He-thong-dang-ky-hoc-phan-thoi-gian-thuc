using System.Text.Json;
using Registration.Contracts;

namespace CourseRegistration.Tests;

public sealed class RegistrationContractsTests
{
    [Theory]
    [InlineData(RegistrationEventTypes.Created, RoutingKeys.RegistrationCreated)]
    [InlineData(RegistrationEventTypes.Cancelled, RoutingKeys.RegistrationCancelled)]
    public void GetRoutingKey_MapsKnownEventTypes(string eventType, string expectedRoutingKey)
    {
        var routingKey = RegistrationEventRouting.GetRoutingKey(eventType);

        Assert.Equal(expectedRoutingKey, routingKey);
    }

    [Fact]
    public void GetRoutingKey_UnknownEventType_ThrowsArgumentOutOfRangeException()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            RegistrationEventRouting.GetRoutingKey("RegistrationUnknown"));
    }

    [Fact]
    public void RegistrationEventMessage_SupportsForwardCompatibleDeserialization()
    {
        var eventId = Guid.NewGuid();
        var registrationId = Guid.NewGuid();
        var occurredAt = DateTimeOffset.UtcNow;

        // Payload has extra future field ("Priority") and omits Version to simulate schema evolution.
        var json = $$"""
            {
              "EventId": "{{eventId}}",
              "EventType": "RegistrationCreated",
              "RegistrationId": "{{registrationId}}",
              "StudentId": "SV001",
              "CourseId": 1,
              "CourseCode": "INT3306-01",
              "CourseName": "Phat trien ung dung phan tan",
              "Capacity": 3,
              "EnrolledCount": 2,
              "RemainingSeats": 1,
              "OccurredAt": "{{occurredAt:O}}",
              "Priority": "High"
            }
            """;

        var deserialized = JsonSerializer.Deserialize<RegistrationEventMessage>(json);

        Assert.NotNull(deserialized);
        Assert.Equal(eventId, deserialized.EventId);
        Assert.Equal(RegistrationEventTypes.Created, deserialized.EventType);
        Assert.Equal(1, deserialized.RemainingSeats);
        Assert.Equal(RegistrationEventVersions.V1, deserialized.Version);
    }
}
