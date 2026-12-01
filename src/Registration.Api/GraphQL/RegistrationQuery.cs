using Registration.Api.Models;
using Registration.Api.Services;

namespace Registration.Api.GraphQL;

/// <summary>
/// GraphQL root Query type for flexible client-driven course and registration queries.
/// </summary>
public sealed class RegistrationQuery
{
    public IReadOnlyList<CourseDto> GetCourses(
        CourseRegistrationStore store,
        bool? onlyOpen = null,
        bool? hasAvailableSeats = null) =>
        store.GetCourses(onlyOpen, hasAvailableSeats);

    public CourseDto? GetCourse(
        CourseRegistrationStore store,
        int id) =>
        store.GetCourseById(id);

    public IReadOnlyList<RegistrationDto> GetStudentRegistrations(
        CourseRegistrationStore store,
        string studentId,
        bool? activeOnly = null)
    {
        var result = store.GetStudentRegistrations(studentId, activeOnly);
        if (!result.IsSuccess)
        {
            throw new GraphQLException(
                ErrorBuilder.New()
                    .SetMessage(result.Error!.Message)
                    .SetCode(result.Error.Code)
                    .Build());
        }

        return result.Value!;
    }

    public DashboardSummaryDto GetDashboardSummary(CourseRegistrationStore store) =>
        store.GetDashboardSummary();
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
