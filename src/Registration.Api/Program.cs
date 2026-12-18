using CourseCapacity.Grpc;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.AspNetCore.SignalR;
using Registration.Api.GraphQL;
using Registration.Api.Hubs;
using Registration.Api.Models;
using Registration.Api.Services;
using Registration.Contracts;

var builder = WebApplication.CreateBuilder(args);

var capacityGrpcUrl = builder.Configuration["Services:CourseCapacityGrpcUrl"] ?? "http://localhost:5101";

builder.Services.AddSingleton(_ => GrpcChannel.ForAddress(capacityGrpcUrl));
builder.Services.AddSingleton(sp =>
    new CourseCapacityService.CourseCapacityServiceClient(sp.GetRequiredService<GrpcChannel>()));
builder.Services.AddSingleton<CourseCapacityGateway>();
builder.Services.AddSingleton<RabbitMqQueuePublisher>();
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
    RabbitMqQueuePublisher queuePublisher,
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

    await DispatchRegistrationChangedAsync(
        gateway,
        queuePublisher,
        hubContext,
        watcherRegistry,
        logger,
        registration,
        RegistrationEventTypes.Created,
        cancellationToken);

    return Results.Created($"/registrations/{registration.Id}", registration);
});

app.MapDelete("/registrations/{id:guid}", async (
    Guid id,
    CourseCapacityGateway gateway,
    RabbitMqQueuePublisher queuePublisher,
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

    await DispatchRegistrationChangedAsync(
        gateway,
        queuePublisher,
        hubContext,
        watcherRegistry,
        logger,
        cancelled,
        RegistrationEventTypes.Cancelled,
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

static async Task DispatchRegistrationChangedAsync(
    CourseCapacityGateway gateway,
    RabbitMqQueuePublisher queuePublisher,
    IHubContext<CourseCapacityHub> hubContext,
    CourseWatcherRegistry watcherRegistry,
    ILogger logger,
    RegistrationDto registration,
    string eventType,
    CancellationToken cancellationToken)
{
    CourseDto? course = null;
    try
    {
        course = await gateway.GetCourseByIdAsync(registration.CourseId, cancellationToken);
    }
    catch (RpcException ex)
    {
        logger.LogWarning(ex, "Khong the doc lai thong tin lop {CourseId} sau thay doi", registration.CourseId);
    }

    var capacity = course?.Capacity ?? registration.RemainingSeats;
    var enrolledCount = course?.EnrolledCount ?? 0;
    var remainingSeats = course?.RemainingSeats ?? registration.RemainingSeats;
    var now = DateTimeOffset.UtcNow;

    var auditMessage = new RegistrationEventMessage(
        EventId: Guid.NewGuid(),
        EventType: eventType,
        RegistrationId: registration.Id,
        StudentId: registration.StudentId,
        CourseId: registration.CourseId,
        CourseCode: registration.CourseCode,
        CourseName: registration.CourseName,
        Capacity: capacity,
        EnrolledCount: enrolledCount,
        RemainingSeats: remainingSeats,
        OccurredAt: now);

    await queuePublisher.PublishAuditEventAsync(auditMessage, cancellationToken);

    var signalRPayload = new CourseCapacityUpdated(
        registration.CourseId,
        registration.CourseCode,
        registration.CourseName,
        capacity,
        enrolledCount,
        remainingSeats,
        eventType,
        now);

    await hubContext.Clients
        .Group(CourseGroups.AllCourses)
        .SendAsync("CourseCapacityUpdated", signalRPayload, cancellationToken);

    var excluded = watcherRegistry.GetAllCourseConnectionIds();
    await hubContext.Clients
        .GroupExcept(CourseGroups.ForCourse(registration.CourseId), excluded)
        .SendAsync("CourseCapacityUpdated", signalRPayload, cancellationToken);

    logger.LogInformation(
        "SignalR da day su kien {EventType} cho lop {CourseCode}: con lai {RemainingSeats}/{Capacity} cho",
        eventType,
        registration.CourseCode,
        remainingSeats,
        capacity);
}
