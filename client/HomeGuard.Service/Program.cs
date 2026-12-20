using HomeGuard.Core.Policies;
using HomeGuard.Service.Configuration;
using HomeGuard.Service.Hosting;
using HomeGuard.Service.Policies;
using HomeGuard.Service.Security;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Options;
using Serilog;

var isWindowsService = WindowsServiceHelpers.IsWindowsService();
Log.Logger = ServiceLogging.CreateBootstrapLogger(isWindowsService);

try
{
    var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
    {
        Args = args,
        // A service starts in System32; settings live next to the executable.
        ContentRootPath = AppContext.BaseDirectory,
    });

    var options = builder.Configuration.GetSection(HomeGuardOptions.SectionName).Get<HomeGuardOptions>() ?? new HomeGuardOptions();
    options.Normalize();
    var invalid = options.Validate();
    if (invalid.Count > 0)
    {
        throw new InvalidOperationException("Invalid settings in appsettings.json: " + string.Join(" ", invalid));
    }

    var dryRunForced = options.ApplyConsoleSafety(isWindowsService);

    Directory.CreateDirectory(options.DataDirectory);
    if (isWindowsService)
    {
        DataDirectorySecurity.EnsureProtected(options.DataDirectory);
    }

    Directory.CreateDirectory(options.LogDirectory);

    builder.Services.AddWindowsService(o => o.ServiceName = "HomeGuard");
    builder.Services.AddSerilog(config => ServiceLogging.Configure(config, builder.Configuration, options, isWindowsService));
    builder.Services.AddSingleton(Options.Create(options));
    builder.Services.AddSingleton(TimeProvider.System);
    builder.Services.AddSingleton(new PolicyStore(options.DataDirectory));

    // Order matters: hosted services start in registration order, and the policy must be loaded
    // before any enforcer (M4-M6) starts.
    builder.Services.AddHostedService<PolicyWatcherService>();

    using var host = builder.Build();

    var startupLog = Log.ForContext(Serilog.Core.Constants.SourceContextPropertyName, "HomeGuard.Service");
    startupLog.Information(
        "HomeGuard {Version} starting (windows service: {IsWindowsService}, dry run: {DryRun}, data: {DataDirectory})",
        typeof(Program).Assembly.GetName().Version, isWindowsService, options.DryRun, options.DataDirectory);
    if (dryRunForced)
    {
        startupLog.Warning("Running outside a Windows service: dry run forced on. Set HomeGuard:AllowConsoleEnforcement=true only inside the test VM");
    }

    await host.RunAsync().ConfigureAwait(false);
    return Environment.ExitCode;
}
catch (Exception ex)
{
    Log.Fatal(ex, "HomeGuard failed to start or crashed");
    return 1;
}
finally
{
    await Log.CloseAndFlushAsync().ConfigureAwait(false);
}
