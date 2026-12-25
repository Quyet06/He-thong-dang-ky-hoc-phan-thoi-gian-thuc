using Microsoft.Data.Sqlite;
using Registration.Contracts;

namespace Audit.Worker.Data;

public sealed record AuditLogEntry(
    Guid EventId,
    string EventType,
    Guid RegistrationId,
    string StudentId,
    int CourseId,
    string CourseCode,
    string CourseName,
    int RemainingSeats,
    DateTimeOffset OccurredAt,
    DateTimeOffset RecordedAt,
    string Version = RegistrationEventVersions.V1);

/// <summary>
/// SQLite repository persisting registration audit logs idempotently by EventId.
/// </summary>
public sealed class AuditRepository
{
    private readonly string _connectionString;
    private readonly ILogger<AuditRepository> _logger;

    public AuditRepository(IConfiguration configuration, ILogger<AuditRepository> logger)
    {
        _connectionString = configuration.GetConnectionString("AuditDb") ?? "Data Source=audit_history.db";
        _logger = logger;
        InitializeDatabase();
    }

    public async Task<bool> RecordEventAsync(
        RegistrationEventMessage message,
        CancellationToken cancellationToken)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        var version = string.IsNullOrWhiteSpace(message.Version)
            ? RegistrationEventVersions.V1
            : message.Version;

        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT OR IGNORE INTO AuditLogs (
                EventId,
                EventType,
                RegistrationId,
                StudentId,
                CourseId,
                CourseCode,
                CourseName,
                RemainingSeats,
                OccurredAt,
                RecordedAt,
                Version
            ) VALUES (
                @EventId,
                @EventType,
                @RegistrationId,
                @StudentId,
                @CourseId,
                @CourseCode,
                @CourseName,
                @RemainingSeats,
                @OccurredAt,
                @RecordedAt,
                @Version
            );
            """;
        command.Parameters.AddWithValue("@EventId", message.EventId.ToString());
        command.Parameters.AddWithValue("@EventType", message.EventType);
        command.Parameters.AddWithValue("@RegistrationId", message.RegistrationId.ToString());
        command.Parameters.AddWithValue("@StudentId", message.StudentId);
        command.Parameters.AddWithValue("@CourseId", message.CourseId);
        command.Parameters.AddWithValue("@CourseCode", message.CourseCode);
        command.Parameters.AddWithValue("@CourseName", message.CourseName);
        command.Parameters.AddWithValue("@RemainingSeats", message.RemainingSeats);
        command.Parameters.AddWithValue("@OccurredAt", message.OccurredAt.ToString("O"));
        command.Parameters.AddWithValue("@RecordedAt", DateTimeOffset.UtcNow.ToString("O"));
        command.Parameters.AddWithValue("@Version", version);

        var affectedRows = await command.ExecuteNonQueryAsync(cancellationToken);
        return affectedRows > 0;
    }

    public async Task<IReadOnlyList<AuditLogEntry>> GetRecentEntriesAsync(
        int limit = 50,
        CancellationToken cancellationToken = default)
    {
        await using var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT EventId, EventType, RegistrationId, StudentId, CourseId,
                   CourseCode, CourseName, RemainingSeats, OccurredAt, RecordedAt, Version
            FROM AuditLogs
            ORDER BY RecordedAt DESC
            LIMIT @Limit;
            """;
        command.Parameters.AddWithValue("@Limit", limit);

        var items = new List<AuditLogEntry>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            items.Add(new AuditLogEntry(
                Guid.Parse(reader.GetString(0)),
                reader.GetString(1),
                Guid.Parse(reader.GetString(2)),
                reader.GetString(3),
                reader.GetInt32(4),
                reader.GetString(5),
                reader.GetString(6),
                reader.GetInt32(7),
                DateTimeOffset.Parse(reader.GetString(8)),
                DateTimeOffset.Parse(reader.GetString(9)),
                reader.GetString(10)));
        }

        return items;
    }

    private void InitializeDatabase()
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Open();

        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;";
        pragma.ExecuteNonQuery();

        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS AuditLogs (
                EventId TEXT PRIMARY KEY,
                EventType TEXT NOT NULL,
                RegistrationId TEXT NOT NULL,
                StudentId TEXT NOT NULL,
                CourseId INTEGER NOT NULL,
                CourseCode TEXT NOT NULL,
                CourseName TEXT NOT NULL,
                RemainingSeats INTEGER NOT NULL,
                OccurredAt TEXT NOT NULL,
                RecordedAt TEXT NOT NULL,
                Version TEXT NOT NULL DEFAULT '1.0'
            );
            """;
        command.ExecuteNonQuery();
        EnsureVersionColumnExists(connection);
        _logger.LogInformation("Audit SQLite database da san sang.");
    }

    private static void EnsureVersionColumnExists(SqliteConnection connection)
    {
        using var checkCommand = connection.CreateCommand();
        checkCommand.CommandText = "PRAGMA table_info(AuditLogs);";
        using var reader = checkCommand.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), "Version", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }
        }

        reader.Close();
        using var alterCommand = connection.CreateCommand();
        alterCommand.CommandText = "ALTER TABLE AuditLogs ADD COLUMN Version TEXT NOT NULL DEFAULT '1.0';";
        alterCommand.ExecuteNonQuery();
    }
}
