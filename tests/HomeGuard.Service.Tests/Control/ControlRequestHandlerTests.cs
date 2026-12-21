using HomeGuard.Core.Control;
using HomeGuard.Core.Policies;
using HomeGuard.Core.State;
using HomeGuard.Service.Apps;
using HomeGuard.Service.Configuration;
using HomeGuard.Service.Control;
using HomeGuard.Service.Policies;
using HomeGuard.Service.State;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;

namespace HomeGuard.Service.Tests.Control;

public sealed class ControlRequestHandlerTests : IDisposable
{
    private const string Admin = @"VM\hgadmin (pid 77)";

    private readonly ControlFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    private ControlRequestHandler Handler => _fixture.Handler;

    [Fact]
    public void Status_reports_the_policy_in_force_and_the_counts()
    {
        _fixture.SavePolicy(30, "example.com", "example.net");
        _fixture.Store.Initialize();
        _fixture.History.Add(new BlockRecord(ControlFixture.Now, "Example Game", @"C:\Games\game.exe", @"VM\kid", DryRun: false));

        var response = Handler.Handle(new ControlRequest("status"), Admin);

        response.Ok.ShouldBeTrue();
        var status = response.Status.ShouldNotBeNull();
        status.PolicyVersion.ShouldBe(30);
        status.PolicySource.ShouldBe(PolicySource.PolicyFile);
        status.PolicyLoadedAtUtc.ShouldBe(ControlFixture.Now);
        status.PolicyErrors.ShouldBeEmpty();
        status.PausedUntilUtc.ShouldBeNull();
        status.AppRuleCount.ShouldBe(1);
        status.DomainRuleCount.ShouldBe(2);
        status.BlockedHostnameCount.ShouldBe(4);
        status.DryRun.ShouldBeFalse();
        status.ServiceVersion.ShouldNotBeNullOrWhiteSpace();
        status.RecentBlocks.ShouldHaveSingleItem().Rule.ShouldBe("Example Game");
    }

    [Fact]
    public void Status_reports_why_policy_json_was_rejected()
    {
        _fixture.SavePolicy(30);
        _fixture.Store.Initialize();
        File.WriteAllText(_fixture.Store.PolicyFilePath, "{ broken");
        _fixture.Store.Reload();

        var status = Handler.Handle(new ControlRequest("status"), Admin).Status.ShouldNotBeNull();

        status.PolicyVersion.ShouldBe(30);
        status.PolicyErrors.ShouldHaveSingleItem().ShouldContain("[Parse]");
    }

    [Fact]
    public void Reload_puts_a_new_policy_in_force()
    {
        _fixture.SavePolicy(30);
        _fixture.Store.Initialize();
        _fixture.SavePolicy(31);

        var reload = Handler.Handle(new ControlRequest("reload"), Admin).Reload.ShouldNotBeNull();

        reload.Changed.ShouldBeTrue();
        reload.PolicyVersion.ShouldBe(31);
        reload.Errors.ShouldBeEmpty();
        _fixture.Store.Current.PolicyVersion.ShouldBe(31);
        _fixture.Log.Messages(LogLevel.Information).ShouldContain(m => m.Contains("reload requested by " + Admin, StringComparison.Ordinal));
    }

    [Fact]
    public void Reload_of_an_unchanged_file_changes_nothing()
    {
        _fixture.SavePolicy(30);
        _fixture.Store.Initialize();

        var reload = Handler.Handle(new ControlRequest("reload"), Admin).Reload.ShouldNotBeNull();

        reload.Changed.ShouldBeFalse();
        reload.PolicyVersion.ShouldBe(30);
    }

    [Fact]
    public void Reload_of_an_invalid_file_reports_the_errors_and_keeps_the_policy()
    {
        _fixture.SavePolicy(30);
        _fixture.Store.Initialize();
        File.WriteAllText(_fixture.Store.PolicyFilePath, "{ broken");

        var reload = Handler.Handle(new ControlRequest("reload"), Admin).Reload.ShouldNotBeNull();

        reload.Changed.ShouldBeFalse();
        reload.PolicyVersion.ShouldBe(30);
        reload.Errors.ShouldHaveSingleItem().ShouldContain("[Parse]");
    }

    [Fact]
    public void Pause_writes_the_deadline_to_state_json_and_signals_the_enforcers()
    {
        var signals = 0;
        _fixture.Pause.Changed += (_, _) => signals++;

        var pause = Handler.Handle(new ControlRequest("pause", 30), Admin).Pause.ShouldNotBeNull();

        pause.PausedUntilUtc.ShouldBe(ControlFixture.Now.AddMinutes(30));
        signals.ShouldBe(1);
        _fixture.Pause.PausedUntil().ShouldBe(ControlFixture.Now.AddMinutes(30));
        ServiceStateFile.TryRead(_fixture.State.FilePath, out var state, out _).ShouldBeTrue();
        state.PausedUntilUtc.ShouldBe(ControlFixture.Now.AddMinutes(30));
        _fixture.Log.Messages(LogLevel.Warning).ShouldHaveSingleItem().ShouldContain("paused for 30 minute(s)");
    }

