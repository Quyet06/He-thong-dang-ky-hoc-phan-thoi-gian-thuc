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
        Assert.Equal(RegistrationEventVersions.V1, entry.Version);
    }

    [Fact]
    public async Task InitializeDatabase_AddsVersionColumnForLegacySchema()
    {
        var legacyDbPath = Path.Combine(Path.GetTempPath(), $"audit_legacy_{Guid.NewGuid():N}.db");
        try
        {
            var legacyConnectionString = $"Data Source={legacyDbPath}";
            await using (var connection = new SqliteConnection(legacyConnectionString))
            {
                await connection.OpenAsync();
                await using var cmd = connection.CreateCommand();
                cmd.CommandText = """
                    CREATE TABLE AuditLogs (
                        EventId TEXT PRIMARY KEY,
                        EventType TEXT NOT NULL,
                        RegistrationId TEXT NOT NULL,
                        StudentId TEXT NOT NULL,
                        CourseId INTEGER NOT NULL,
                        CourseCode TEXT NOT NULL,
                        CourseName TEXT NOT NULL,
                        RemainingSeats INTEGER NOT NULL,
                        OccurredAt TEXT NOT NULL,
                        RecordedAt TEXT NOT NULL
                    );
                    INSERT INTO AuditLogs VALUES (
                        'aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa',
                        'RegistrationCreated',
                        'bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb',
                        'SV002',
                        1,
                        'INT3306-01',
                        'Phat trien ung dung phan tan',
                        2,
                        '2026-12-01T00:00:00.0000000+00:00',
                        '2026-12-01T00:00:01.0000000+00:00'
                    );
                    """;
                await cmd.ExecuteNonQueryAsync();
            }

            var config = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["ConnectionStrings:AuditDb"] = legacyConnectionString
                })
                .Build();

            var migratedRepo = new AuditRepository(config, NullLogger<AuditRepository>.Instance);
            var newMessage = new RegistrationEventMessage(
                Guid.NewGuid(),
                RegistrationEventTypes.Cancelled,
                Guid.NewGuid(),
                "SV003",
                2,
                "INT3307-01",
                "He quan tri co so du lieu",
                2,
                1,
                1,
                DateTimeOffset.UtcNow,
                "2.0");

            Assert.True(await migratedRepo.RecordEventAsync(newMessage, CancellationToken.None));

            var entries = await migratedRepo.GetRecentEntriesAsync(10, CancellationToken.None);
            Assert.Equal(2, entries.Count);
            Assert.Contains(entries, e => e.StudentId == "SV002" && e.Version == "1.0");
            Assert.Contains(entries, e => e.StudentId == "SV003" && e.Version == "2.0");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                var path = legacyDbPath + suffix;
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
        }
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
