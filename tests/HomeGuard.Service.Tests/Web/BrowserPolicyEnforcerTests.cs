using HomeGuard.Core.State;
using HomeGuard.Core.Web;
using HomeGuard.Service.Configuration;
using HomeGuard.Service.State;
using HomeGuard.Service.Web;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Win32;
using Shouldly;

namespace HomeGuard.Service.Tests.Web;

public sealed class BrowserPolicyEnforcerTests : IDisposable
{
    private const string Chrome = @"SOFTWARE\Policies\Google\Chrome";
    private const string Edge = @"SOFTWARE\Policies\Microsoft\Edge";
    private const string FirefoxDoh = @"SOFTWARE\Policies\Mozilla\Firefox\DNSOverHTTPS";

    private static readonly RegistryData[] s_unusualValues =
    [
        new(RegistryValueKind.MultiString, new[] { "a", "b c" }),
        new(RegistryValueKind.Binary, new byte[] { 0, 1, 254 }),
    ];

    private readonly TempDirectory _dir = new();
    private readonly FakePolicyRegistry _registry = new();
    private readonly TestLogger<BrowserPolicyEnforcer> _log = new();
    private readonly HomeGuardOptions _options;
    private readonly ServiceStateStore _state;

    public BrowserPolicyEnforcerTests()
    {
        _options = new HomeGuardOptions { DataDirectory = _dir.Path };
        _state = new ServiceStateStore(Options.Create(_options));
        _registry.CreateKey(BrowserPolicies.PoliciesRoot);
        _registry.CreateKey(@"SOFTWARE\Policies\Microsoft\Windows");
    }

    public void Dispose() => _dir.Dispose();

    private BrowserPolicyEnforcer Create() => new(_registry, _state, Options.Create(_options), _log);

    private IReadOnlyList<RegistryValueBackup> Backups()
    {
        ServiceStateFile.TryRead(_state.FilePath, out var state, out _).ShouldBeTrue();
        return state.RegistryBackups ?? [];
    }

    private static RegistryData Text(string value) => new(RegistryValueKind.String, value);

    private static RegistryData DWord(int value) => new(RegistryValueKind.DWord, value);

    private bool Restore()
    {
        using var output = new StringWriter();
        return BrowserPolicyEnforcer.Restore(_registry, _state, output);
    }

    [Fact]
    public void Sets_every_policy_on_a_clean_machine_and_records_that_none_existed()
    {
        Create().Apply().ShouldBe(BrowserPolicies.All.Count);

        _registry.Get(Chrome, "DnsOverHttpsMode").ShouldBe(Text("off"));
        _registry.Get(Edge, "DnsOverHttpsMode").ShouldBe(Text("off"));
        _registry.Get(@"SOFTWARE\Policies\BraveSoftware\Brave", "DnsOverHttpsMode").ShouldBe(Text("off"));
        _registry.Get(FirefoxDoh, "Enabled").ShouldBe(DWord(0));
        _registry.Get(FirefoxDoh, "Locked").ShouldBe(DWord(1));

        Backups().Count.ShouldBe(BrowserPolicies.All.Count);
        Backups().ShouldAllBe(b => !b.Existed);
        _log.Messages(LogLevel.Information).Count().ShouldBe(BrowserPolicies.All.Count);
    }

    [Fact]
    public void Values_already_in_place_are_not_rewritten()
    {
        var enforcer = Create();
        enforcer.Apply();
        var writes = _registry.Writes;

        enforcer.Apply().ShouldBe(0);

        _registry.Writes.ShouldBe(writes);
    }

    [Fact]
    public void A_changed_value_is_restored_with_a_warning_and_the_original_backup_is_kept()
    {
        _registry.Set(Chrome, "DnsOverHttpsMode", Text("secure"));
        var enforcer = Create();
        enforcer.Apply();

        _registry.Set(Chrome, "DnsOverHttpsMode", Text("automatic"));
        enforcer.Apply().ShouldBe(1);

        _registry.Get(Chrome, "DnsOverHttpsMode").ShouldBe(Text("off"));
        _log.Messages(LogLevel.Warning).ShouldHaveSingleItem().ShouldContain("was changed or removed");
        Backups().Single(b => b.Key == Chrome).ShouldBe(new RegistryValueBackup(Chrome, "DnsOverHttpsMode", true, "String", "secure"));
    }

    [Fact]
    public void A_deleted_value_is_restored()
    {
        var enforcer = Create();
        enforcer.Apply();

        _registry.Delete(FirefoxDoh, "Locked");
        enforcer.Apply().ShouldBe(1);

        _registry.Get(FirefoxDoh, "Locked").ShouldBe(DWord(1));
    }

