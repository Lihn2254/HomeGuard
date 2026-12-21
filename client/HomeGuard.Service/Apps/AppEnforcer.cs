using System.Security.Principal;
using HomeGuard.Core.Apps;
using HomeGuard.Core.Control;
using HomeGuard.Core.Policies;
using HomeGuard.Core.Safety;
using HomeGuard.Service.Configuration;
using HomeGuard.Service.State;
using Microsoft.Extensions.Options;

namespace HomeGuard.Service.Apps;

/// <summary>
/// Applies the app rules to processes: evaluates each one and closes blocked processes together
/// with their child processes. Not thread-safe: <see cref="AppBlockerService"/> calls it from one loop.
/// </summary>
internal sealed partial class AppEnforcer
{
    private const int MaxDescendants = 256;

    private readonly PolicyStore _store;
    private readonly IProcessSystem _processes;
    private readonly AppBlockEvaluator _evaluator;
    private readonly ProtectedProcessGuard _guard;
    private readonly PauseState _pause;
    private readonly BlockHistory _history;
    private readonly HomeGuardOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<AppEnforcer> _logger;
    private readonly int _ownProcessId = Environment.ProcessId;

    // Processes already reported as "would block" (dry run) or "rule not applied" (exempt), so the
    // periodic sweep does not repeat the same line every 15 seconds. Pruned on every full scan.
    private readonly HashSet<(int ProcessId, DateTime StartTimeUtc)> _reported = [];
    private readonly Dictionary<SecurityIdentifier, string> _userNames = [];
    private DateTimeOffset? _reportedPause;

    public AppEnforcer(
        PolicyStore store,
        IProcessSystem processes,
        AppBlockEvaluator evaluator,
        ProtectedProcessGuard guard,
        PauseState pause,
        BlockHistory history,
        IOptions<HomeGuardOptions> options,
        TimeProvider time,
        ILogger<AppEnforcer> logger)
    {
        _store = store;
        _processes = processes;
        _evaluator = evaluator;
        _guard = guard;
        _pause = pause;
        _history = history;
        _options = options.Value;
        _time = time;
        _logger = logger;
    }

    /// <summary>Evaluates one newly started process.</summary>
    public void EnforceProcess(int processId)
    {
        if (TryGetRules(out var apps))
        {
            EnforceOne(apps, processId, fromScan: false);
        }
    }

    /// <summary>Evaluates every running process (start-up, policy change, periodic sweep).</summary>
    public void EnforceAll(string reason)
    {
        var snapshot = _processes.Snapshot();
        var live = snapshot.Select(e => e.ProcessId).ToHashSet();
        _reported.RemoveWhere(r => !live.Contains(r.ProcessId));

        if (!TryGetRules(out var apps))
        {
            return;
        }

        var blocked = 0;
        foreach (var entry in snapshot)
        {
            if (EnforceOne(apps, entry.ProcessId, fromScan: true))
            {
                blocked++;
            }
        }

        LogScanned(_logger, reason, snapshot.Count, blocked);
    }

    private bool TryGetRules(out AppsSection apps)
    {
        apps = _store.Current.Apps;

        var pausedUntil = _pause.PausedUntil();
        if (pausedUntil != _reportedPause)
        {
            if (pausedUntil is { } until)
            {
                LogPaused(_logger, until);
            }
            else
            {
                LogResumed(_logger);
            }

            _reportedPause = pausedUntil;
        }

        return pausedUntil is null && apps.Blocked.Count > 0;
    }

