using CourseCapacity.Grpc;
using Grpc.Core;
using Registration.Api.Models;

namespace Registration.Api.Services;

/// <summary>
/// Client-side gateway calling CourseCapacity.GrpcService over HTTP/2 with deadlines and error translation.
/// </summary>
public sealed class CourseCapacityGateway(
    CourseCapacityService.CourseCapacityServiceClient client,
    IConfiguration configuration)
{
    private readonly double _deadlineSeconds =
        configuration.GetValue<double?>("Services:GrpcDeadlineSeconds") is > 0 and var seconds
            ? seconds
            : 5;

    private DateTime GetDeadline() => DateTime.UtcNow.AddSeconds(_deadlineSeconds);

    public async Task<IReadOnlyList<CourseDto>> GetCoursesAsync(
        bool? onlyOpen = null,
        bool? hasAvailableSeats = null,
        CancellationToken cancellationToken = default)
    {
        var request = new GetCoursesRequest();
        if (onlyOpen.HasValue)
        {
            request.OnlyOpen = onlyOpen.Value;
        }

        if (hasAvailableSeats.HasValue)
        {
            request.HasAvailableSeats = hasAvailableSeats.Value;
        }

        var reply = await client.GetCoursesAsync(
            request,
            deadline: GetDeadline(),
            cancellationToken: cancellationToken);

        return reply.Courses.Select(MapCourse).ToList();
    }

    public async Task<CourseDto?> GetCourseByIdAsync(
        int courseId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var reply = await client.GetCourseAsync(
                new GetCourseRequest { CourseId = courseId },
                deadline: GetDeadline(),
                cancellationToken: cancellationToken);

            return MapCourse(reply);
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task<CourseAvailabilityDto> CheckAvailabilityAsync(
        string studentId,
        int courseId,
        CancellationToken cancellationToken = default)
    {
        var reply = await client.CheckAvailabilityAsync(
            new CheckAvailabilityRequest
            {
                StudentId = studentId,
                CourseId = courseId
            },
            deadline: GetDeadline(),
            cancellationToken: cancellationToken);

        return new CourseAvailabilityDto(
            reply.CanRegister,
            reply.ReasonCode,
            reply.Message,
            reply.RemainingSeats);
    }

    public async Task<RegistrationDto> ReserveSeatAsync(
        string studentId,
        int courseId,
        CancellationToken cancellationToken = default)
    {
        var reply = await client.ReserveSeatAsync(
            new ReserveSeatRequest
            {
                StudentId = studentId,
                CourseId = courseId
            },
            deadline: GetDeadline(),
            cancellationToken: cancellationToken);

        return MapRegistration(reply);
    }

    public async Task<RegistrationDto> ReleaseSeatAsync(
        Guid registrationId,
        CancellationToken cancellationToken = default)
    {
        var reply = await client.ReleaseSeatAsync(
            new ReleaseSeatRequest
            {
                RegistrationId = registrationId.ToString()
            },
            deadline: GetDeadline(),
            cancellationToken: cancellationToken);

        return MapRegistration(reply);
    }

    public async Task<IReadOnlyList<RegistrationDto>> GetStudentRegistrationsAsync(
        string studentId,
        bool? activeOnly = null,
        CancellationToken cancellationToken = default)
    {
        var request = new GetStudentRegistrationsRequest
        {
            StudentId = studentId
        };
        if (activeOnly.HasValue)
        {
            request.ActiveOnly = activeOnly.Value;
        }

        var reply = await client.GetStudentRegistrationsAsync(
            request,
            deadline: GetDeadline(),
            cancellationToken: cancellationToken);

        return reply.Registrations.Select(MapRegistration).ToList();
    }

    public async Task<IReadOnlyDictionary<int, IReadOnlyList<RegistrationDto>>> GetRegistrationsByCourseIdsAsync(
        IReadOnlyList<int> courseIds,
        CancellationToken cancellationToken = default)
    {
        if (courseIds.Count == 0)
        {
            return new Dictionary<int, IReadOnlyList<RegistrationDto>>();
        }

        var request = new GetRegistrationsByCourseIdsRequest();
        request.CourseIds.AddRange(courseIds);

        var reply = await client.GetRegistrationsByCourseIdsAsync(
            request,
            deadline: GetDeadline(),
            cancellationToken: cancellationToken);

        return reply.Registrations
            .Select(MapRegistration)
            .GroupBy(r => r.CourseId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<RegistrationDto>)g.ToList());
    }

    public async Task<IReadOnlyList<RegistrationDto>> StreamCourseRegistrationsAsync(
        int courseId,
        bool? activeOnly = null,
        CancellationToken cancellationToken = default)
    {
        var request = new StreamCourseRegistrationsRequest
        {
            CourseId = courseId
        };
        if (activeOnly.HasValue)
        {
            request.ActiveOnly = activeOnly.Value;
        }

        using var call = client.StreamCourseRegistrations(
            request,
            deadline: GetDeadline(),
            cancellationToken: cancellationToken);

        var results = new List<RegistrationDto>();
        await foreach (var reply in call.ResponseStream.ReadAllAsync(cancellationToken))
        {
            results.Add(MapRegistration(reply));
        }

        return results;
    }

    public async Task<IReadOnlyDictionary<int, CourseDto>> GetCoursesByIdsAsync(
        IReadOnlyList<int> courseIds,
        CancellationToken cancellationToken = default)
    {
        if (courseIds.Count == 0)
        {
            return new Dictionary<int, CourseDto>();
        }

        var courses = await GetCoursesAsync(cancellationToken: cancellationToken);
        var idSet = courseIds.ToHashSet();
        return courses.Where(c => idSet.Contains(c.Id)).ToDictionary(c => c.Id);
    }

    public async Task<IReadOnlyDictionary<string, StudentDto>> GetStudentsByIdsAsync(
        IReadOnlyList<string> studentIds,
        CancellationToken cancellationToken = default)
    {
        if (studentIds.Count == 0)
        {
            return new Dictionary<string, StudentDto>(StringComparer.OrdinalIgnoreCase);
        }

        var request = new GetStudentsByIdsRequest();
        request.StudentIds.AddRange(studentIds);

        var reply = await client.GetStudentsByIdsAsync(
            request,
            deadline: GetDeadline(),
            cancellationToken: cancellationToken);

        var result = new Dictionary<string, StudentDto>(StringComparer.OrdinalIgnoreCase);
        foreach (var student in reply.Students)
        {
            result[student.StudentId] = new StudentDto(student.StudentId, student.FullName);
        }

        return result;
    }

    public async Task<DashboardSummaryDto> GetDashboardSummaryAsync(CancellationToken cancellationToken = default)
    {
        var reply = await client.GetDashboardSummaryAsync(
            new GetDashboardSummaryRequest(),
            deadline: GetDeadline(),
            cancellationToken: cancellationToken);

        return new DashboardSummaryDto(
            reply.TotalCourses,
            reply.OpenCourses,
            reply.FullCourses,
            reply.TotalCapacity,
            reply.TotalEnrolled,
            reply.TotalRemainingSeats,
            reply.ActiveRegistrations);
    }

    private static CourseDto MapCourse(CourseReply reply) =>
        new(
            reply.Id,
            reply.Code,
            reply.Name,
            reply.Capacity,
            reply.EnrolledCount,
            reply.RemainingSeats,
            reply.IsOpen);

    private static RegistrationDto MapRegistration(RegistrationReply reply) =>
        new(
            Guid.Parse(reply.Id),
            reply.StudentId,
            reply.CourseId,
            reply.CourseCode,
            reply.CourseName,
            reply.Status,
            DateTimeOffset.Parse(reply.RegisteredAt),
            reply.HasCancelledAt ? DateTimeOffset.Parse(reply.CancelledAt) : null,
            reply.RemainingSeats);
}

