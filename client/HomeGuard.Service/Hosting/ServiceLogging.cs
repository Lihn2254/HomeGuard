using HomeGuard.Service.Configuration;
using Serilog;
using Serilog.Events;

namespace HomeGuard.Service.Hosting;

/// <summary>Serilog set-up: daily rolling files in the data folder, warnings and errors to the Event Log.</summary>
internal static class ServiceLogging
{
    /// <summary>Event Log source; registered by the install script (creating a source needs admin rights).</summary>
    public const string EventLogSource = "HomeGuard";

    private const string FileTemplate =
        "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}";

    private const string ConsoleTemplate =
        "{Timestamp:HH:mm:ss} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}";

    /// <summary>Logger used until the host is built, so start-up failures are still recorded.</summary>
    public static Serilog.Extensions.Hosting.ReloadableLogger CreateBootstrapLogger(bool isWindowsService)
    {
        var config = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.Console(outputTemplate: ConsoleTemplate, formatProvider: System.Globalization.CultureInfo.InvariantCulture);
        if (isWindowsService)
        {
            config.WriteTo.EventLog(EventLogSource, manageEventSource: false, formatProvider: System.Globalization.CultureInfo.InvariantCulture, restrictedToMinimumLevel: LogEventLevel.Warning);
        }

        return config.CreateBootstrapLogger();
    }

    /// <summary>Full configuration. Minimum levels come from the "Serilog" section of appsettings.json.</summary>
    public static void Configure(LoggerConfiguration config, IConfiguration configuration, HomeGuardOptions options, bool isWindowsService)
    {
        config
            .ReadFrom.Configuration(configuration)
            .Enrich.FromLogContext()
            .WriteTo.File(
                Path.Combine(options.LogDirectory, "homeguard-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: options.LogRetentionDays,
                fileSizeLimitBytes: 20 * 1024 * 1024,
                rollOnFileSizeLimit: true,
                outputTemplate: FileTemplate,
                formatProvider: System.Globalization.CultureInfo.InvariantCulture);

        if (isWindowsService)
        {
            config.WriteTo.EventLog(EventLogSource, manageEventSource: false, formatProvider: System.Globalization.CultureInfo.InvariantCulture, restrictedToMinimumLevel: LogEventLevel.Warning);
        }
        else
        {
            config.WriteTo.Console(outputTemplate: ConsoleTemplate, formatProvider: System.Globalization.CultureInfo.InvariantCulture);
        }
    }
}
