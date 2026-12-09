using GreenDonut;
using Registration.Api.Models;
using Registration.Api.Services;

namespace Registration.Api.GraphQL;

/// <summary>
/// Batches registration lookups across multiple courses via gRPC to prevent N+1 calls.
/// </summary>
public sealed class RegistrationsByCourseDataLoader(
    CourseCapacityGateway gateway,
    IBatchScheduler batchScheduler,
    DataLoaderOptions options)
    : BatchDataLoader<int, IReadOnlyList<RegistrationDto>>(batchScheduler, options)
{
    protected override async Task<IReadOnlyDictionary<int, IReadOnlyList<RegistrationDto>>> LoadBatchAsync(
        IReadOnlyList<int> keys,
        CancellationToken cancellationToken)
    {
        var grouped = await gateway.GetRegistrationsByCourseIdsAsync(keys, cancellationToken);
        return keys.ToDictionary(
            id => id,
            id => grouped.TryGetValue(id, out var items) ? items : Array.Empty<RegistrationDto>());
    }
}

/// <summary>
/// Batches student lookups via gRPC for nested Registration.student selections.
/// </summary>
public sealed class StudentByIdDataLoader(
    CourseCapacityGateway gateway,
    IBatchScheduler batchScheduler,
    DataLoaderOptions options)
    : BatchDataLoader<string, StudentDto>(batchScheduler, options)
{
    protected override async Task<IReadOnlyDictionary<string, StudentDto>> LoadBatchAsync(
        IReadOnlyList<string> keys,
        CancellationToken cancellationToken) =>
        await gateway.GetStudentsByIdsAsync(keys, cancellationToken);
}

/// <summary>
/// Batches course lookups via gRPC for nested Registration.course selections.
/// </summary>
public sealed class CourseByIdDataLoader(
    CourseCapacityGateway gateway,
    IBatchScheduler batchScheduler,
    DataLoaderOptions options)
    : BatchDataLoader<int, CourseDto>(batchScheduler, options)
{
    protected override async Task<IReadOnlyDictionary<int, CourseDto>> LoadBatchAsync(
        IReadOnlyList<int> keys,
        CancellationToken cancellationToken) =>
        await gateway.GetCoursesByIdsAsync(keys, cancellationToken);
}
