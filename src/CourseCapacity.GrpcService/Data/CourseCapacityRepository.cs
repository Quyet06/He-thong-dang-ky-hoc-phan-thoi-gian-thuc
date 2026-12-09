using Microsoft.Data.Sqlite;

namespace CourseCapacity.GrpcService.Data;

public enum DomainErrorKind
{
    Validation,
    NotFound,
    AlreadyExists,
    FailedPrecondition
}

public sealed record DomainError(DomainErrorKind Kind, string Code, string Message);

public sealed record DomainResult<T>(T? Value, DomainError? Error)
{
    public bool IsSuccess => Error is null && Value is not null;

    public static DomainResult<T> Ok(T value) => new(value, null);

    public static DomainResult<T> Fail(DomainErrorKind kind, string code, string message) =>
        new(default, new DomainError(kind, code, message));
}

public sealed record CourseRecord(
    int Id,
    string Code,
    string Name,
    int Capacity,
    int EnrolledCount,
    int RemainingSeats,
    bool IsOpen);

public sealed record StudentRecord(string StudentId, string FullName);

public sealed record RegistrationRecord(
    Guid Id,
    string StudentId,
    int CourseId,
    string CourseCode,
    string CourseName,
    string Status,
    DateTimeOffset RegisteredAt,
    DateTimeOffset? CancelledAt,
    int RemainingSeats);

public sealed record AvailabilityRecord(
    bool CanRegister,
    string ReasonCode,
    string Message,
    int RemainingSeats);

public sealed record DashboardSummaryRecord(
    int TotalCourses,
    int OpenCourses,
    int FullCourses,
    int TotalCapacity,
    int TotalEnrolled,
    int TotalRemainingSeats,
    int ActiveRegistrations);

/// <summary>
/// SQLite-backed repository providing atomic seat reservation, release, and capacity queries.
/// </summary>
public sealed class CourseCapacityRepository
{
    private const string StatusActive = "Active";
    private const string StatusCancelled = "Cancelled";

    private readonly string _connectionString;
    private readonly ILogger<CourseCapacityRepository> _logger;

    public CourseCapacityRepository(IConfiguration configuration, ILogger<CourseCapacityRepository> logger)
    {
        _connectionString = configuration.GetConnectionString("CourseDb") ?? "Data Source=course_capacity.db";
        _logger = logger;
        InitializeDatabase();
    }

