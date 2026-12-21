using System.Threading.Channels;
using HomeGuard.Core.Policies;
using HomeGuard.Service.Configuration;
using HomeGuard.Service.Hosting;
using Microsoft.Extensions.Options;

namespace HomeGuard.Service.Policies;

/// <summary>
/// Loads the policy at start-up and reloads it when policy.json changes.
/// <para>
/// It loads the policy in <see cref="StartAsync"/>. Hosted services start one after another in
/// registration order, so registering this one first means the policy is in force before any
/// enforcer starts: there is no unprotected window after boot.
/// </para>
/// <para>
/// Changes are detected by a <see cref="FileSystemWatcher"/> (debounced, because editors write in
/// several steps) plus a periodic re-read as a backstop for missed notifications. Enforcers react
/// through <see cref="PolicyStore.PolicyChanged"/>.
/// </para>
/// </summary>
internal sealed partial class PolicyWatcherService : CriticalBackgroundService
{
    private readonly PolicyStore _store;
    private readonly HomeGuardOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<PolicyWatcherService> _logger;
    private readonly Lock _reloadLock = new();
    private readonly Channel<bool> _signals =
        Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });

    private FileSystemWatcher? _watcher;
    private volatile bool _watcherFaulted;
    private string? _lastReportedProblem;

    public PolicyWatcherService(
        PolicyStore store, IOptions<HomeGuardOptions> options, TimeProvider time, ILogger<PolicyWatcherService> logger)
        : base(logger)
    {
        _store = store;
        _options = options.Value;
        _time = time;
        _logger = logger;
    }

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        lock (_reloadLock)
        {
            Report(_store.Initialize(), initial: true);
        }

        return base.StartAsync(cancellationToken);
    }

    /// <summary>Re-reads policy.json now (<c>homeguard reload</c>) and logs the outcome like any other reload.</summary>
    public PolicyUpdateResult ReloadNow()
    {
        lock (_reloadLock)
        {
            var result = _store.Reload();
            Report(result, initial: false);
            return result;
        }
    }

    public override void Dispose()
    {
        _watcher?.Dispose();
        base.Dispose();
    }

    protected override async Task RunAsync(CancellationToken stoppingToken)
    {
        _watcher = CreateWatcher();
        var recheck = RecheckLoopAsync(stoppingToken);
        var debounce = TimeSpan.FromMilliseconds(_options.PolicyReloadDebounceMilliseconds);

        while (await _signals.Reader.WaitToReadAsync(stoppingToken).ConfigureAwait(false))
        {
            // Debounce: keep waiting while notifications keep arriving.
            do
            {
                _signals.Reader.TryRead(out _);
                await Task.Delay(debounce, _time, stoppingToken).ConfigureAwait(false);
            }
            while (_signals.Reader.TryPeek(out _));

            if (_watcherFaulted)
            {
                RecreateWatcher();
            }

            ReloadNow();
        }

        await recheck.ConfigureAwait(false);
    }

    private async Task RecheckLoopAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(_options.PolicyRecheckIntervalSeconds), _time);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                Signal();
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }

    private void Signal() => _signals.Writer.TryWrite(true);

    private FileSystemWatcher CreateWatcher()
    {
        // Watch the folder, not the file: editors often save by writing a temp file and renaming it.
        var watcher = new FileSystemWatcher(_options.DataDirectory)
        {
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime,
            IncludeSubdirectories = false,
        };
        watcher.Changed += OnFileEvent;
        watcher.Created += OnFileEvent;
        watcher.Deleted += OnFileEvent;
        watcher.Renamed += OnFileEvent;
        watcher.Error += OnWatcherError;
        watcher.EnableRaisingEvents = true;
        return watcher;
    }

    private void RecreateWatcher()
    {
        _watcherFaulted = false;
        try
        {
            _watcher?.Dispose();
            _watcher = CreateWatcher();
            LogWatcherRecreated(_logger);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
        {
            // The periodic re-read still covers changes; try again on the next signal.
            _watcherFaulted = true;
            LogWatcherRecreateFailed(_logger, ex);
        }
    }

    private void OnFileEvent(object sender, FileSystemEventArgs e)
    {
        if (IsPolicyFile(e.Name) || (e is RenamedEventArgs renamed && IsPolicyFile(renamed.OldName)))
        {
            Signal();
        }
    }

    private void OnWatcherError(object sender, ErrorEventArgs e)
    {
        LogWatcherError(_logger, e.GetException());
        _watcherFaulted = true;
        Signal();
    }

    private static bool IsPolicyFile(string? name) =>
        string.Equals(name, PolicyStore.PolicyFileName, StringComparison.OrdinalIgnoreCase);

    private void Report(PolicyUpdateResult result, bool initial)
    {
        foreach (var warning in result.Warnings)
        {
            LogStoreWarning(_logger, warning);
        }

        if (result.Changed || initial)
        {
            var policy = result.Policy;
            LogApplied(_logger, policy.PolicyVersion, result.Source, policy.Apps.Blocked.Count, policy.Web.BlockedDomains.Count);
        }

        if (result.Errors.Count > 0)
        {
            // The periodic re-read would otherwise log the same problem every minute.
            var problem = string.Join(Environment.NewLine, result.Errors);
            if (problem != _lastReportedProblem)
            {
                _lastReportedProblem = problem;
                LogRejected(_logger, _store.PolicyFilePath, _store.Current.PolicyVersion, problem);
            }
        }
        else if (_lastReportedProblem is not null)
        {
            _lastReportedProblem = null;
            LogProblemResolved(_logger, _store.PolicyFilePath);
        }
    }

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Policy version {PolicyVersion} in force (source: {Source}; {AppRuleCount} app rules, {DomainRuleCount} domain rules)")]
    private static partial void LogApplied(ILogger logger, long policyVersion, PolicySource source, int appRuleCount, int domainRuleCount);

    [LoggerMessage(Level = LogLevel.Error,
        Message = "Rejected {PolicyFile}; keeping policy version {CurrentVersion}. Problems:\n{Problems}")]
    private static partial void LogRejected(ILogger logger, string policyFile, long currentVersion, string problems);

    [LoggerMessage(Level = LogLevel.Information, Message = "{PolicyFile} is valid again")]
    private static partial void LogProblemResolved(ILogger logger, string policyFile);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Warning}")]
    private static partial void LogStoreWarning(ILogger logger, string warning);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Policy file watcher failed; recreating it")]
    private static partial void LogWatcherError(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "Policy file watcher recreated")]
    private static partial void LogWatcherRecreated(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not recreate the policy file watcher; relying on the periodic re-read")]
    private static partial void LogWatcherRecreateFailed(ILogger logger, Exception exception);
}
