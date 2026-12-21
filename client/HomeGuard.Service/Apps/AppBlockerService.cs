using System.Threading.Channels;
using HomeGuard.Core.Policies;
using HomeGuard.Service.Configuration;
using HomeGuard.Service.Hosting;
using HomeGuard.Service.State;
using Microsoft.Extensions.Options;

namespace HomeGuard.Service.Apps;

/// <summary>
/// Drives the app blocker. Work arrives on one queue and is handled in order by one loop:
/// <list type="bullet">
/// <item>each process start reported by <see cref="IProcessStartSource"/>;</item>
/// <item>a full scan at start-up, after every policy change, after the start watcher recovers,
/// when enforcement is paused or resumed through the control channel, and every
/// <see cref="HomeGuardOptions.ProcessSweepIntervalSeconds"/> as a safety net.</item>
/// </list>
/// </summary>
internal sealed partial class AppBlockerService : CriticalBackgroundService
{
    private readonly AppEnforcer _enforcer;
    private readonly PolicyStore _store;
    private readonly PauseState _pause;
    private readonly IProcessStartSource _starts;
    private readonly HomeGuardOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<AppBlockerService> _logger;
    private readonly Channel<Request> _requests =
        Channel.CreateUnbounded<Request>(new UnboundedChannelOptions { SingleReader = true });

    private int _scanQueued;

    public AppBlockerService(
        AppEnforcer enforcer,
        PolicyStore store,
        PauseState pause,
        IProcessStartSource starts,
        IOptions<HomeGuardOptions> options,
        TimeProvider time,
        ILogger<AppBlockerService> logger)
        : base(logger)
    {
        _enforcer = enforcer;
        _store = store;
        _pause = pause;
        _starts = starts;
        _options = options.Value;
        _time = time;
        _logger = logger;
    }

    protected override async Task RunAsync(CancellationToken stoppingToken)
    {
        _store.PolicyChanged += OnPolicyChanged;
        _pause.Changed += OnPauseChanged;
        try
        {
            RequestScan("start-up");
            LogStarted(_logger, _options.DryRun, _store.Current.Apps.Blocked.Count);

            var tasks = new[]
            {
                ProcessRequestsAsync(stoppingToken),
                _starts.RunAsync(pid => _requests.Writer.TryWrite(new Request(pid, null)), () => RequestScan("watcher reconnected"), stoppingToken),
                SweepAsync(stoppingToken),
            };

            // All three run until shutdown; if one ends early with an error, surface it.
            var first = await Task.WhenAny(tasks).ConfigureAwait(false);
            await first.ConfigureAwait(false);
        }
        finally
        {
            _store.PolicyChanged -= OnPolicyChanged;
            _pause.Changed -= OnPauseChanged;
        }
    }

    private async Task ProcessRequestsAsync(CancellationToken stoppingToken)
    {
        await foreach (var request in _requests.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
        {
            if (request.ScanReason is { } reason)
            {
                Volatile.Write(ref _scanQueued, 0);
                _enforcer.EnforceAll(reason);
            }
            else
            {
                _enforcer.EnforceProcess(request.ProcessId);
            }
        }
    }

    private async Task SweepAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(_options.ProcessSweepIntervalSeconds), _time);
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            RequestScan("sweep");
        }
    }

    private void OnPolicyChanged(object? sender, PolicyChangedEventArgs e) => RequestScan("policy changed");

    private void OnPauseChanged(object? sender, EventArgs e) => RequestScan("pause changed");

    /// <summary>Queues a full scan unless one is already waiting.</summary>
    private void RequestScan(string reason)
    {
        if (Interlocked.Exchange(ref _scanQueued, 1) == 0)
        {
            _requests.Writer.TryWrite(new Request(0, reason));
        }
    }

    private readonly record struct Request(int ProcessId, string? ScanReason);

    [LoggerMessage(Level = LogLevel.Information, Message = "App blocker started (dry run: {DryRun}, {RuleCount} rule(s))")]
    private static partial void LogStarted(ILogger logger, bool dryRun, int ruleCount);
}