    public async Task<IReadOnlyList<CourseRecord>> GetCoursesAsync(
        bool? onlyOpen,
        bool? hasAvailableSeats,
        CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT Id, Code, Name, Capacity, EnrolledCount, IsOpen
            FROM Courses
            WHERE (@OnlyOpen IS NULL OR IsOpen = @OnlyOpen)
              AND (@HasAvailable IS NULL
                   OR (@HasAvailable = 1 AND EnrolledCount < Capacity)
                   OR (@HasAvailable = 0 AND EnrolledCount >= Capacity))
            ORDER BY Id;
            """;
        command.Parameters.AddWithValue("@OnlyOpen", onlyOpen.HasValue ? (onlyOpen.Value ? 1 : 0) : DBNull.Value);
        command.Parameters.AddWithValue("@HasAvailable", hasAvailableSeats.HasValue ? (hasAvailableSeats.Value ? 1 : 0) : DBNull.Value);

        var courses = new List<CourseRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            courses.Add(ReadCourse(reader));
        }

        return courses;
    }

    public async Task<CourseRecord?> GetCourseAsync(int courseId, CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        return await FindCourseAsync(connection, null, courseId, cancellationToken);
    }

    public async Task<DomainResult<AvailabilityRecord>> CheckAvailabilityAsync(
        string? studentId,
        int courseId,
        CancellationToken cancellationToken)
    {
        var normalizedStudentId = studentId?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(normalizedStudentId) || courseId <= 0)
        {
            return DomainResult<AvailabilityRecord>.Fail(
                DomainErrorKind.Validation,
                "INVALID_REGISTRATION",
                "Ma sinh vien va ma lop hoc phan phai hop le.");
        }

        await using var connection = await OpenConnectionAsync(cancellationToken);
        var course = await FindCourseAsync(connection, null, courseId, cancellationToken);
        if (course is null)
        {
            return DomainResult<AvailabilityRecord>.Fail(
                DomainErrorKind.NotFound,
                "COURSE_NOT_FOUND",
                $"Khong tim thay lop hoc phan co ma {courseId}.");
        }

        if (!course.IsOpen)
        {
            return DomainResult<AvailabilityRecord>.Ok(new AvailabilityRecord(
                false,
                "COURSE_CLOSED",
                $"Lop hoc phan {course.Code} da dong dang ky.",
                course.RemainingSeats));
        }

        if (await HasActiveRegistrationAsync(connection, null, normalizedStudentId, courseId, cancellationToken))
        {
            return DomainResult<AvailabilityRecord>.Ok(new AvailabilityRecord(
                false,
                "DUPLICATE_REGISTRATION",
                $"Sinh vien {normalizedStudentId} da dang ky lop {course.Code}.",
                course.RemainingSeats));
        }

        if (course.RemainingSeats <= 0)
        {
            return DomainResult<AvailabilityRecord>.Ok(new AvailabilityRecord(
                false,
                "COURSE_FULL",
                $"Lop hoc phan {course.Code} da du cho ({course.EnrolledCount}/{course.Capacity}).",
                0));
        }

        return DomainResult<AvailabilityRecord>.Ok(new AvailabilityRecord(
            true,
            "AVAILABLE",
            $"Lop hoc phan {course.Code} con {course.RemainingSeats} cho.",
            course.RemainingSeats));
    }

    public async Task<DomainResult<RegistrationRecord>> ReserveSeatAsync(
        string? studentId,
        int courseId,
        CancellationToken cancellationToken)
    {
        var normalizedStudentId = studentId?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(normalizedStudentId) || courseId <= 0)
        {
            return DomainResult<RegistrationRecord>.Fail(
                DomainErrorKind.Validation,
                "INVALID_REGISTRATION",
                "Ma sinh vien va ma lop hoc phan phai hop le.");
        }

        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var transaction = await BeginImmediateTransactionAsync(connection, cancellationToken);

        var course = await FindCourseAsync(connection, transaction, courseId, cancellationToken);
        if (course is null)
        {
            return DomainResult<RegistrationRecord>.Fail(
                DomainErrorKind.NotFound,
                "COURSE_NOT_FOUND",
                $"Khong tim thay lop hoc phan co ma {courseId}.");
        }

        if (!course.IsOpen)
        {
            return DomainResult<RegistrationRecord>.Fail(
                DomainErrorKind.FailedPrecondition,
                "COURSE_CLOSED",
                $"Lop hoc phan {course.Code} da dong dang ky.");
        }

        if (await HasActiveRegistrationAsync(connection, transaction, normalizedStudentId, courseId, cancellationToken))
        {
            return DomainResult<RegistrationRecord>.Fail(
                DomainErrorKind.AlreadyExists,
                "DUPLICATE_REGISTRATION",
                $"Sinh vien {normalizedStudentId} da dang ky lop {course.Code}.");
        }

        await EnsureStudentExistsAsync(connection, transaction, normalizedStudentId, cancellationToken);

        await using (var updateCourse = connection.CreateCommand())
        {
            updateCourse.Transaction = transaction;
            updateCourse.CommandText = """
                UPDATE Courses
                SET EnrolledCount = EnrolledCount + 1
                WHERE Id = @CourseId AND EnrolledCount < Capacity;
                """;
            updateCourse.Parameters.AddWithValue("@CourseId", courseId);

            var updatedRows = await updateCourse.ExecuteNonQueryAsync(cancellationToken);
            if (updatedRows == 0)
            {
                return DomainResult<RegistrationRecord>.Fail(
                    DomainErrorKind.FailedPrecondition,
                    "COURSE_FULL",
                    $"Lop hoc phan {course.Code} da du cho ({course.EnrolledCount}/{course.Capacity}).");
            }
        }

        var registrationId = Guid.NewGuid();
        var registeredAt = DateTimeOffset.UtcNow;
        var canonicalStudentId = await GetCanonicalStudentIdAsync(connection, transaction, normalizedStudentId, cancellationToken);

        await using (var insertReg = connection.CreateCommand())
        {
            insertReg.Transaction = transaction;
            insertReg.CommandText = """
                INSERT INTO Registrations (Id, StudentId, CourseId, Status, RegisteredAt, CancelledAt)
                VALUES (@Id, @StudentId, @CourseId, @Status, @RegisteredAt, NULL);
                """;
            insertReg.Parameters.AddWithValue("@Id", registrationId.ToString());
            insertReg.Parameters.AddWithValue("@StudentId", canonicalStudentId);
            insertReg.Parameters.AddWithValue("@CourseId", course.Id);
            insertReg.Parameters.AddWithValue("@Status", StatusActive);
            insertReg.Parameters.AddWithValue("@RegisteredAt", registeredAt.ToString("O"));
            await insertReg.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);

        var remainingSeats = Math.Max(0, course.Capacity - (course.EnrolledCount + 1));
        return DomainResult<RegistrationRecord>.Ok(new RegistrationRecord(
            registrationId,
            canonicalStudentId,
            course.Id,
            course.Code,
            course.Name,
            StatusActive,
            registeredAt,
            null,
            remainingSeats));
    }

    public async Task<DomainResult<RegistrationRecord>> ReleaseSeatAsync(
        string? registrationIdText,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(registrationIdText, out var registrationId))
        {
            return DomainResult<RegistrationRecord>.Fail(
                DomainErrorKind.Validation,
                "INVALID_REGISTRATION_ID",
                "Ma dang ky phai la dinh danh Guid hop le.");
        }

        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var transaction = await BeginImmediateTransactionAsync(connection, cancellationToken);

        var existing = await FindRegistrationAsync(connection, transaction, registrationId, cancellationToken);
        if (existing is null)
        {
            return DomainResult<RegistrationRecord>.Fail(
                DomainErrorKind.NotFound,
                "REGISTRATION_NOT_FOUND",
                $"Khong tim thay dang ky co ma {registrationId}.");
        }

        if (existing.Status == StatusCancelled)
        {
            return DomainResult<RegistrationRecord>.Fail(
                DomainErrorKind.FailedPrecondition,
                "REGISTRATION_ALREADY_CANCELLED",
                $"Dang ky {registrationId} da duoc huy truoc do.");
        }

        var cancelledAt = DateTimeOffset.UtcNow;

        await using (var updateReg = connection.CreateCommand())
        {
            updateReg.Transaction = transaction;
            updateReg.CommandText = """
                UPDATE Registrations
                SET Status = @Status, CancelledAt = @CancelledAt
                WHERE Id = @Id;
                """;
            updateReg.Parameters.AddWithValue("@Status", StatusCancelled);
            updateReg.Parameters.AddWithValue("@CancelledAt", cancelledAt.ToString("O"));
            updateReg.Parameters.AddWithValue("@Id", registrationId.ToString());
            await updateReg.ExecuteNonQueryAsync(cancellationToken);
        }

        await using (var updateCourse = connection.CreateCommand())
        {
            updateCourse.Transaction = transaction;
            updateCourse.CommandText = """
                UPDATE Courses
                SET EnrolledCount = MAX(0, EnrolledCount - 1)
                WHERE Id = @CourseId;
                """;
            updateCourse.Parameters.AddWithValue("@CourseId", existing.CourseId);
            await updateCourse.ExecuteNonQueryAsync(cancellationToken);
        }

        var updatedCourse = await FindCourseAsync(connection, transaction, existing.CourseId, cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return DomainResult<RegistrationRecord>.Ok(existing with
        {
            Status = StatusCancelled,
            CancelledAt = cancelledAt,
            RemainingSeats = updatedCourse?.RemainingSeats ?? existing.RemainingSeats + 1
        });
    }

    public async Task<DomainResult<IReadOnlyList<RegistrationRecord>>> GetStudentRegistrationsAsync(
        string? studentId,
        bool? activeOnly,
        CancellationToken cancellationToken)
    {
        var normalizedStudentId = studentId?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(normalizedStudentId))
        {
            return DomainResult<IReadOnlyList<RegistrationRecord>>.Fail(
                DomainErrorKind.Validation,
                "INVALID_STUDENT_ID",
                "Ma sinh vien khong duoc de trong.");
        }

        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT r.Id, r.StudentId, r.CourseId, c.Code, c.Name, r.Status,
                   r.RegisteredAt, r.CancelledAt, c.Capacity, c.EnrolledCount
            FROM Registrations r
            INNER JOIN Courses c ON c.Id = r.CourseId
            WHERE r.StudentId = @StudentId COLLATE NOCASE
              AND (@ActiveOnly IS NULL
                   OR (@ActiveOnly = 1 AND r.Status = 'Active')
                   OR (@ActiveOnly = 0 AND r.Status <> 'Active'))
            ORDER BY r.RegisteredAt DESC;
            """;
        command.Parameters.AddWithValue("@StudentId", normalizedStudentId);
        command.Parameters.AddWithValue("@ActiveOnly", activeOnly.HasValue ? (activeOnly.Value ? 1 : 0) : DBNull.Value);

        var items = new List<RegistrationRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            items.Add(ReadRegistration(reader));
        }

