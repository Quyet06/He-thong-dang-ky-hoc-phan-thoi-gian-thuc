using CourseCapacity.Grpc;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.SignalR;
using Registration.Api.GraphQL;
using Registration.Api.Hubs;
using Registration.Api.Models;
using Registration.Api.Services;

var builder = WebApplication.CreateBuilder(args);

var capacityGrpcUrl = builder.Configuration["Services:CourseCapacityGrpcUrl"] ?? "http://localhost:5101";

builder.Services.AddSingleton(_ => GrpcChannel.ForAddress(capacityGrpcUrl));
builder.Services.AddSingleton(sp =>
    new CourseCapacityService.CourseCapacityServiceClient(sp.GetRequiredService<GrpcChannel>()));
builder.Services.AddSingleton<CourseCapacityGateway>();
builder.Services.AddSingleton<CourseWatcherRegistry>();
builder.Services.AddSignalR();
builder.Services
    .AddGraphQLServer()
    .AddQueryType<RegistrationQuery>()
    .AddTypeExtension<CourseGraphExtensions>()
    .AddTypeExtension<RegistrationGraphExtensions>()
    .AddDataLoader<RegistrationsByCourseDataLoader>()
    .AddDataLoader<StudentByIdDataLoader>()
    .AddDataLoader<CourseByIdDataLoader>();

var app = builder.Build();

app.MapGet("/", () => Results.Ok(new
{
    service = "Registration.Api",
    status = "running",
    hub = "/hubs/courses",
    graphql = "/graphql",
    capacityServiceUrl = capacityGrpcUrl
}));

app.MapGet("/courses", async (
    CourseCapacityGateway gateway,
    ILogger<Program> logger,
    CancellationToken cancellationToken) =>
{
    try
    {
        return Results.Ok(await gateway.GetCoursesAsync(cancellationToken: cancellationToken));
    }
    catch (RpcException ex)
    {
        return GrpcErrorMapper.ToHttpResult(ex, logger);
    }
});

app.MapGet("/courses/{id:int}", async (
    int id,
    CourseCapacityGateway gateway,
    ILogger<Program> logger,
    CancellationToken cancellationToken) =>
{
    try
    {
        var course = await gateway.GetCourseByIdAsync(id, cancellationToken);
        return course is null
            ? Results.NotFound(new ApiError("COURSE_NOT_FOUND", $"Khong tim thay lop hoc phan co ma {id}."))
            : Results.Ok(course);
    }
    catch (RpcException ex)
    {
        return GrpcErrorMapper.ToHttpResult(ex, logger);
    }
});

app.MapGet("/courses/{id:int}/availability", async (
    int id,
    string studentId,
    CourseCapacityGateway gateway,
    ILogger<Program> logger,
    CancellationToken cancellationToken) =>
{
    try
    {
        var availability = await gateway.CheckAvailabilityAsync(studentId, id, cancellationToken);
        return Results.Ok(availability);
    }
    catch (RpcException ex)
    {
        return GrpcErrorMapper.ToHttpResult(ex, logger);
    }
});

app.MapGet("/courses/{id:int}/registrations", async (
    int id,
    bool? activeOnly,
    CourseCapacityGateway gateway,
    ILogger<Program> logger,
    CancellationToken cancellationToken) =>
{
    try
    {
        var items = await gateway.StreamCourseRegistrationsAsync(id, activeOnly, cancellationToken);
        return Results.Ok(items);
    }
    catch (RpcException ex)
    {
        return GrpcErrorMapper.ToHttpResult(ex, logger);
    }
});

