using HomeGuard.Core.State;
using HomeGuard.Service.Configuration;
using Microsoft.Extensions.Options;

namespace HomeGuard.Service.State;

/// <summary>
/// Answers "is enforcement paused?" from state.json. The file is re-read only when its size or
/// write time changes, so asking on every process start costs one metadata query.
/// An unreadable file means "not paused": a broken pause must never weaken enforcement.
/// </summary>
internal sealed partial class PauseState
{
    private readonly string _path;
    private readonly TimeProvider _time;
    private readonly ILogger<PauseState> _logger;
    private readonly Lock _lock = new();
    private (long Length, DateTime WriteTime)? _stamp;
    private ServiceState _state = ServiceState.Default;

    public PauseState(IOptions<HomeGuardOptions> options, TimeProvider time, ILogger<PauseState> logger)
    {
        _path = Path.Combine(options.Value.DataDirectory, ServiceStateFile.FileName);
        _time = time;
        _logger = logger;
    }

    /// <summary>
    /// Raised by <see cref="NotifyChanged"/> after the control channel pauses or resumes enforcement,
    /// so enforcers re-check at once instead of at their next periodic check. Handlers must be short.
    /// </summary>
    public event EventHandler? Changed;

    public void NotifyChanged() => Changed?.Invoke(this, EventArgs.Empty);

    /// <summary>The time enforcement resumes, or null if it is not paused.</summary>
    public DateTimeOffset? PausedUntil()
    {
        lock (_lock)
        {
            Refresh();
            return _state.IsPausedAt(_time.GetUtcNow()) ? _state.PausedUntilUtc : null;
        }
    }

    private void Refresh()
    {
        var info = new FileInfo(_path);
        (long, DateTime)? stamp = info.Exists ? (info.Length, info.LastWriteTimeUtc) : null;
        if (stamp == _stamp)
        {
            return;
        }

        _stamp = stamp;
        if (stamp is null)
        {
            _state = ServiceState.Default;
            return;
        }

        if (!ServiceStateFile.TryRead(_path, out _state, out var error))
        {
            LogUnreadable(_logger, _path, error);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Ignoring unreadable {Path} (enforcement is not paused): {Error}")]
    private static partial void LogUnreadable(ILogger logger, string path, string? error);
}
