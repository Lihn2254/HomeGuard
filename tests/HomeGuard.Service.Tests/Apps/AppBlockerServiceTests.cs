using HomeGuard.Core.Apps;
using HomeGuard.Core.Policies;
using HomeGuard.Core.Safety;
using HomeGuard.Core.State;
using HomeGuard.Service.Apps;
using HomeGuard.Service.Configuration;
using HomeGuard.Service.State;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;

namespace HomeGuard.Service.Tests.Apps;

/// <summary>The service loop with fake processes: starts, start-up scan and policy changes.</summary>
public sealed class AppBlockerServiceTests : IAsyncLifetime
{
    private const string Game = @"C:\Games\examplegame.exe";

    private readonly TempDirectory _dir = new();
    private readonly FakeProcessSystem _processes = new();
    private readonly FakeExecutableInspector _inspector = new();
    private readonly FakeProcessStartSource _starts = new();
    private readonly PolicyStore _store;
    private readonly PauseState _pause;
    private readonly AppBlockerService _service;

    public AppBlockerServiceTests()
    {
        _inspector.OriginalFileNames[Game] = "examplegame.exe";
        _store = new PolicyStore(_dir.Path);
        _store.Initialize();

        var options = Options.Create(new HomeGuardOptions { DataDirectory = _dir.Path, ProcessSweepIntervalSeconds = 600 });
        var pause = _pause = new PauseState(options, TimeProvider.System, NullLogger<PauseState>.Instance);
        var guard = new ProtectedProcessGuard(new ProtectedPaths(@"C:\Windows", [], @"C:\Program Files\HomeGuard"));
        var enforcer = new AppEnforcer(
            _store,
            _processes,
            new AppBlockEvaluator(guard, _inspector),
            guard,
            pause,
            new BlockHistory(),
            options,
            TimeProvider.System,
            NullLogger<AppEnforcer>.Instance);
        _service = new AppBlockerService(enforcer, _store, pause, _starts, options, TimeProvider.System, NullLogger<AppBlockerService>.Instance);
    }

    public async ValueTask InitializeAsync()
    {
        await _service.StartAsync(TestContext.Current.CancellationToken);
        await _starts.Running.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await _service.StopAsync(CancellationToken.None);
        _service.Dispose();
        _dir.Dispose();
    }

    private void SavePolicy(long version, bool blockGame)
    {
        AppRule[] rules = blockGame
            ? [new AppRule { Label = "Example Game", Match = new AppMatch { OriginalFileName = "examplegame.exe" } }]
            : [];
        var policy = Policy.Empty with { PolicyVersion = version, Apps = new AppsSection { Blocked = rules } };
        File.WriteAllText(_store.PolicyFilePath, PolicyLoader.Serialize(policy));
        _store.Reload().Errors.ShouldBeEmpty();
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition())
        {
            DateTime.UtcNow.ShouldBeLessThan(deadline, "Condition not met in time.");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task A_reported_start_is_blocked()
    {
        SavePolicy(1, blockGame: true);
        await Task.Delay(100, TestContext.Current.CancellationToken);

        _processes.Add(100, Game);
        _starts.Start(100);

        await WaitUntilAsync(() => _processes.Terminated.Contains(100));
    }

    [Fact]
    public async Task A_running_app_is_closed_when_a_rule_for_it_is_added()
    {
        _processes.Add(100, Game);
        SavePolicy(1, blockGame: false);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        _processes.IsRunning(100).ShouldBeTrue();

        SavePolicy(2, blockGame: true);

        await WaitUntilAsync(() => _processes.Terminated.Contains(100));
    }

    [Fact]
    public async Task Resuming_through_the_control_channel_closes_running_blocked_apps_at_once()
    {
        var statePath = _dir.File(ServiceStateFile.FileName);
        ServiceStateFile.Write(statePath, new ServiceState { PausedUntilUtc = DateTimeOffset.UtcNow.AddHours(1) });
        SavePolicy(1, blockGame: true);
        _processes.Add(100, Game);
        await Task.Delay(300, TestContext.Current.CancellationToken);
        _processes.IsRunning(100).ShouldBeTrue();

        // The sweep interval is 10 minutes: only the pause signal can trigger this scan.
        File.Delete(statePath);
        _pause.NotifyChanged();

        await WaitUntilAsync(() => _processes.Terminated.Contains(100));
    }
}