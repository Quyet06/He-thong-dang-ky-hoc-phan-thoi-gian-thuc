using Audit.Worker.Data;
using Audit.Worker.Workers;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddSingleton<AuditRepository>();
builder.Services.AddHostedService<AuditConsumerWorker>();

var host = builder.Build();
host.Run();