app.MapPost("/registrations", async (
    CreateRegistrationRequest request,
    CourseCapacityGateway gateway,
    IHubContext<CourseCapacityHub> hubContext,
    CourseWatcherRegistry watcherRegistry,
    ILogger<Program> logger,
    CancellationToken cancellationToken) =>
{
    RegistrationDto registration;
    try
    {
        registration = await gateway.ReserveSeatAsync(request.StudentId, request.CourseId, cancellationToken);
    }
    catch (RpcException ex)
    {
        return GrpcErrorMapper.ToHttpResult(ex, logger);
    }

    logger.LogInformation(
        "Dang ky thanh cong {RegistrationId}: sinh vien {StudentId} -> lop {CourseCode} (con lai {RemainingSeats} cho)",
        registration.Id,
        registration.StudentId,
        registration.CourseCode,
        registration.RemainingSeats);

    await PublishCapacityUpdateAsync(
        gateway,
        hubContext,
        watcherRegistry,
        logger,
        registration.CourseId,
        "RegistrationCreated",
        cancellationToken);

    return Results.Created($"/registrations/{registration.Id}", registration);
});

app.MapDelete("/registrations/{id:guid}", async (
    Guid id,
    CourseCapacityGateway gateway,
    IHubContext<CourseCapacityHub> hubContext,
    CourseWatcherRegistry watcherRegistry,
    ILogger<Program> logger,
    CancellationToken cancellationToken) =>
{
    RegistrationDto cancelled;
    try
    {
        cancelled = await gateway.ReleaseSeatAsync(id, cancellationToken);
    }
    catch (RpcException ex)
    {
        return GrpcErrorMapper.ToHttpResult(ex, logger);
    }

    logger.LogInformation(
        "Da huy dang ky {RegistrationId}: sinh vien {StudentId} <- lop {CourseCode} (con lai {RemainingSeats} cho)",
        cancelled.Id,
        cancelled.StudentId,
        cancelled.CourseCode,
        cancelled.RemainingSeats);

    await PublishCapacityUpdateAsync(
        gateway,
        hubContext,
        watcherRegistry,
        logger,
        cancelled.CourseId,
        "RegistrationCancelled",
        cancellationToken);

    return Results.Ok(cancelled);
});

app.MapGet("/students/{studentId}/registrations", async (
    string studentId,
    CourseCapacityGateway gateway,
    ILogger<Program> logger,
    CancellationToken cancellationToken) =>
{
    try
    {
        var items = await gateway.GetStudentRegistrationsAsync(studentId, cancellationToken: cancellationToken);
        return Results.Ok(items);
    }
    catch (RpcException ex)
    {
        return GrpcErrorMapper.ToHttpResult(ex, logger);
    }
});

app.MapHub<CourseCapacityHub>("/hubs/courses");
app.MapGraphQL("/graphql");

app.Run();

static async Task PublishCapacityUpdateAsync(
    CourseCapacityGateway gateway,
    IHubContext<CourseCapacityHub> hubContext,
    CourseWatcherRegistry watcherRegistry,
    ILogger logger,
    int courseId,
    string eventType,
    CancellationToken cancellationToken)
{
    CourseDto? course;
    try
    {
        course = await gateway.GetCourseByIdAsync(courseId, cancellationToken);
    }
    catch (RpcException ex)
    {
        logger.LogWarning(ex, "Khong the doc lai thong tin lop {CourseId} de day SignalR", courseId);
        return;
    }

    if (course is null)
    {
        return;
    }

    var payload = new CourseCapacityUpdated(
        course.Id,
        course.Code,
        course.Name,
        course.Capacity,
        course.EnrolledCount,
        course.RemainingSeats,
        eventType,
        DateTimeOffset.UtcNow);

    await hubContext.Clients
        .Group(CourseGroups.AllCourses)
        .SendAsync("CourseCapacityUpdated", payload, cancellationToken);

    var excluded = watcherRegistry.GetAllCourseConnectionIds();
    await hubContext.Clients
        .GroupExcept(CourseGroups.ForCourse(course.Id), excluded)
        .SendAsync("CourseCapacityUpdated", payload, cancellationToken);

    logger.LogInformation(
        "SignalR da day su kien {EventType} cho lop {CourseCode}: con lai {RemainingSeats}/{Capacity} cho",
        eventType,
        course.Code,
        course.RemainingSeats,
        course.Capacity);
}
