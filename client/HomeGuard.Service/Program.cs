using HomeGuard.Core.Apps;
using HomeGuard.Core.Policies;
using HomeGuard.Core.Safety;
using HomeGuard.Service.Apps;
using HomeGuard.Service.Configuration;
using HomeGuard.Service.Control;
using HomeGuard.Service.Hosting;
using HomeGuard.Service.Policies;
using HomeGuard.Service.Security;
using HomeGuard.Service.State;
using HomeGuard.Service.Web;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Options;
using Serilog;

var isWindowsService = WindowsServiceHelpers.IsWindowsService();
Log.Logger = ServiceLogging.CreateBootstrapLogger(isWindowsService);

// "HomeGuard.Service.exe cleanup" (uninstall scripts): undo system changes and exit.
var isCleanup = args.Length > 0 && string.Equals(args[0], CleanupCommand.Verb, StringComparison.OrdinalIgnoreCase);

try
{
    var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
    {
        Args = isCleanup ? args[1..] : args,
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

    if (isCleanup)
    {
        using var loggerFactory = LoggerFactory.Create(_ => { });
        return await CleanupCommand.RunAsync(options, new WindowsDnsCache(loggerFactory.CreateLogger<WindowsDnsCache>()), new WindowsPolicyRegistry(), Console.Out).ConfigureAwait(false);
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
    builder.Services.AddSingleton<PauseState>();
    builder.Services.AddSingleton<ServiceStateStore>();

    // App blocker (M4).
    builder.Services.AddSingleton(new ProtectedProcessGuard(ProtectedPaths.ForThisMachine(AppContext.BaseDirectory)));
    builder.Services.AddSingleton<IExecutableInspector>(new CachingExecutableInspector(ExecutableInspector.Instance));
    builder.Services.AddSingleton<AppBlockEvaluator>();
    builder.Services.AddSingleton<IProcessSystem, WindowsProcessSystem>();
    builder.Services.AddSingleton<IProcessStartSource, WmiProcessStartSource>();
    builder.Services.AddSingleton<AppEnforcer>();

    // Web blocker (M5).
    builder.Services.AddSingleton<HostsFileWriter>();
    builder.Services.AddSingleton<IDnsCache, WindowsDnsCache>();

    // Browser DoH policies (M6).
    builder.Services.AddSingleton<IPolicyRegistry>(new WindowsPolicyRegistry());
    builder.Services.AddSingleton<BrowserPolicyEnforcer>();

    // Control channel for homeguard.exe (M7).
    builder.Services.AddSingleton<BlockHistory>();
    builder.Services.AddSingleton<PolicyWatcherService>();
    builder.Services.AddSingleton<ControlRequestHandler>();

    // Order matters: hosted services start in registration order, and the policy must be loaded
    // before any enforcer (M4-M6) starts. The control channel comes last.
    builder.Services.AddHostedService(sp => sp.GetRequiredService<PolicyWatcherService>());
    builder.Services.AddHostedService<AppBlockerService>();
    builder.Services.AddHostedService<HostsGuardService>();
    builder.Services.AddHostedService<BrowserPolicyService>();
    // A console run (development, dry run) also admits the user who started it, so the CLI can be
    // tried without elevation; the installed service admits SYSTEM and Administrators only.
    builder.Services.AddHostedService(sp => new ControlPipeServer(
        sp.GetRequiredService<ControlRequestHandler>(),
        sp.GetRequiredService<IProcessSystem>(),
        sp.GetRequiredService<ILogger<ControlPipeServer>>(),
        HomeGuard.Core.Control.ControlChannel.PipeName,
        () => ControlPipeSecurity.Create(includeCurrentUser: !isWindowsService)));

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
