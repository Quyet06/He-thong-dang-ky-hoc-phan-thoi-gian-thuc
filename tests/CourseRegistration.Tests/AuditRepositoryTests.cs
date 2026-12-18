using Audit.Worker.Data;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Registration.Contracts;

namespace CourseRegistration.Tests;

public sealed class AuditRepositoryTests : IDisposable
{
    private readonly string _dbPath;
    private readonly AuditRepository _repository;

    public AuditRepositoryTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"audit_test_{Guid.NewGuid():N}.db");
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:AuditDb"] = $"Data Source={_dbPath}"
            })
            .Build();

        _repository = new AuditRepository(config, NullLogger<AuditRepository>.Instance);
    }

    [Fact]
    public async Task RecordEventAsync_PersistsAuditEntry_AndIgnoresDuplicateEventId()
    {
        var eventId = Guid.NewGuid();
        var registrationId = Guid.NewGuid();
        var message = new RegistrationEventMessage(
            eventId,
            RegistrationEventTypes.Created,
            registrationId,
            "SV001",
            1,
            "INT3306-01",
            "Phat trien ung dung phan tan",
            3,
            2,
            1,
            DateTimeOffset.UtcNow);

        var firstInsert = await _repository.RecordEventAsync(message, CancellationToken.None);
        var duplicateInsert = await _repository.RecordEventAsync(message, CancellationToken.None);

        Assert.True(firstInsert);
        Assert.False(duplicateInsert);

        var entries = await _repository.GetRecentEntriesAsync(10, CancellationToken.None);
        var entry = Assert.Single(entries);
        Assert.Equal(eventId, entry.EventId);
        Assert.Equal(RegistrationEventTypes.Created, entry.EventType);
        Assert.Equal(registrationId, entry.RegistrationId);
        Assert.Equal("SV001", entry.StudentId);
        Assert.Equal("INT3306-01", entry.CourseCode);
        Assert.Equal(1, entry.RemainingSeats);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            var path = _dbPath + suffix;
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }
}
