using GreenDonut;
using Registration.Api.Models;
using Registration.Api.Services;

namespace Registration.Api.GraphQL;

/// <summary>
/// Batches registration lookups across multiple courses to prevent N+1 queries.
/// </summary>
public sealed class RegistrationsByCourseDataLoader(
    CourseRegistrationStore store,
    IBatchScheduler batchScheduler,
    DataLoaderOptions options)
    : BatchDataLoader<int, IReadOnlyList<RegistrationDto>>(batchScheduler, options)
{
    protected override Task<IReadOnlyDictionary<int, IReadOnlyList<RegistrationDto>>> LoadBatchAsync(
        IReadOnlyList<int> keys,
        CancellationToken cancellationToken)
    {
        var grouped = store.GetRegistrationsByCourseIds(keys);
        var result = keys.ToDictionary(
            id => id,
            id => grouped.TryGetValue(id, out var items) ? items : Array.Empty<RegistrationDto>());

        return Task.FromResult<IReadOnlyDictionary<int, IReadOnlyList<RegistrationDto>>>(result);
    }
}

/// <summary>
/// Batches student lookups for nested Registration.student selections.
/// </summary>
public sealed class StudentByIdDataLoader(
    CourseRegistrationStore store,
    IBatchScheduler batchScheduler,
    DataLoaderOptions options)
    : BatchDataLoader<string, StudentDto>(batchScheduler, options)
{
    protected override Task<IReadOnlyDictionary<string, StudentDto>> LoadBatchAsync(
        IReadOnlyList<string> keys,
        CancellationToken cancellationToken)
    {
        return Task.FromResult(store.GetStudentsByIds(keys));
    }
}

/// <summary>
/// Batches course lookups for nested Registration.course selections.
/// </summary>
public sealed class CourseByIdDataLoader(
    CourseRegistrationStore store,
    IBatchScheduler batchScheduler,
    DataLoaderOptions options)
    : BatchDataLoader<int, CourseDto>(batchScheduler, options)
{
    protected override Task<IReadOnlyDictionary<int, CourseDto>> LoadBatchAsync(
        IReadOnlyList<int> keys,
        CancellationToken cancellationToken)
    {
        return Task.FromResult(store.GetCoursesByIds(keys));
    }
}
