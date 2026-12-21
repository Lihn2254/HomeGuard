using System.Diagnostics;
using HomeGuard.Core.Control;
using HomeGuard.Core.Policies;
using HomeGuard.Core.Web;
using HomeGuard.Service.Apps;
using HomeGuard.Service.Configuration;
using HomeGuard.Service.Policies;
using HomeGuard.Service.State;
using Microsoft.Extensions.Options;

namespace HomeGuard.Service.Control;

/// <summary>
/// Carries out control-channel requests (<c>homeguard status</c>, <c>reload</c>, <c>pause</c>).
/// Only elevated administrators can reach it: the pipe's ACL is the access check.
/// </summary>
internal sealed partial class ControlRequestHandler
{
    private readonly PolicyStore _store;
    private readonly PolicyWatcherService _watcher;
    private readonly PauseState _pause;
    private readonly ServiceStateStore _state;
    private readonly BlockHistory _history;
    private readonly HomeGuardOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<ControlRequestHandler> _logger;
    private readonly DateTimeOffset _startedAtUtc;
    private readonly string _version;

    public ControlRequestHandler(
        PolicyStore store,
        PolicyWatcherService watcher,
        PauseState pause,
        ServiceStateStore state,
        BlockHistory history,
        IOptions<HomeGuardOptions> options,
        TimeProvider time,
        ILogger<ControlRequestHandler> logger)
    {
        _store = store;
        _watcher = watcher;
        _pause = pause;
        _state = state;
        _history = history;
        _options = options.Value;
        _time = time;
        _logger = logger;

        using var self = Process.GetCurrentProcess();
        _startedAtUtc = new DateTimeOffset(self.StartTime.ToUniversalTime(), TimeSpan.Zero);
        _version = typeof(ControlRequestHandler).Assembly.GetName().Version?.ToString(3) ?? "unknown";
    }

    /// <param name="request">The request as received.</param>
    /// <param name="client">Who sent it, for the log.</param>
    public ControlResponse Handle(ControlRequest request, string client)
    {
        ArgumentNullException.ThrowIfNull(request);
        var command = request.Command?.Trim().ToLowerInvariant();
        switch (command)
        {
            case ControlCommands.Status:
                LogStatusRequested(_logger, client);
                return new ControlResponse { Ok = true, Status = Status() };
            case ControlCommands.Reload:
                return Reload(client);
            case ControlCommands.Pause:
                return Pause(request.Minutes, client);
            default:
                var unknown = request.Command ?? "(none)";
                LogUnknownCommand(_logger, unknown, client);
                return ControlResponse.Failure($"Unknown command '{unknown}'.");
        }
    }

    private StatusReport Status()
    {
        var policy = _store.Current;
        return new StatusReport
        {
            ServiceVersion = _version,
            StartedAtUtc = _startedAtUtc,
            DryRun = _options.DryRun,
            PolicyVersion = policy.PolicyVersion,
            PolicySource = _store.CurrentSource,
            PolicyLoadedAtUtc = _store.CurrentLoadedAtUtc,
            PolicyUpdatedAtUtc = policy.UpdatedAtUtc,
            PolicyErrors = [.. _store.LastErrors.Select(e => e.ToString())],
            PausedUntilUtc = _pause.PausedUntil(),
            AppRuleCount = policy.Apps.Blocked.Count,
            DomainRuleCount = policy.Web.BlockedDomains.Count,
            BlockedHostnameCount = HostsSectionRenderer.RenderNames(policy.Web).Count,
            RecentBlocks = _history.Recent(),
        };
    }

    private ControlResponse Reload(string client)
    {
        LogReloadRequested(_logger, client);
        var result = _watcher.ReloadNow();
        return new ControlResponse
        {
            Ok = true,
            Reload = new ReloadReport(
                result.Changed,
                result.Policy.PolicyVersion,
                result.Source,
                [.. result.Errors.Select(e => e.ToString())]),
        };
    }

    private ControlResponse Pause(int? minutes, string client)
    {
        if (minutes is not { } value || value < 0 || value > ControlChannel.MaxPauseMinutes)
        {
            return ControlResponse.Failure($"Pause takes a number of minutes from 0 (resume now) to {ControlChannel.MaxPauseMinutes}.");
        }

        DateTimeOffset? until = value == 0 ? null : _time.GetUtcNow().AddMinutes(value);
        if (!_state.TryUpdate(state => state with { PausedUntilUtc = until }, out var error))
        {
            LogPauseFailed(_logger, _state.FilePath, error);
            return ControlResponse.Failure($"Could not update {_state.FilePath}: {error}");
        }

        if (until is { } deadline)
        {
            LogPaused(_logger, value, deadline, client);
        }
        else
        {
            LogResumed(_logger, client);
        }

        // Enforcers re-check now rather than at their next periodic check.
        _pause.NotifyChanged();
        return new ControlResponse { Ok = true, Pause = new PauseReport(until) };
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Status requested by {Client}")]
    private static partial void LogStatusRequested(ILogger logger, string client);

    [LoggerMessage(Level = LogLevel.Information, Message = "Policy reload requested by {Client}")]
    private static partial void LogReloadRequested(ILogger logger, string client);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Enforcement paused for {Minutes} minute(s), until {PausedUntilUtc:u}, by {Client}")]
    private static partial void LogPaused(ILogger logger, int minutes, DateTimeOffset pausedUntilUtc, string client);

    [LoggerMessage(Level = LogLevel.Information, Message = "Enforcement resumed by {Client}")]
    private static partial void LogResumed(ILogger logger, string client);

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not record the pause in {Path}: {Error}")]
    private static partial void LogPauseFailed(ILogger logger, string path, string? error);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Unknown control command {Command} from {Client}")]
    private static partial void LogUnknownCommand(ILogger logger, string command, string client);
}
