using HomeGuard.Service;

// Skeleton only. Windows service hosting, Serilog and policy loading arrive in M2.
var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddHostedService<Worker>();

var host = builder.Build();
host.Run();