public static class GrpcErrorMapper
{
    public static ApiError ExtractApiError(RpcException ex)
    {
        var trailerCode = ex.Trailers.GetValue("error-code");
        var code = !string.IsNullOrWhiteSpace(trailerCode)
            ? trailerCode
            : ex.StatusCode switch
            {
                StatusCode.InvalidArgument => "INVALID_REQUEST",
                StatusCode.NotFound => "NOT_FOUND",
                StatusCode.AlreadyExists or StatusCode.FailedPrecondition => "CONFLICT",
                StatusCode.DeadlineExceeded => "CAPACITY_SERVICE_TIMEOUT",
                StatusCode.Unavailable => "CAPACITY_SERVICE_UNAVAILABLE",
                _ => "GRPC_ERROR"
            };

        var message = ex.StatusCode switch
        {
            StatusCode.Unavailable => "Course Capacity Service tam thoi khong san sang.",
            StatusCode.DeadlineExceeded => "Het thoi gian cho phan hoi tu Course Capacity Service.",
            _ => ex.Status.Detail
        };

        return new ApiError(code, message);
    }

    public static IResult ToHttpResult(RpcException ex, ILogger logger)
    {
        var error = ExtractApiError(ex);
        logger.LogWarning(
            "gRPC call failed: status={StatusCode}, code={ErrorCode}, message={Message}",
            ex.StatusCode,
            error.Code,
            error.Message);

        return ex.StatusCode switch
        {
            StatusCode.InvalidArgument => Results.BadRequest(error),
            StatusCode.NotFound => Results.NotFound(error),
            StatusCode.AlreadyExists or StatusCode.FailedPrecondition => Results.Conflict(error),
            StatusCode.DeadlineExceeded => Results.Json(error, statusCode: StatusCodes.Status504GatewayTimeout),
            StatusCode.Unavailable => Results.Json(error, statusCode: StatusCodes.Status503ServiceUnavailable),
            _ => Results.Json(error, statusCode: StatusCodes.Status502BadGateway)
        };
    }

    public static GraphQLException ToGraphQLException(RpcException ex, ILogger logger)
    {
        var error = ExtractApiError(ex);
        logger.LogWarning(
            "GraphQL -> gRPC call failed: status={StatusCode}, code={ErrorCode}, message={Message}",
            ex.StatusCode,
            error.Code,
            error.Message);

        return new GraphQLException(
            ErrorBuilder.New()
                .SetMessage(error.Message)
                .SetCode(error.Code)
                .Build());
    }
}