    [Fact]
    public void Dry_run_changes_nothing_and_reports_each_value_once()
    {
        _options.DryRun = true;
        var enforcer = Create();

        enforcer.Apply();
        enforcer.Apply();

        _registry.Writes.ShouldBe(0);
        File.Exists(_state.FilePath).ShouldBeFalse();
        _log.Messages(LogLevel.Information).Count().ShouldBe(BrowserPolicies.All.Count);
        _log.Messages(LogLevel.Information).ShouldAllBe(m => m.StartsWith("Dry run:"));
    }

    [Fact]
    public void Recording_backups_keeps_the_rest_of_the_state()
    {
        var pausedUntil = new DateTimeOffset(2026, 12, 20, 20, 0, 0, TimeSpan.Zero);
        ServiceStateFile.Write(_state.FilePath, new ServiceState { PausedUntilUtc = pausedUntil });

        Create().Apply();

        ServiceStateFile.TryRead(_state.FilePath, out var state, out _).ShouldBeTrue();
        state.PausedUntilUtc.ShouldBe(pausedUntil);
        state.RegistryBackups.ShouldNotBeNull().Count.ShouldBe(BrowserPolicies.All.Count);
    }

    [Fact]
    public void An_unreadable_state_file_is_not_overwritten_but_the_policies_still_apply()
    {
        File.WriteAllText(_state.FilePath, "{ broken");

        Create().Apply().ShouldBe(BrowserPolicies.All.Count);

        File.ReadAllText(_state.FilePath).ShouldBe("{ broken");
        _registry.Get(Chrome, "DnsOverHttpsMode").ShouldBe(Text("off"));
        _log.Messages(LogLevel.Warning).ShouldHaveSingleItem().ShouldContain("Could not record");
    }

    [Fact]
    public void Restore_after_a_clean_install_leaves_no_trace()
    {
        Create().Apply();

        Restore().ShouldBeTrue();

        foreach (var policy in BrowserPolicies.All)
        {
            _registry.Get(policy.Key, policy.Name).ShouldBeNull();
        }

        _registry.KeyExists(@"SOFTWARE\Policies\Google").ShouldBeFalse();
        _registry.KeyExists(@"SOFTWARE\Policies\Mozilla").ShouldBeFalse();
        _registry.KeyExists(@"SOFTWARE\Policies\BraveSoftware").ShouldBeFalse();
        _registry.KeyExists(@"SOFTWARE\Policies\Microsoft\Windows").ShouldBeTrue("unrelated keys stay");
        _registry.KeyExists(BrowserPolicies.PoliciesRoot).ShouldBeTrue();
        Backups().ShouldBeEmpty();
    }

    [Fact]
    public void Restore_puts_back_values_that_existed_and_keeps_unrelated_ones()
    {
        _registry.Set(Chrome, "DnsOverHttpsMode", Text("secure"));
        _registry.Set(Chrome, "HomepageLocation", Text("https://school.example"));
        _registry.Set(FirefoxDoh, "Enabled", DWord(1));
        Create().Apply();

        Restore().ShouldBeTrue();

        _registry.Get(Chrome, "DnsOverHttpsMode").ShouldBe(Text("secure"));
        _registry.Get(Chrome, "HomepageLocation").ShouldBe(Text("https://school.example"));
        _registry.Get(FirefoxDoh, "Enabled").ShouldBe(DWord(1));
        _registry.Get(FirefoxDoh, "Locked").ShouldBeNull();
        _registry.Get(Edge, "DnsOverHttpsMode").ShouldBeNull();
    }

    [Fact]
    public void Restore_without_backups_removes_only_values_that_are_homeguards()
    {
        Create().Apply();
        _registry.Set(Edge, "DnsOverHttpsMode", Text("automatic"));
        File.Delete(_state.FilePath);

        Restore().ShouldBeTrue();

        _registry.Get(Chrome, "DnsOverHttpsMode").ShouldBeNull();
        _registry.Get(Edge, "DnsOverHttpsMode").ShouldBe(Text("automatic"), "not HomeGuard's value; left alone");
    }

    [Theory]
    [InlineData(RegistryValueKind.String, "secure")]
    [InlineData(RegistryValueKind.ExpandString, "%ProgramFiles%\\x")]
    [InlineData(RegistryValueKind.DWord, 7)]
    [InlineData(RegistryValueKind.QWord, 1L << 40)]
    public void Backups_round_trip(RegistryValueKind kind, object value)
    {
        var original = new RegistryData(kind, value);

        var backup = BrowserPolicyEnforcer.ToBackup("k", "n", original);

        BrowserPolicyEnforcer.FromBackup(backup).ShouldNotBeNull().SameAs(original).ShouldBeTrue();
    }

    [Fact]
    public void Multi_string_and_binary_backups_round_trip()
    {
        foreach (var original in s_unusualValues)
        {
            BrowserPolicyEnforcer.FromBackup(BrowserPolicyEnforcer.ToBackup("k", "n", original)).ShouldNotBeNull().SameAs(original).ShouldBeTrue();
        }
    }
}
