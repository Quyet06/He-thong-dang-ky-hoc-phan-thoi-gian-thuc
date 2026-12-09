using Grpc.Core;
using Registration.Api.Models;
using Registration.Api.Services;

namespace Registration.Api.GraphQL;

/// <summary>
/// GraphQL root Query type backed by CourseCapacity.GrpcService.
/// </summary>
public sealed class RegistrationQuery
{
    public async Task<IReadOnlyList<CourseDto>> GetCoursesAsync(
        CourseCapacityGateway gateway,
        ILogger<RegistrationQuery> logger,
        bool? onlyOpen = null,
        bool? hasAvailableSeats = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await gateway.GetCoursesAsync(onlyOpen, hasAvailableSeats, cancellationToken);
        }
        catch (RpcException ex)
        {
            throw GrpcErrorMapper.ToGraphQLException(ex, logger);
        }
    }

    public async Task<CourseDto?> GetCourseAsync(
        CourseCapacityGateway gateway,
        ILogger<RegistrationQuery> logger,
        int id,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await gateway.GetCourseByIdAsync(id, cancellationToken);
        }
        catch (RpcException ex)
        {
            throw GrpcErrorMapper.ToGraphQLException(ex, logger);
        }
    }

    public async Task<IReadOnlyList<RegistrationDto>> GetStudentRegistrationsAsync(
        CourseCapacityGateway gateway,
        ILogger<RegistrationQuery> logger,
        string studentId,
        bool? activeOnly = null,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await gateway.GetStudentRegistrationsAsync(studentId, activeOnly, cancellationToken);
        }
        catch (RpcException ex)
        {
            throw GrpcErrorMapper.ToGraphQLException(ex, logger);
        }
    }

    public async Task<DashboardSummaryDto> GetDashboardSummaryAsync(
        CourseCapacityGateway gateway,
        ILogger<RegistrationQuery> logger,
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await gateway.GetDashboardSummaryAsync(cancellationToken);
        }
        catch (RpcException ex)
        {
            throw GrpcErrorMapper.ToGraphQLException(ex, logger);
        }
    }
}

[ExtendObjectType<CourseDto>]
public sealed class CourseGraphExtensions
{
    public async Task<IReadOnlyList<RegistrationDto>> GetRegistrationsAsync(
        [Parent] CourseDto course,
        RegistrationsByCourseDataLoader loader,
        bool? activeOnly = null,
        CancellationToken cancellationToken = default)
    {
        var registrations = await loader.LoadAsync(course.Id, cancellationToken) ?? [];

        if (activeOnly == true)
        {
            return registrations.Where(r => r.Status == "Active").ToList();
        }

        if (activeOnly == false)
        {
            return registrations.Where(r => r.Status != "Active").ToList();
        }

        return registrations;
    }
}

[ExtendObjectType<RegistrationDto>]
public sealed class RegistrationGraphExtensions
{
    public async Task<StudentDto?> GetStudentAsync(
        [Parent] RegistrationDto registration,
        StudentByIdDataLoader loader,
        CancellationToken cancellationToken = default) =>
        await loader.LoadAsync(registration.StudentId, cancellationToken);

    public async Task<CourseDto?> GetCourseAsync(
        [Parent] RegistrationDto registration,
        CourseByIdDataLoader loader,
        CancellationToken cancellationToken = default) =>
        await loader.LoadAsync(registration.CourseId, cancellationToken);
}
