namespace HomeGuard.Service.Apps;

/// <summary>Reports process starts as they happen.</summary>
internal interface IProcessStartSource
{
    /// <summary>
    /// Runs until <paramref name="stoppingToken"/> fires, calling <paramref name="onStarted"/> with
    /// the PID of each new process. Recovers from its own failures; <paramref name="onReconnected"/>
    /// is called after recovering, because starts may have been missed meanwhile.
    /// </summary>
    Task RunAsync(Action<int> onStarted, Action onReconnected, CancellationToken stoppingToken);
}
