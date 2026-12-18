using CourseCapacity.GrpcService.Data;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace CourseRegistration.Tests;

public sealed class CourseCapacityRepositoryTests : IDisposable
{
    private readonly string _dbPath;
    private readonly CourseCapacityRepository _repository;

    public CourseCapacityRepositoryTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"course_capacity_test_{Guid.NewGuid():N}.db");
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:CourseDb"] = $"Data Source={_dbPath}"
            })
            .Build();

        _repository = new CourseCapacityRepository(config, NullLogger<CourseCapacityRepository>.Instance);
    }

    [Fact]
    public async Task ReserveSeat_ValidStudentAndOpenCourse_DecrementsRemainingSeats()
    {
        var result = await _repository.ReserveSeatAsync("SV001", 1, CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal("Active", result.Value!.Status);
        Assert.Equal(1, result.Value.RemainingSeats);

        var course = await _repository.GetCourseAsync(1, CancellationToken.None);
        Assert.NotNull(course);
        Assert.Equal(2, course.EnrolledCount);
        Assert.Equal(1, course.RemainingSeats);
    }

    [Fact]
    public async Task ReserveSeat_DuplicateActiveRegistration_ReturnsAlreadyExists()
    {
        var first = await _repository.ReserveSeatAsync("SV001", 1, CancellationToken.None);
        Assert.True(first.IsSuccess);

        var duplicate = await _repository.ReserveSeatAsync("sv001", 1, CancellationToken.None);

        Assert.False(duplicate.IsSuccess);
        Assert.Equal(DomainErrorKind.AlreadyExists, duplicate.Error!.Kind);
        Assert.Equal("DUPLICATE_REGISTRATION", duplicate.Error.Code);
    }

    [Fact]
    public async Task ReserveSeat_FullCourse_ReturnsCourseFull()
    {
        var result = await _repository.ReserveSeatAsync("SV001", 3, CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal(DomainErrorKind.FailedPrecondition, result.Error!.Kind);
        Assert.Equal("COURSE_FULL", result.Error.Code);
    }

    [Fact]
    public async Task ReleaseSeat_ActiveRegistration_RestoresSeatAndAllowsReRegistration()
    {
        var reserved = await _repository.ReserveSeatAsync("SV001", 2, CancellationToken.None);
        Assert.True(reserved.IsSuccess);
        Assert.Equal(0, reserved.Value!.RemainingSeats);

        var released = await _repository.ReleaseSeatAsync(reserved.Value.Id.ToString(), CancellationToken.None);
        Assert.True(released.IsSuccess);
        Assert.Equal("Cancelled", released.Value!.Status);
        Assert.Equal(1, released.Value.RemainingSeats);

        var secondRelease = await _repository.ReleaseSeatAsync(reserved.Value.Id.ToString(), CancellationToken.None);
        Assert.False(secondRelease.IsSuccess);
        Assert.Equal("REGISTRATION_ALREADY_CANCELLED", secondRelease.Error!.Code);

        var reReserved = await _repository.ReserveSeatAsync("SV001", 2, CancellationToken.None);
        Assert.True(reReserved.IsSuccess);
    }

    [Fact]
    public async Task ReserveSeat_ConcurrentRequestsForLastSeat_AllowsOnlyOneWinner()
    {
        // Course 2 starts with Capacity = 2, EnrolledCount = 1 (strictly 1 seat left).
        var tasks = Enumerable.Range(10, 10)
            .Select(i => _repository.ReserveSeatAsync($"SV_RACE_{i}", 2, CancellationToken.None))
            .ToArray();

        var results = await Task.WhenAll(tasks);

        Assert.Equal(1, results.Count(r => r.IsSuccess));
        Assert.Equal(9, results.Count(r => !r.IsSuccess && r.Error?.Code == "COURSE_FULL"));

        var course = await _repository.GetCourseAsync(2, CancellationToken.None);
        Assert.NotNull(course);
        Assert.Equal(2, course.EnrolledCount);
        Assert.Equal(0, course.RemainingSeats);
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
