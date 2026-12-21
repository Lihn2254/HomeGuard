using System.Threading.Channels;
using HomeGuard.Core.Policies;
using HomeGuard.Core.Web;
using HomeGuard.Service.Configuration;
using HomeGuard.Service.Hosting;
using HomeGuard.Service.State;
using Microsoft.Extensions.Options;

namespace HomeGuard.Service.Web;

/// <summary>
/// Keeps HomeGuard's managed section of the hosts file equal to the policy. Checks at start-up,
/// after every policy change, when enforcement is paused or resumed through the control channel,
/// whenever the hosts file changes (FileSystemWatcher) and every
/// <see cref="HomeGuardOptions.HostsCheckIntervalSeconds"/>. A check rewrites the file only when the
/// section differs, then flushes the DNS cache. While enforcement is paused the section is kept
/// but emptied.
/// </summary>
internal sealed partial class HostsGuardService : CriticalBackgroundService
{
    private static readonly TimeSpan s_debounce = TimeSpan.FromMilliseconds(300);

    private readonly PolicyStore _store;
    private readonly PauseState _pause;
    private readonly HostsFileWriter _writer;
    private readonly IDnsCache _dns;
    private readonly HomeGuardOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<HostsGuardService> _logger;
    private readonly Channel<string> _signals =
        Channel.CreateBounded<string>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });

    private FileSystemWatcher? _watcher;
    private volatile bool _watcherFaulted;

    // What the file looked like the last time it was correct, and for which entries: a later
    // difference with the same entries means someone else edited the section.
    private byte[]? _lastGood;
    private IReadOnlyList<string>? _lastEntries;
    private byte[]? _lastDryRun;
    private string? _lastError;

    public HostsGuardService(
        PolicyStore store,
        PauseState pause,
        HostsFileWriter writer,
        IDnsCache dns,
        IOptions<HomeGuardOptions> options,
        TimeProvider time,
        ILogger<HostsGuardService> logger)
        : base(logger)
    {
        _store = store;
        _pause = pause;
        _writer = writer;
        _dns = dns;
        _options = options.Value;
        _time = time;
        _logger = logger;
    }

    public override void Dispose()
    {
        _watcher?.Dispose();
        base.Dispose();
    }

    protected override async Task RunAsync(CancellationToken stoppingToken)
    {
        _store.PolicyChanged += OnPolicyChanged;
        _pause.Changed += OnPauseChanged;
        try
        {
            _watcher = CreateWatcher();
            Signal("start-up");
            var periodic = PeriodicCheckAsync(stoppingToken);

            while (await _signals.Reader.WaitToReadAsync(stoppingToken).ConfigureAwait(false))
            {
                // Debounce: editors and our own write produce several notifications.
                await Task.Delay(s_debounce, _time, stoppingToken).ConfigureAwait(false);
                _signals.Reader.TryRead(out var reason);

                if (_watcherFaulted)
                {
                    _watcher?.Dispose();
                    _watcher = CreateWatcher();
                }

                await CheckAsync(reason ?? "check", stoppingToken).ConfigureAwait(false);

                if (periodic.IsFaulted)
                {
                    await periodic.ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _store.PolicyChanged -= OnPolicyChanged;
            _pause.Changed -= OnPauseChanged;
        }
    }

    /// <summary>Brings the file in line with the policy. Never throws for I/O problems: they are logged and retried at the next check.</summary>
    internal async Task CheckAsync(string reason, CancellationToken cancellationToken)
    {
        var path = _options.HostsFilePath;
        var paused = _pause.PausedUntil() is not null;
        var entries = paused ? [] : HostsSectionRenderer.RenderLines(_store.Current.Web);

        byte[] current;
        try
        {
            current = HostsFileWriter.Read(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ReportError(ex, path);
            return;
        }

        var merged = HostsFileMerger.Merge(current, entries);
        if (merged.AsSpan().SequenceEqual(current))
        {
            Remember(merged, entries);
            return;
        }

        var altered = _lastGood is not null
            && _lastEntries is not null
            && _lastEntries.SequenceEqual(entries, StringComparer.Ordinal)
            && !current.AsSpan().SequenceEqual(_lastGood);

        if (_options.DryRun)
        {
            if (_lastDryRun is null || !_lastDryRun.AsSpan().SequenceEqual(merged))
            {
                LogWouldUpdate(_logger, path, entries.Count / 2, reason);
                _lastDryRun = merged;
            }

            return;
        }

        if (altered)
        {
            LogAltered(_logger, path);
        }

        if (!await _writer.WriteAsync(path, merged, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        _dns.Flush();
        Remember(merged, entries);
        if (paused)
        {
            LogPausedSection(_logger, path);
        }
        else
        {
            LogUpdated(_logger, path, entries.Count / 2, reason);
        }
    }

    private void Remember(byte[] content, IReadOnlyList<string> entries)
    {
        _lastGood = content;
        _lastEntries = entries;
        if (_lastError is not null)
        {
            _lastError = null;
            LogRecovered(_logger, _options.HostsFilePath);
        }
    }

    private void ReportError(Exception ex, string path)
    {
        if (_lastError != ex.Message)
        {
            _lastError = ex.Message;
            LogReadFailed(_logger, ex, path);
        }
    }

    private async Task PeriodicCheckAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(_options.HostsCheckIntervalSeconds), _time);
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            Signal("periodic check");
        }
    }

    private void OnPolicyChanged(object? sender, PolicyChangedEventArgs e) => Signal("policy changed");

    private void OnPauseChanged(object? sender, EventArgs e) => Signal("pause changed");

    private void Signal(string reason) => _signals.Writer.TryWrite(reason);

    private FileSystemWatcher? CreateWatcher()
    {
        _watcherFaulted = false;
        var directory = Path.GetDirectoryName(_options.HostsFilePath);
        if (directory is null || !Directory.Exists(directory))
        {
            LogNoWatcher(_logger, directory ?? _options.HostsFilePath);
            return null;
        }

        var watcher = new FileSystemWatcher(directory, Path.GetFileName(_options.HostsFilePath))
        {
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.Attributes,
        };
        watcher.Changed += (_, _) => Signal("hosts file changed");
        watcher.Created += (_, _) => Signal("hosts file changed");
        watcher.Deleted += (_, _) => Signal("hosts file deleted");
        watcher.Renamed += (_, _) => Signal("hosts file renamed");
        watcher.Error += (_, e) =>
        {
            _watcherFaulted = true;
            LogWatcherError(_logger, e.GetException());
            Signal("watcher error");
        };
        watcher.EnableRaisingEvents = true;
        return watcher;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Hosts file {Path} updated: {NameCount} name(s) blocked ({Reason}); DNS cache flushed")]
    private static partial void LogUpdated(ILogger logger, string path, int nameCount, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "HomeGuard section of {Path} emptied while enforcement is paused")]
    private static partial void LogPausedSection(ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Information, Message = "Dry run: would update {Path} to block {NameCount} name(s) ({Reason})")]
    private static partial void LogWouldUpdate(ILogger logger, string path, int nameCount, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The HomeGuard section of {Path} was altered; restoring it")]
    private static partial void LogAltered(ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Error, Message = "Cannot read {Path}; will try again at the next check")]
    private static partial void LogReadFailed(ILogger logger, Exception exception, string path);

    [LoggerMessage(Level = LogLevel.Information, Message = "{Path} is readable again")]
    private static partial void LogRecovered(ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Folder {Directory} does not exist; relying on the periodic check only")]
    private static partial void LogNoWatcher(ILogger logger, string directory);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Hosts folder watcher failed; it will be recreated")]
    private static partial void LogWatcherError(ILogger logger, Exception exception);
}
