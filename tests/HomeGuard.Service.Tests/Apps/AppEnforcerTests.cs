using HomeGuard.Core.Apps;
using HomeGuard.Core.Policies;
using HomeGuard.Core.Safety;
using HomeGuard.Core.State;
using HomeGuard.Service.Apps;
using HomeGuard.Service.Configuration;
using HomeGuard.Service.State;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;

namespace HomeGuard.Service.Tests.Apps;

public sealed class AppEnforcerTests : IDisposable
{
    private const string Game = @"C:\Games\examplegame.exe";
    private const string Notes = @"C:\Tools\notes.exe";

    private readonly TempDirectory _dir = new();
    private readonly FakeProcessSystem _processes = new();
    private readonly FakeExecutableInspector _inspector = new();
    private readonly TestLogger<AppEnforcer> _log = new();
    private readonly BlockHistory _history = new();
    private readonly PolicyStore _store;
    private readonly HomeGuardOptions _options;

    public AppEnforcerTests()
    {
        _store = new PolicyStore(_dir.Path);
        _options = new HomeGuardOptions { DataDirectory = _dir.Path };
        _inspector.OriginalFileNames[Game] = "ExampleGame.exe";
        _inspector.OriginalFileNames[Notes] = "notes.exe";
        SetRules(new AppRule { Label = "Example Game", Match = new AppMatch { OriginalFileName = "examplegame.exe" } });
    }

    public void Dispose() => _dir.Dispose();

    private void SetRules(params AppRule[] rules)
    {
        var policy = Policy.Empty with
        {
            PolicyVersion = 1,
            Apps = new AppsSection { Blocked = rules },
        };
        File.WriteAllText(_store.PolicyFilePath, PolicyLoader.Serialize(policy));
        _store.Initialize().Errors.ShouldBeEmpty();
    }

    private AppEnforcer CreateEnforcer(TimeProvider? time = null)
    {
        var guard = new ProtectedProcessGuard(new ProtectedPaths(@"C:\Windows", [], @"C:\Program Files\HomeGuard"));
        time ??= TimeProvider.System;
        var options = Options.Create(_options);
        return new AppEnforcer(
            _store,
            _processes,
            new AppBlockEvaluator(guard, _inspector),
            guard,
            new PauseState(options, time, NullLogger<PauseState>.Instance),
            _history,
            options,
            time,
            _log);
    }

    [Fact]
    public void A_blocked_process_of_the_child_is_terminated_and_logged()
    {
        _processes.Add(100, Game);

        CreateEnforcer().EnforceProcess(100);

        _processes.Terminated.ShouldBe([100]);
        var line = _log.Messages(LogLevel.Information).ShouldHaveSingleItem();
        line.ShouldContain("Blocked \"Example Game\"");
        line.ShouldContain("OriginalFileName");
        line.ShouldContain(Game);
        line.ShouldContain("pid 100");

        var record = _history.Recent().ShouldHaveSingleItem();
        record.Rule.ShouldBe("Example Game");
        record.ImagePath.ShouldBe(Game);
        record.DryRun.ShouldBeFalse();
    }

    [Fact]
    public void An_allowed_process_is_left_alone()
    {
        _processes.Add(100, Notes);

        CreateEnforcer().EnforceProcess(100);

        _processes.Terminated.ShouldBeEmpty();
        _processes.TerminateCalls.ShouldBe(0);
    }