        return DomainResult<IReadOnlyList<RegistrationRecord>>.Ok(items);
    }

    public async Task<IReadOnlyList<RegistrationRecord>> GetRegistrationsByCourseIdsAsync(
        IReadOnlyList<int> courseIds,
        CancellationToken cancellationToken)
    {
        if (courseIds.Count == 0)
        {
            return [];
        }

        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        var paramNames = courseIds.Select((_, idx) => $"@c{idx}").ToArray();
        command.CommandText = $"""
            SELECT r.Id, r.StudentId, r.CourseId, c.Code, c.Name, r.Status,
                   r.RegisteredAt, r.CancelledAt, c.Capacity, c.EnrolledCount
            FROM Registrations r
            INNER JOIN Courses c ON c.Id = r.CourseId
            WHERE r.CourseId IN ({string.Join(", ", paramNames)})
            ORDER BY r.RegisteredAt DESC;
            """;

        for (var i = 0; i < courseIds.Count; i++)
        {
            command.Parameters.AddWithValue(paramNames[i], courseIds[i]);
        }

        var items = new List<RegistrationRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            items.Add(ReadRegistration(reader));
        }

        return items;
    }

    public async Task<IReadOnlyList<StudentRecord>> GetStudentsByIdsAsync(
        IReadOnlyList<string> studentIds,
        CancellationToken cancellationToken)
    {
        if (studentIds.Count == 0)
        {
            return [];
        }

        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        var paramNames = studentIds.Select((_, idx) => $"@s{idx}").ToArray();
        command.CommandText = $"""
            SELECT StudentId, FullName
            FROM Students
            WHERE StudentId COLLATE NOCASE IN ({string.Join(", ", paramNames)});
            """;

        for (var i = 0; i < studentIds.Count; i++)
        {
            command.Parameters.AddWithValue(paramNames[i], studentIds[i]);
        }

        var items = new List<StudentRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            items.Add(new StudentRecord(reader.GetString(0), reader.GetString(1)));
        }

        return items;
    }

    public async Task<DashboardSummaryRecord> GetDashboardSummaryAsync(CancellationToken cancellationToken)
    {
        await using var connection = await OpenConnectionAsync(cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT
                COUNT(*),
                COALESCE(SUM(CASE WHEN IsOpen = 1 THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN EnrolledCount >= Capacity THEN 1 ELSE 0 END), 0),
                COALESCE(SUM(Capacity), 0),
                COALESCE(SUM(EnrolledCount), 0),
                COALESCE(SUM(MAX(0, Capacity - EnrolledCount)), 0),
                (SELECT COUNT(*) FROM Registrations WHERE Status = 'Active')
            FROM Courses;
            """;

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);

        return new DashboardSummaryRecord(
            reader.GetInt32(0),
            reader.GetInt32(1),
            reader.GetInt32(2),
            reader.GetInt32(3),
            reader.GetInt32(4),
            reader.GetInt32(5),
            reader.GetInt32(6));
    }

    private void InitializeDatabase()
    {
        using var connection = new SqliteConnection(_connectionString);
        connection.Open();

        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON;";
        pragma.ExecuteNonQuery();

        using var schemaCommand = connection.CreateCommand();
        schemaCommand.CommandText = """
            CREATE TABLE IF NOT EXISTS Students (
                StudentId TEXT PRIMARY KEY COLLATE NOCASE,
                FullName TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS Courses (
                Id INTEGER PRIMARY KEY,
                Code TEXT NOT NULL UNIQUE,
                Name TEXT NOT NULL,
                Capacity INTEGER NOT NULL,
                EnrolledCount INTEGER NOT NULL,
                IsOpen INTEGER NOT NULL
            );

            CREATE TABLE IF NOT EXISTS Registrations (
                Id TEXT PRIMARY KEY,
                StudentId TEXT NOT NULL,
                CourseId INTEGER NOT NULL,
                Status TEXT NOT NULL,
                RegisteredAt TEXT NOT NULL,
                CancelledAt TEXT NULL,
                FOREIGN KEY (StudentId) REFERENCES Students(StudentId),
                FOREIGN KEY (CourseId) REFERENCES Courses(Id)
            );

            CREATE UNIQUE INDEX IF NOT EXISTS UX_Registrations_Active_Student_Course
            ON Registrations (StudentId, CourseId)
            WHERE Status = 'Active';
            """;
        schemaCommand.ExecuteNonQuery();

        using var countCommand = connection.CreateCommand();
        countCommand.CommandText = "SELECT COUNT(*) FROM Courses;";
        var existingCourses = Convert.ToInt32(countCommand.ExecuteScalar());
        if (existingCourses > 0)
        {
            _logger.LogInformation("SQLite database da san sang ({CourseCount} lop hoc phan).", existingCourses);
            return;
        }

        using var seedTransaction = connection.BeginTransaction();
        using var seedCommand = connection.CreateCommand();
        seedCommand.Transaction = seedTransaction;
        seedCommand.CommandText = """
            INSERT INTO Students (StudentId, FullName) VALUES
                ('SV001', 'Nguyen Van An'),
                ('SV002', 'Tran Thi Binh'),
                ('SV003', 'Le Hoang Cuong');

            INSERT INTO Courses (Id, Code, Name, Capacity, EnrolledCount, IsOpen) VALUES
                (1, 'INT3306-01', 'Phat trien ung dung phan tan', 3, 1, 1),
                (2, 'INT3307-01', 'He quan tri co so du lieu', 2, 1, 1),
                (3, 'INT3308-01', 'Mang may tinh nang cao', 1, 1, 1);

            INSERT INTO Registrations (Id, StudentId, CourseId, Status, RegisteredAt, CancelledAt) VALUES
                ('11111111-1111-1111-1111-111111111111', 'SV002', 1, 'Active', @t1, NULL),
                ('22222222-2222-2222-2222-222222222222', 'SV003', 2, 'Active', @t2, NULL),
                ('33333333-3333-3333-3333-333333333333', 'SV003', 3, 'Active', @t3, NULL);
            """;
        var now = DateTimeOffset.UtcNow;
        seedCommand.Parameters.AddWithValue("@t1", now.AddMinutes(-30).ToString("O"));
        seedCommand.Parameters.AddWithValue("@t2", now.AddMinutes(-20).ToString("O"));
        seedCommand.Parameters.AddWithValue("@t3", now.AddMinutes(-10).ToString("O"));
        seedCommand.ExecuteNonQuery();
        seedTransaction.Commit();

        _logger.LogInformation("Da khoi tao va seed du lieu mau vao SQLite database.");
    }

    private async Task<SqliteConnection> OpenConnectionAsync(CancellationToken cancellationToken)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken);

        await using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000;";
        await pragma.ExecuteNonQueryAsync(cancellationToken);

        return connection;
    }

    private static Task<SqliteTransaction> BeginImmediateTransactionAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // deferred: false issues BEGIN IMMEDIATE so capacity check + update cannot race with other writers.
        var transaction = connection.BeginTransaction(deferred: false);
        return Task.FromResult(transaction);
    }

    private static async Task<CourseRecord?> FindCourseAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        int courseId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT Id, Code, Name, Capacity, EnrolledCount, IsOpen
            FROM Courses
            WHERE Id = @CourseId;
            """;
        command.Parameters.AddWithValue("@CourseId", courseId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadCourse(reader) : null;
    }

    private static async Task<RegistrationRecord?> FindRegistrationAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        Guid registrationId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT r.Id, r.StudentId, r.CourseId, c.Code, c.Name, r.Status,
                   r.RegisteredAt, r.CancelledAt, c.Capacity, c.EnrolledCount
            FROM Registrations r
            INNER JOIN Courses c ON c.Id = r.CourseId
            WHERE r.Id = @Id;
            """;
        command.Parameters.AddWithValue("@Id", registrationId.ToString());

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadRegistration(reader) : null;
    }

    private static async Task<bool> HasActiveRegistrationAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string studentId,
        int courseId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT COUNT(*)
            FROM Registrations
            WHERE StudentId = @StudentId COLLATE NOCASE
              AND CourseId = @CourseId
              AND Status = 'Active';
            """;
        command.Parameters.AddWithValue("@StudentId", studentId);
        command.Parameters.AddWithValue("@CourseId", courseId);

        var count = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken));
        return count > 0;
    }

    private static async Task EnsureStudentExistsAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string studentId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT OR IGNORE INTO Students (StudentId, FullName)
            VALUES (@StudentId, @FullName);
            """;
        command.Parameters.AddWithValue("@StudentId", studentId);
        command.Parameters.AddWithValue("@FullName", $"Sinh vien {studentId}");
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<string> GetCanonicalStudentIdAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string studentId,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT StudentId FROM Students WHERE StudentId = @StudentId COLLATE NOCASE;";
        command.Parameters.AddWithValue("@StudentId", studentId);
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result?.ToString() ?? studentId;
    }

    private static CourseRecord ReadCourse(SqliteDataReader reader)
    {
        var capacity = reader.GetInt32(3);
        var enrolled = reader.GetInt32(4);
        return new CourseRecord(
            reader.GetInt32(0),
            reader.GetString(1),
            reader.GetString(2),
            capacity,
            enrolled,
            Math.Max(0, capacity - enrolled),
            reader.GetInt32(5) == 1);
    }

    private static RegistrationRecord ReadRegistration(SqliteDataReader reader)
    {
        var capacity = reader.GetInt32(8);
        var enrolled = reader.GetInt32(9);
        DateTimeOffset? cancelledAt = reader.IsDBNull(7)
            ? null
            : DateTimeOffset.Parse(reader.GetString(7));

        return new RegistrationRecord(
            Guid.Parse(reader.GetString(0)),
            reader.GetString(1),
            reader.GetInt32(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            DateTimeOffset.Parse(reader.GetString(6)),
            cancelledAt,
            Math.Max(0, capacity - enrolled));
    }
}
