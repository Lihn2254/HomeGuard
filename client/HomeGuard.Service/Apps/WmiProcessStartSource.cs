using System.Management;
using System.Runtime.InteropServices;

namespace HomeGuard.Service.Apps;

/// <summary>
/// Process starts from WMI's Win32_ProcessStartTrace (kernel trace events, needs admin rights).
/// If the subscription fails or stops, it is re-created with exponential backoff (1 s to 60 s).
/// </summary>
internal sealed partial class WmiProcessStartSource(ILogger<WmiProcessStartSource> logger) : IProcessStartSource
{
    private static readonly TimeSpan s_minBackoff = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan s_maxBackoff = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan s_healthyAfter = TimeSpan.FromMinutes(1);

    public async Task RunAsync(Action<int> onStarted, Action onReconnected, CancellationToken stoppingToken)
    {
        var backoff = s_minBackoff;
        var failures = 0;

        while (!stoppingToken.IsCancellationRequested)
        {
            var stopped = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            ManagementEventWatcher? watcher = null;
            var started = DateTime.UtcNow;
            try
            {
                watcher = new ManagementEventWatcher(
                    new ManagementScope(@"\\.\root\cimv2"),
                    new EventQuery("SELECT ProcessID FROM Win32_ProcessStartTrace"));
                watcher.EventArrived += (_, e) => onStarted(Convert.ToInt32(e.NewEvent["ProcessID"], System.Globalization.CultureInfo.InvariantCulture));
                watcher.Stopped += (_, e) => stopped.TrySetResult(e.Status.ToString());
                watcher.Start();

                if (failures > 0)
                {
                    LogReconnected(logger, failures);
                    onReconnected();
                }
                else
                {
                    LogStarted(logger);
                }

                var status = await stopped.Task.WaitAsync(stoppingToken).ConfigureAwait(false);
                LogStopped(logger, status);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException)
            {
                LogFailed(logger, ex, backoff.TotalSeconds);
            }
            finally
            {
                Stop(watcher);
            }

            failures++;
            if (DateTime.UtcNow - started > s_healthyAfter)
            {
                backoff = s_minBackoff;
            }

            try
            {
                await Task.Delay(backoff, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            backoff = TimeSpan.FromTicks(Math.Min(backoff.Ticks * 2, s_maxBackoff.Ticks));
        }
    }

    private static void Stop(ManagementEventWatcher? watcher)
    {
        if (watcher is null)
        {
            return;
        }

        try
        {
            watcher.Stop();
        }
        catch (Exception ex) when (ex is ManagementException or COMException)
        {
            // Already broken; disposing is all that is left.
        }

        watcher.Dispose();
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Watching process starts (WMI Win32_ProcessStartTrace)")]
    private static partial void LogStarted(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Process start watcher reconnected after {Failures} failure(s); rescanning running processes")]
    private static partial void LogReconnected(ILogger logger, int failures);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Process start watcher stopped ({Status}); reconnecting")]
    private static partial void LogStopped(ILogger logger, string status);

    [LoggerMessage(Level = LogLevel.Error, Message = "Process start watcher failed; retrying in {RetrySeconds} s (the periodic sweep keeps enforcing meanwhile)")]
    private static partial void LogFailed(ILogger logger, Exception exception, double retrySeconds);
}