    [Fact]
    public void Dry_run_logs_but_never_terminates_and_does_not_repeat_itself()
    {
        _options.DryRun = true;
        _processes.Add(100, Game);
        var enforcer = CreateEnforcer();

        enforcer.EnforceProcess(100);
        enforcer.EnforceAll("sweep");
        enforcer.EnforceAll("sweep");

        _processes.TerminateCalls.ShouldBe(0);
        _log.Messages(LogLevel.Information).ShouldHaveSingleItem().ShouldContain("Dry run: would block \"Example Game\"");
        _history.Recent().ShouldHaveSingleItem().DryRun.ShouldBeTrue();
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void An_admin_or_elevated_process_is_not_terminated_and_the_exemption_is_logged_once(bool elevated, bool admin)
    {
        _processes.Add(100, Game, elevated: elevated, admin: admin);
        var enforcer = CreateEnforcer();

        enforcer.EnforceProcess(100);
        enforcer.EnforceAll("sweep");

        _processes.TerminateCalls.ShouldBe(0);
        _log.Messages(LogLevel.Information).ShouldHaveSingleItem().ShouldContain("is not applied");
    }

    [Fact]
    public void The_scope_is_rechecked_on_the_handle_immediately_before_killing()
    {
        _processes.Add(100, Game);
        _processes.FactsAtKill = facts => facts with { IsElevated = true };

        CreateEnforcer().EnforceProcess(100);

        _processes.TerminateCalls.ShouldBe(1);
        _processes.Terminated.ShouldBeEmpty();
        _log.Messages(LogLevel.Warning).ShouldHaveSingleItem().ShouldContain("final safety check");
    }

    [Fact]
    public void The_protected_list_is_rechecked_immediately_before_killing()
    {
        _processes.Add(100, Game);
        _processes.FactsAtKill = facts => facts with { ImagePath = @"C:\Windows\explorer.exe" };

        CreateEnforcer().EnforceProcess(100);

        _processes.Terminated.ShouldBeEmpty();
    }

    [Fact]
    public void A_protected_process_is_never_terminated_even_by_a_matching_rule()
    {
        _inspector.OriginalFileNames[@"C:\Windows\System32\notepad.exe"] = "NOTEPAD.EXE.MUI";
        _inspector.OriginalFileNames[@"C:\Windows\explorer.exe"] = "EXPLORER.EXE.MUI";
        SetRules(new AppRule { Label = "Notepad", Match = new AppMatch { OriginalFileName = "notepad.exe" } });
        _processes.Add(100, @"C:\Windows\explorer.exe");
        _processes.Add(101, @"C:\Windows\System32\notepad.exe");

        CreateEnforcer().EnforceAll("start-up");

        _processes.Terminated.ShouldBe([101]);
    }

    [Fact]
    public void Children_are_closed_too_but_protected_and_admin_children_are_spared()
    {
        _processes.Add(100, Game);
        _processes.Add(101, @"C:\Games\helper.exe", parentId: 100);
        _processes.Add(102, @"C:\Games\grandchild.exe", parentId: 101);
        _processes.Add(103, @"C:\Windows\System32\conhost.exe", parentId: 100);
        _processes.Add(104, @"C:\Games\elevated-helper.exe", parentId: 100, elevated: true);
        _processes.Add(105, @"C:\Tools\unrelated.exe", parentId: 1);

        CreateEnforcer().EnforceProcess(100);

        _processes.Terminated.ShouldBe([100, 101, 102], ignoreOrder: true);
        _processes.IsRunning(103).ShouldBeTrue();
        _processes.IsRunning(104).ShouldBeTrue();
        _processes.IsRunning(105).ShouldBeTrue();
    }

    [Fact]
    public void A_process_older_than_its_parent_is_not_its_child()
    {
        // PID 100 was reused: process 50 was started by an earlier process that also had PID 100.
        _processes.Add(100, Game);
        _processes.Add(50, @"C:\Tools\older.exe", parentId: 100);

        CreateEnforcer().EnforceProcess(100);

        _processes.Terminated.ShouldBe([100]);
    }

    [Fact]
    public void A_startup_scan_closes_apps_that_were_already_running()
    {
        _processes.Add(100, Notes);
        _processes.Add(200, Game, startedSecondsAgo: 3600);
        _processes.Add(300, @"C:\Users\kid\Downloads\notgame.exe");
        _inspector.OriginalFileNames[@"C:\Users\kid\Downloads\notgame.exe"] = "examplegame.exe";

        CreateEnforcer().EnforceAll("start-up");

        _processes.Terminated.ShouldBe([200, 300], ignoreOrder: true);
    }

    [Fact]
    public void Paused_enforcement_closes_nothing_until_the_pause_ends()
    {
        var time = new ManualTime(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));
        ServiceStateFile.Write(Path.Combine(_dir.Path, ServiceStateFile.FileName), new ServiceState { PausedUntilUtc = time.GetUtcNow().AddMinutes(30) });
        _processes.Add(100, Game);
        var enforcer = CreateEnforcer(time);

        enforcer.EnforceAll("sweep");
        _processes.Terminated.ShouldBeEmpty();
        _log.Messages(LogLevel.Warning).ShouldHaveSingleItem().ShouldContain("paused until");

        time.Now = time.Now.AddMinutes(31);
        enforcer.EnforceAll("sweep");
        _processes.Terminated.ShouldBe([100]);
        _log.Messages(LogLevel.Information).ShouldContain("App blocking is active");
    }

    [Fact]
    public void A_process_that_exits_before_inspection_is_ignored()
    {
        CreateEnforcer().EnforceProcess(12345);

        _processes.TerminateCalls.ShouldBe(0);
        _log.Entries.ShouldAllBe(e => e.Level <= LogLevel.Debug);
    }

    [Fact]
    public void A_refused_termination_is_reported_as_a_warning()
    {
        _processes.Add(100, Game);
        _processes.FailWithError = 5;

        CreateEnforcer().EnforceProcess(100);

        _log.Messages(LogLevel.Warning).ShouldHaveSingleItem().ShouldContain("Win32 error 5");
    }

    [Fact]
    public void An_empty_policy_does_not_inspect_anything()
    {
        SetRules();
        _processes.Add(100, Game);

        CreateEnforcer().EnforceAll("sweep");

        _processes.TerminateCalls.ShouldBe(0);
    }

    [Fact]
    public void The_service_never_terminates_itself()
    {
        _processes.Add(Environment.ProcessId, Game);

        CreateEnforcer().EnforceAll("sweep");

        _processes.TerminateCalls.ShouldBe(0);
    }

    [Fact]
    public void A_policy_change_is_picked_up_without_restarting()
    {
        SetRules();
        _processes.Add(100, Game);
        var enforcer = CreateEnforcer();
        enforcer.EnforceAll("start-up");

        SetRules(new AppRule { Label = "Example Game", Match = new AppMatch { OriginalFileName = "examplegame.exe" } });
        enforcer.EnforceAll("policy changed");

        _processes.Terminated.ShouldBe([100]);
    }

    private sealed class ManualTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
