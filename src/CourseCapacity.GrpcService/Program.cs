using CourseCapacity.GrpcService.Data;
using CourseCapacity.GrpcService.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton<CourseCapacityRepository>();
builder.Services.AddGrpc();

var app = builder.Build();

// Ensure SQLite schema and seed data are ready at startup.
app.Services.GetRequiredService<CourseCapacityRepository>();

app.MapGrpcService<CourseCapacityGrpcService>();
app.MapGet("/", () => "CourseCapacity.GrpcService dang chay tren HTTP/2.");

app.Run();
