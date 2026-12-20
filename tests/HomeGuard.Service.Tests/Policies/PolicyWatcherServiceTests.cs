using HomeGuard.Core.Policies;
using HomeGuard.Service.Configuration;
using HomeGuard.Service.Policies;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;

namespace HomeGuard.Service.Tests.Policies;

/// <summary>
/// Exercises the real FileSystemWatcher against a temp folder. No admin rights needed.
/// </summary>
public sealed class PolicyWatcherServiceTests : IAsyncLifetime
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly TempDirectory _dir = new();
    private readonly PolicyStore _store;
    private readonly PolicyWatcherService _service;
    private readonly List<long> _applied = [];
    private readonly SemaphoreSlim _changed = new(0);

    public PolicyWatcherServiceTests()
    {
        _store = new PolicyStore(_dir.Path);
        _store.PolicyChanged += (_, e) =>
        {
            lock (_applied)
            {
                _applied.Add(e.Policy.PolicyVersion);
            }

            _changed.Release();
        };

        var options = new HomeGuardOptions
        {
            DataDirectory = _dir.Path,
            PolicyReloadDebounceMilliseconds = 50,
            PolicyRecheckIntervalSeconds = 3600,
        };
        _service = new PolicyWatcherService(_store, Options.Create(options), TimeProvider.System, NullLogger<PolicyWatcherService>.Instance);
    }

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await _service.StopAsync(CancellationToken.None);
        _service.Dispose();
        _changed.Dispose();
        _dir.Dispose();
    }

    private static string PolicyJson(long version) =>
        $$"""{ "schemaVersion": 1, "policyVersion": {{version}}, "updatedAtUtc": "2026-12-19T10:00:00Z", "apps": { "blocked": [] }, "web": { "blockedDomains": [] } }""";

    private void WritePolicy(string json) => File.WriteAllText(_store.PolicyFilePath, json);

    private async Task StartAsync()
    {
        await _service.StartAsync(TestContext.Current.CancellationToken);
        // Give the background loop a moment to create the watcher.
        await Task.Delay(200, TestContext.Current.CancellationToken);
    }

    private async Task WaitForChangeAsync() =>
        (await _changed.WaitAsync(Timeout, TestContext.Current.CancellationToken)).ShouldBeTrue("PolicyChanged was not raised in time.");

    [Fact]
    public async Task Policy_is_loaded_during_start_before_any_enforcer_runs()
    {
        WritePolicy(PolicyJson(3));

        await _service.StartAsync(TestContext.Current.CancellationToken);

        _store.Current.PolicyVersion.ShouldBe(3);
        _store.CurrentSource.ShouldBe(PolicySource.PolicyFile);
    }

    [Fact]
    public async Task Editing_the_policy_file_reloads_it()
    {
        WritePolicy(PolicyJson(3));
        await StartAsync();
        await WaitForChangeAsync();

        WritePolicy(PolicyJson(4));

        await WaitForChangeAsync();
        _store.Current.PolicyVersion.ShouldBe(4);
    }

    [Fact]
    public async Task Saving_by_rename_is_detected()
    {
        WritePolicy(PolicyJson(3));
        await StartAsync();
        await WaitForChangeAsync();

        var temp = Path.Combine(_dir.Path, "policy.json.tmp");
        File.WriteAllText(temp, PolicyJson(5));
        File.Move(temp, _store.PolicyFilePath, overwrite: true);

        await WaitForChangeAsync();
        _store.Current.PolicyVersion.ShouldBe(5);
    }

    [Fact]
    public async Task A_broken_edit_keeps_the_previous_policy()
    {
        WritePolicy(PolicyJson(3));
        await StartAsync();
        await WaitForChangeAsync();

        WritePolicy("{ broken");
        await WaitUntilAsync(() => _store.LastErrors.Count > 0);

        _store.Current.PolicyVersion.ShouldBe(3);

        WritePolicy(PolicyJson(4));
        await WaitForChangeAsync();
        _store.Current.PolicyVersion.ShouldBe(4);
        _store.LastErrors.ShouldBeEmpty();
    }

    [Fact]
    public async Task Deleting_the_policy_file_keeps_the_policy_in_force()
    {
        WritePolicy(PolicyJson(3));
        await StartAsync();
        await WaitForChangeAsync();

        File.Delete(_store.PolicyFilePath);
        await WaitUntilAsync(() => _store.LastErrors.Count > 0);

        _store.Current.PolicyVersion.ShouldBe(3);
    }

    [Fact]
    public async Task A_burst_of_writes_is_applied_once_with_the_final_content()
    {
        WritePolicy(PolicyJson(3));
        await StartAsync();
        await WaitForChangeAsync();

        for (var v = 10; v <= 15; v++)
        {
            WritePolicy(PolicyJson(v));
        }

        await WaitForChangeAsync();
        await Task.Delay(500, TestContext.Current.CancellationToken);
        _store.Current.PolicyVersion.ShouldBe(15);
        lock (_applied)
        {
            _applied.Count.ShouldBeLessThanOrEqualTo(3, $"Applied versions: {string.Join(", ", _applied)}");
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("Condition not met in time.");
            }

            await Task.Delay(25, TestContext.Current.CancellationToken);
        }
    }
}
