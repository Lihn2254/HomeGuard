namespace HomeGuard.Service.Hosting;

/// <summary>
/// Base for enforcement loops. An unexpected exception is logged as critical, the process exit
/// code is set to 1 and the host stops. The installer sets the service's failure actions to
/// apply to non-zero exits (sc.exe failureflag), so Windows restarts the service cleanly instead
/// of it limping on with a dead enforcer.
/// </summary>
internal abstract partial class CriticalBackgroundService(ILogger logger) : BackgroundService
{
    protected sealed override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await RunAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
        catch (Exception ex)
        {
            Environment.ExitCode = 1;
            LogCrashed(logger, ex, GetType().Name);
            throw;
        }
    }

    /// <summary>The service loop. Return or throw <see cref="OperationCanceledException"/> when <paramref name="stoppingToken"/> fires.</summary>
    protected abstract Task RunAsync(CancellationToken stoppingToken);

    [LoggerMessage(Level = LogLevel.Critical, Message = "{Component} failed; stopping the service so Windows restarts it")]
    private static partial void LogCrashed(ILogger logger, Exception exception, string component);
}
