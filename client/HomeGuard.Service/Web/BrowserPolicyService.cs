using System.Security;
using HomeGuard.Service.Configuration;
using HomeGuard.Service.Hosting;
using Microsoft.Extensions.Options;

namespace HomeGuard.Service.Web;

/// <summary>
/// Applies the browser DoH policies at start-up and re-asserts them every
/// <see cref="HomeGuardOptions.HostsCheckIntervalSeconds"/>.
/// </summary>
internal sealed partial class BrowserPolicyService(
    BrowserPolicyEnforcer enforcer,
    IOptions<HomeGuardOptions> options,
    TimeProvider time,
    ILogger<BrowserPolicyService> logger) : CriticalBackgroundService(logger)
{
    private string? _lastError;

    protected override async Task RunAsync(CancellationToken stoppingToken)
    {
        Check();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.Value.HostsCheckIntervalSeconds), time);
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            Check();
        }
    }

    private void Check()
    {
        try
        {
            enforcer.Apply();
            _lastError = null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException or IOException)
        {
            // Registry access problems are retried at the next check rather than stopping the service.
            if (_lastError != ex.Message)
            {
                _lastError = ex.Message;
                LogFailed(logger, ex);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not set the browser DoH policies; will try again at the next check")]
    private static partial void LogFailed(ILogger logger, Exception exception);
}