    /// <returns>True if the process was blocked (or would have been, in dry run).</returns>
    private bool EnforceOne(AppsSection apps, int processId, bool fromScan)
    {
        if (processId == _ownProcessId)
        {
            return false;
        }

        try
        {
            var process = _processes.Inspect(processId);
            if (process is null)
            {
                // Scans meet many processes that cannot be opened (other sessions, PPL): only log new starts.
                if (!fromScan)
                {
                    LogNotInspectable(_logger, processId);
                }

                return false;
            }

            var decision = _evaluator.Evaluate(apps, process.Facts);
            switch (decision.Verdict)
            {
                case AppVerdict.Block:
                    Block(process, decision.Match!);
                    return true;

                case AppVerdict.Exempt when decision.Match is { } match && _reported.Add(Key(process)):
                    var exemptUser = UserName(process);
                    LogNotApplied(_logger, match.Rule.Label, process.Facts.ImagePath, processId, exemptUser, decision.Exemption);
                    return false;

                default:
                    return false;
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // One odd process must not stop enforcement for the rest.
            LogProcessError(_logger, ex, processId);
            return false;
        }
    }

    private void Block(InspectedProcess process, AppRuleMatch match)
    {
        var facts = process.Facts;
        var fallback = match.UsedFileNameFallback ? " (image file name; no version info)" : string.Empty;

        if (_options.DryRun)
        {
            if (_reported.Add(Key(process)))
            {
                var dryRunUser = UserName(process);
                LogWouldBlock(_logger, match.Rule.Label, match.RuleIndex, match.MatchedFields, fallback,
                    facts.ImagePath, facts.ProcessId, dryRunUser, facts.SessionId);
                _history.Add(new BlockRecord(_time.GetUtcNow(), match.Rule.Label, facts.ImagePath, dryRunUser, DryRun: true));
            }

            return;
        }

        // Find the children before the parent goes: they are matched by parent PID and start time.
        var descendants = FindDescendants(process);

        var result = _processes.Terminate(facts.ProcessId, process.StartTimeUtc, IsStillBlockable);
        switch (result.Outcome)
        {
            case TerminateOutcome.Terminated:
                var latencyMs = Math.Max(0, Math.Round((_time.GetUtcNow().UtcDateTime - process.StartTimeUtc).TotalMilliseconds));
                var user = UserName(process);
                LogBlocked(_logger, match.Rule.Label, match.RuleIndex, match.MatchedFields, fallback,
                    facts.ImagePath, facts.ProcessId, user, facts.SessionId, latencyMs);
                _history.Add(new BlockRecord(_time.GetUtcNow(), match.Rule.Label, facts.ImagePath, user, DryRun: false));
                break;
            case TerminateOutcome.Exited:
                LogAlreadyExited(_logger, facts.ImagePath, facts.ProcessId);
                return;
            case TerminateOutcome.Declined:
                LogDeclined(_logger, facts.ImagePath, facts.ProcessId);
                return;
            default:
                LogTerminateFailed(_logger, facts.ImagePath, facts.ProcessId, result.Win32Error);
                return;
        }

        foreach (var child in descendants)
        {
            var childResult = _processes.Terminate(child.ProcessId, child.StartTimeUtc, IsStillBlockable);
            if (childResult.Outcome == TerminateOutcome.Terminated)
            {
                LogChildClosed(_logger, child.Facts.ImagePath, child.ProcessId, match.Rule.Label);
            }
            else if (childResult.Outcome == TerminateOutcome.Failed)
            {
                LogTerminateFailed(_logger, child.Facts.ImagePath, child.ProcessId, childResult.Win32Error);
            }
        }
    }

    /// <summary>The safety re-check made on the process handle immediately before terminating it.</summary>
    private bool IsStillBlockable(ProcessFacts facts) =>
        facts.ProcessId != _ownProcessId
        && !_guard.IsProtected(facts)
        && EnforcementScope.Check(facts) == AppExemption.None;

    private List<InspectedProcess> FindDescendants(InspectedProcess root)
    {
        var snapshot = _processes.Snapshot();
        var found = new List<InspectedProcess>();
        var queue = new Queue<InspectedProcess>();
        queue.Enqueue(root);

        while (queue.TryDequeue(out var parent) && found.Count < MaxDescendants)
        {
            foreach (var entry in snapshot)
            {
                if (entry.ParentProcessId != parent.ProcessId || entry.ProcessId == parent.ProcessId)
                {
                    continue;
                }

                // A PID can be reused: a real child starts after its parent.
                var child = _processes.Inspect(entry.ProcessId);
                if (child is null || child.StartTimeUtc < parent.StartTimeUtc || found.Any(f => f.ProcessId == child.ProcessId))
                {
                    continue;
                }

                found.Add(child);
                queue.Enqueue(child);
            }
        }

        return found;
    }

    private static (int, DateTime) Key(InspectedProcess process) => (process.ProcessId, process.StartTimeUtc);

    private string UserName(InspectedProcess process)
    {
        if (process.User is not { } sid)
        {
            return "unknown";
        }

        if (!_userNames.TryGetValue(sid, out var name))
        {
            try
            {
                name = sid.Translate(typeof(NTAccount)).Value;
            }
            catch (Exception ex) when (ex is IdentityNotMappedException or SystemException)
            {
                name = sid.Value;
            }

            _userNames[sid] = name;
        }

        return name;
    }

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Blocked \"{Rule}\" (rule {RuleIndex}, matched {MatchedFields}{Fallback}): closed {ImagePath} pid {ProcessId} user {User} session {SessionId}, {LatencyMs} ms after it started")]
    private static partial void LogBlocked(ILogger logger, string rule, int ruleIndex, AppMatchFields matchedFields, string fallback,
        string imagePath, int processId, string user, int sessionId, double latencyMs);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Dry run: would block \"{Rule}\" (rule {RuleIndex}, matched {MatchedFields}{Fallback}): {ImagePath} pid {ProcessId} user {User} session {SessionId}")]
    private static partial void LogWouldBlock(ILogger logger, string rule, int ruleIndex, AppMatchFields matchedFields, string fallback,
        string imagePath, int processId, string user, int sessionId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Rule \"{Rule}\" matches {ImagePath} pid {ProcessId} user {User} but is not applied: {Exemption}")]
    private static partial void LogNotApplied(ILogger logger, string rule, string imagePath, int processId, string user, AppExemption exemption);

    [LoggerMessage(Level = LogLevel.Information, Message = "Also closed {ImagePath} pid {ProcessId}, a child of blocked \"{Rule}\"")]
    private static partial void LogChildClosed(ILogger logger, string imagePath, int processId, string rule);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{ImagePath} pid {ProcessId} exited before it could be closed")]
    private static partial void LogAlreadyExited(ILogger logger, string imagePath, int processId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Did not close {ImagePath} pid {ProcessId}: the final safety check found it protected or out of scope")]
    private static partial void LogDeclined(ILogger logger, string imagePath, int processId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not close {ImagePath} pid {ProcessId} (Win32 error {Win32Error})")]
    private static partial void LogTerminateFailed(ILogger logger, string imagePath, int processId, int win32Error);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Process {ProcessId} exited or cannot be inspected; nothing to do")]
    private static partial void LogNotInspectable(ILogger logger, int processId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Unexpected error while checking process {ProcessId}")]
    private static partial void LogProcessError(ILogger logger, Exception exception, int processId);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Scan ({Reason}): checked {ProcessCount} processes, blocked {BlockedCount}")]
    private static partial void LogScanned(ILogger logger, string reason, int processCount, int blockedCount);

    [LoggerMessage(Level = LogLevel.Warning, Message = "App blocking is paused until {PausedUntilUtc:u}")]
    private static partial void LogPaused(ILogger logger, DateTimeOffset pausedUntilUtc);

    [LoggerMessage(Level = LogLevel.Information, Message = "App blocking is active")]
    private static partial void LogResumed(ILogger logger);
}
