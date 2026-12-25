using Notification.Service.Hubs;
using Notification.Service.Services;
using Notification.Service.Workers;
using Registration.Contracts;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSignalR();
builder.Services.AddSingleton<CourseWatcherRegistry>();
builder.Services.AddSingleton<NotificationStore>();
builder.Services.AddHostedService<RegistrationEventSubscriberWorker>();

var app = builder.Build();

app.MapGet("/", (IConfiguration configuration) => Results.Ok(new
{
    service = "Notification.Service",
    status = "running",
    hub = "/hubs/courses",
    exchange = MessagingNames.RegistrationEventsExchange,
    queue = MessagingNames.NotificationQueue,
    bindingPattern = configuration["RabbitMq:BindingPattern"] ?? RoutingKeys.AllRegistrationEvents
}));

app.MapGet("/notifications/courses", (NotificationStore store) =>
{
    return Results.Ok(store.GetAllLatest());
});

app.MapGet("/notifications/courses/{courseId:int}", (int courseId, NotificationStore store) =>
{
    var latest = store.GetLatestForCourse(courseId);
    return latest is null
        ? Results.NotFound(new { code = "NOTIFICATION_NOT_FOUND", message = $"Chua co thong bao cho lop {courseId}." })
        : Results.Ok(latest);
});

app.MapHub<CourseCapacityHub>("/hubs/courses");

app.Run();