    [Fact]
    public void Pause_keeps_the_registry_backups_in_state_json()
    {
        var backup = new RegistryValueBackup(@"SOFTWARE\Policies\Google\Chrome", "DnsOverHttpsMode", Existed: false);
        ServiceStateFile.Write(_fixture.State.FilePath, new ServiceState { RegistryBackups = [backup] });

        Handler.Handle(new ControlRequest("pause", 5), Admin).Ok.ShouldBeTrue();

        ServiceStateFile.TryRead(_fixture.State.FilePath, out var state, out _).ShouldBeTrue();
        state.RegistryBackups.ShouldNotBeNull().ShouldHaveSingleItem().ShouldBe(backup);
    }

    [Fact]
    public void Pause_zero_resumes()
    {
        Handler.Handle(new ControlRequest("pause", 30), Admin);

        var pause = Handler.Handle(new ControlRequest("pause", 0), Admin).Pause.ShouldNotBeNull();

        pause.PausedUntilUtc.ShouldBeNull();
        _fixture.Pause.PausedUntil().ShouldBeNull();
        _fixture.Log.Messages(LogLevel.Information).ShouldContain(m => m.Contains("resumed by " + Admin, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(-1)]
    [InlineData(ControlChannel.MaxPauseMinutes + 1)]
    public void Pause_out_of_range_is_refused_and_writes_nothing(int? minutes)
    {
        var response = Handler.Handle(new ControlRequest("pause", minutes), Admin);

        response.Ok.ShouldBeFalse();
        response.Error.ShouldNotBeNull().ShouldContain("0 (resume now) to 240");
        File.Exists(_fixture.State.FilePath).ShouldBeFalse();
    }

    [Fact]
    public void Pause_is_refused_when_state_json_is_unreadable()
    {
        File.WriteAllText(_fixture.State.FilePath, "not json");

        var response = Handler.Handle(new ControlRequest("pause", 5), Admin);

        response.Ok.ShouldBeFalse();
        File.ReadAllText(_fixture.State.FilePath).ShouldBe("not json");
    }

    [Fact]
    public void An_unknown_command_is_refused()
    {
        var response = Handler.Handle(new ControlRequest("format-disk"), Admin);

        response.Ok.ShouldBeFalse();
        response.Error.ShouldBe("Unknown command 'format-disk'.");
    }

    [Fact]
    public void Commands_are_case_insensitive()
    {
        Handler.Handle(new ControlRequest(" STATUS "), Admin).Status.ShouldNotBeNull();
    }
}

/// <summary>A handler over a temp data folder with a fixed clock.</summary>
internal sealed class ControlFixture : IDisposable
{
    public static readonly DateTimeOffset Now = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);

    private readonly TempDirectory _dir = new();

    public ControlFixture()
    {
        var time = new FixedTime();
        var options = Options.Create(new HomeGuardOptions { DataDirectory = _dir.Path });
        Store = new PolicyStore(_dir.Path, time);
        Watcher = new PolicyWatcherService(Store, options, time, NullLogger<PolicyWatcherService>.Instance);
        Pause = new PauseState(options, time, NullLogger<PauseState>.Instance);
        State = new ServiceStateStore(options);
        Handler = new ControlRequestHandler(Store, Watcher, Pause, State, History, options, time, Log);
    }

    public PolicyStore Store { get; }

    public PolicyWatcherService Watcher { get; }

    public PauseState Pause { get; }

    public ServiceStateStore State { get; }

    public BlockHistory History { get; } = new();

    public TestLogger<ControlRequestHandler> Log { get; } = new();

    public ControlRequestHandler Handler { get; }

    public void SavePolicy(long version, params string[] domains)
    {
        var policy = Policy.Empty with
        {
            PolicyVersion = version,
            Apps = new AppsSection { Blocked = [new AppRule { Label = "Example Game", Match = new AppMatch { OriginalFileName = "game.exe" } }] },
            Web = new WebSection { BlockedDomains = [.. domains.Select(d => new DomainRule(d))] },
        };
        File.WriteAllText(Store.PolicyFilePath, PolicyLoader.Serialize(policy));
    }

    public void Dispose()
    {
        Watcher.Dispose();
        _dir.Dispose();
    }

    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
