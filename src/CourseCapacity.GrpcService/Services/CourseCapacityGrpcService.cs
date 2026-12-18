using CourseCapacity.Grpc;
using CourseCapacity.GrpcService.Data;
using Grpc.Core;

namespace CourseCapacity.GrpcService.Services;

/// <summary>
/// gRPC service exposing course capacity checks, atomic seat reservation/release, and query operations.
/// </summary>
public sealed class CourseCapacityGrpcService(
    CourseCapacityRepository repository,
    ILogger<CourseCapacityGrpcService> logger) : CourseCapacity.Grpc.CourseCapacityService.CourseCapacityServiceBase
{
    public override async Task<GetCoursesReply> GetCourses(
        GetCoursesRequest request,
        ServerCallContext context)
    {
        bool? onlyOpen = request.HasOnlyOpen ? request.OnlyOpen : null;
        bool? hasAvailable = request.HasHasAvailableSeats ? request.HasAvailableSeats : null;

        var courses = await repository.GetCoursesAsync(onlyOpen, hasAvailable, context.CancellationToken);
        var reply = new GetCoursesReply();
        reply.Courses.AddRange(courses.Select(ToCourseReply));
        return reply;
    }

    public override async Task<CourseReply> GetCourse(
        GetCourseRequest request,
        ServerCallContext context)
    {
        var course = await repository.GetCourseAsync(request.CourseId, context.CancellationToken);
        if (course is null)
        {
            throw CreateRpcException(new DomainError(
                DomainErrorKind.NotFound,
                "COURSE_NOT_FOUND",
                $"Khong tim thay lop hoc phan co ma {request.CourseId}."));
        }

        return ToCourseReply(course);
    }

    public override async Task<CheckAvailabilityReply> CheckAvailability(
        CheckAvailabilityRequest request,
        ServerCallContext context)
    {
        var result = await repository.CheckAvailabilityAsync(
            request.StudentId,
            request.CourseId,
            context.CancellationToken);

        if (!result.IsSuccess)
        {
            throw CreateRpcException(result.Error!);
        }

        var availability = result.Value!;
        logger.LogInformation(
            "gRPC CheckAvailability: student={StudentId}, course={CourseId}, canRegister={CanRegister}, reason={Reason}",
            request.StudentId,
            request.CourseId,
            availability.CanRegister,
            availability.ReasonCode);

        return new CheckAvailabilityReply
        {
            CanRegister = availability.CanRegister,
            ReasonCode = availability.ReasonCode,
            Message = availability.Message,
            RemainingSeats = availability.RemainingSeats
        };
    }

    public override async Task<RegistrationReply> ReserveSeat(
        ReserveSeatRequest request,
        ServerCallContext context)
    {
        var result = await repository.ReserveSeatAsync(
            request.StudentId,
            request.CourseId,
            context.CancellationToken);

        if (!result.IsSuccess)
        {
            logger.LogWarning(
                "gRPC ReserveSeat that bai: student={StudentId}, course={CourseId}, code={Code}",
                request.StudentId,
                request.CourseId,
                result.Error!.Code);

            throw CreateRpcException(result.Error!);
        }

        var registration = result.Value!;
        logger.LogInformation(
            "gRPC ReserveSeat thanh cong: registration={RegistrationId}, student={StudentId}, course={CourseCode}, remaining={Remaining}",
            registration.Id,
            registration.StudentId,
            registration.CourseCode,
            registration.RemainingSeats);

        return ToRegistrationReply(registration);
    }

    public override async Task<RegistrationReply> ReleaseSeat(
        ReleaseSeatRequest request,
        ServerCallContext context)
    {
        var result = await repository.ReleaseSeatAsync(
            request.RegistrationId,
            context.CancellationToken);

        if (!result.IsSuccess)
        {
            logger.LogWarning(
                "gRPC ReleaseSeat that bai: registration={RegistrationId}, code={Code}",
                request.RegistrationId,
                result.Error!.Code);

            throw CreateRpcException(result.Error!);
        }

        var registration = result.Value!;
        logger.LogInformation(
            "gRPC ReleaseSeat thanh cong: registration={RegistrationId}, student={StudentId}, course={CourseCode}, remaining={Remaining}",
            registration.Id,
            registration.StudentId,
            registration.CourseCode,
            registration.RemainingSeats);

        return ToRegistrationReply(registration);
    }

    public override async Task<GetRegistrationsReply> GetStudentRegistrations(
        GetStudentRegistrationsRequest request,
        ServerCallContext context)
    {
        bool? activeOnly = request.HasActiveOnly ? request.ActiveOnly : null;
        var result = await repository.GetStudentRegistrationsAsync(
            request.StudentId,
            activeOnly,
            context.CancellationToken);

        if (!result.IsSuccess)
        {
            throw CreateRpcException(result.Error!);
        }

        var reply = new GetRegistrationsReply();
        reply.Registrations.AddRange(result.Value!.Select(ToRegistrationReply));
        return reply;
    }

    public override async Task<GetRegistrationsReply> GetRegistrationsByCourseIds(
        GetRegistrationsByCourseIdsRequest request,
        ServerCallContext context)
    {
        var items = await repository.GetRegistrationsByCourseIdsAsync(
            request.CourseIds,
            context.CancellationToken);

        var reply = new GetRegistrationsReply();
        reply.Registrations.AddRange(items.Select(ToRegistrationReply));
        return reply;
    }

    public override async Task StreamCourseRegistrations(
        StreamCourseRegistrationsRequest request,
        IServerStreamWriter<RegistrationReply> responseStream,
        ServerCallContext context)
    {
        var course = await repository.GetCourseAsync(request.CourseId, context.CancellationToken);
        if (course is null)
        {
            throw CreateRpcException(new DomainError(
                DomainErrorKind.NotFound,
                "COURSE_NOT_FOUND",
                $"Khong tim thay lop hoc phan co ma {request.CourseId}."));
        }

        var items = await repository.GetRegistrationsByCourseIdsAsync(
            [request.CourseId],
            context.CancellationToken);

        IEnumerable<RegistrationRecord> filtered = items;
        if (request.HasActiveOnly)
        {
            filtered = request.ActiveOnly
                ? items.Where(r => r.Status == "Active")
                : items.Where(r => r.Status != "Active");
        }

        foreach (var item in filtered)
        {
            context.CancellationToken.ThrowIfCancellationRequested();
            await responseStream.WriteAsync(ToRegistrationReply(item), context.CancellationToken);
        }
    }

    public override async Task<GetStudentsReply> GetStudentsByIds(
        GetStudentsByIdsRequest request,
        ServerCallContext context)
    {
        var students = await repository.GetStudentsByIdsAsync(
            request.StudentIds,
            context.CancellationToken);

        var reply = new GetStudentsReply();
        reply.Students.AddRange(students.Select(s => new StudentReply
        {
            StudentId = s.StudentId,
            FullName = s.FullName
        }));
        return reply;
    }

    public override async Task<DashboardSummaryReply> GetDashboardSummary(
        GetDashboardSummaryRequest request,
        ServerCallContext context)
    {
        var summary = await repository.GetDashboardSummaryAsync(context.CancellationToken);
        return new DashboardSummaryReply
        {
            TotalCourses = summary.TotalCourses,
            OpenCourses = summary.OpenCourses,
            FullCourses = summary.FullCourses,
            TotalCapacity = summary.TotalCapacity,
            TotalEnrolled = summary.TotalEnrolled,
            TotalRemainingSeats = summary.TotalRemainingSeats,
            ActiveRegistrations = summary.ActiveRegistrations
        };
    }

    private static CourseReply ToCourseReply(CourseRecord course) =>
        new()
        {
            Id = course.Id,
            Code = course.Code,
            Name = course.Name,
            Capacity = course.Capacity,
            EnrolledCount = course.EnrolledCount,
            RemainingSeats = course.RemainingSeats,
            IsOpen = course.IsOpen
        };

    private static RegistrationReply ToRegistrationReply(RegistrationRecord reg)
    {
        var reply = new RegistrationReply
        {
            Id = reg.Id.ToString(),
            StudentId = reg.StudentId,
            CourseId = reg.CourseId,
            CourseCode = reg.CourseCode,
            CourseName = reg.CourseName,
            Status = reg.Status,
            RegisteredAt = reg.RegisteredAt.ToString("O"),
            RemainingSeats = reg.RemainingSeats
        };

        if (reg.CancelledAt.HasValue)
        {
            reply.CancelledAt = reg.CancelledAt.Value.ToString("O");
        }

        return reply;
    }

    private static RpcException CreateRpcException(DomainError error)
    {
        var statusCode = error.Kind switch
        {
            DomainErrorKind.Validation => StatusCode.InvalidArgument,
            DomainErrorKind.NotFound => StatusCode.NotFound,
            DomainErrorKind.AlreadyExists => StatusCode.AlreadyExists,
            DomainErrorKind.FailedPrecondition => StatusCode.FailedPrecondition,
            _ => StatusCode.InvalidArgument
        };

        var trailers = new Metadata
        {
            { "error-code", error.Code }
        };

        return new RpcException(new Status(statusCode, error.Message), trailers);
    }
}
