using HomeGuard.Core.Policies;
using Shouldly;

namespace HomeGuard.Core.Tests.Policies;

public sealed class PolicyStoreTests : IDisposable
{
    private readonly TempDirectory _dir = new();
    private readonly PolicyStore _store;

    public PolicyStoreTests() => _store = new PolicyStore(_dir.Path);

    public void Dispose() => _dir.Dispose();

    private static string PolicyJson(long version, string domain = "example.com") =>
        $$"""{ "schemaVersion": 1, "policyVersion": {{version}}, "updatedAtUtc": "2026-12-19T10:00:00Z", "apps": { "blocked": [] }, "web": { "blockedDomains": [ { "domain": "{{domain}}" } ] } }""";

    private const string Broken = """{ "schemaVersion": 1, "policyVersion": """;

    private void WritePolicy(string json) => File.WriteAllText(_store.PolicyFilePath, json);

    private void WriteLkg(string json) => File.WriteAllText(_store.LastKnownGoodFilePath, json);

    private string ReadLkg() => File.ReadAllText(_store.LastKnownGoodFilePath);

    [Fact]
    public void Before_initialize_the_empty_policy_is_in_force()
    {
        _store.Current.ShouldBeSameAs(Policy.Empty);
        _store.CurrentSource.ShouldBe(PolicySource.None);
    }

    [Fact]
    public void Initialize_loads_a_valid_policy_and_saves_it_as_last_known_good()
    {
        WritePolicy(PolicyJson(5));

        var result = _store.Initialize();

        result.Changed.ShouldBeTrue();
        result.Source.ShouldBe(PolicySource.PolicyFile);
        result.Errors.ShouldBeEmpty();
        _store.Current.PolicyVersion.ShouldBe(5);
        ReadLkg().ShouldBe(PolicyJson(5));
    }

    [Fact]
    public void Initialize_falls_back_to_last_known_good_when_the_policy_file_is_broken()
    {
        WritePolicy(Broken);
        WriteLkg(PolicyJson(4));

        var result = _store.Initialize();

        result.Source.ShouldBe(PolicySource.LastKnownGood);
        result.Policy.PolicyVersion.ShouldBe(4);
        result.Errors.ShouldNotBeEmpty();
        result.Warnings.ShouldHaveSingleItem().ShouldContain("last-known-good");
        _store.LastErrors.ShouldNotBeEmpty();
        ReadLkg().ShouldBe(PolicyJson(4));
    }

    [Fact]
    public void Initialize_falls_back_to_last_known_good_when_the_policy_file_is_missing()
    {
        WriteLkg(PolicyJson(4));

        _store.Initialize().Source.ShouldBe(PolicySource.LastKnownGood);
    }

    [Fact]
    public void Initialize_with_nothing_valid_enforces_the_empty_policy()
    {
        WritePolicy(Broken);
        WriteLkg(Broken);

        var result = _store.Initialize();

        result.Source.ShouldBe(PolicySource.None);
        result.Policy.ShouldBeSameAs(Policy.Empty);
        result.Changed.ShouldBeFalse();
        result.Warnings.ShouldHaveSingleItem().ShouldContain("nothing is enforced");
    }

    [Fact]
    public void Reload_with_a_bad_file_keeps_the_good_policy_and_the_lkg_unchanged()
    {
        WritePolicy(PolicyJson(5));
        _store.Initialize();

        WritePolicy(Broken);
        var result = _store.Reload();

        result.Changed.ShouldBeFalse();
        result.Errors.ShouldNotBeEmpty();
        _store.Current.PolicyVersion.ShouldBe(5);
        _store.CurrentSource.ShouldBe(PolicySource.PolicyFile);
        _store.LastErrors.ShouldNotBeEmpty();
        ReadLkg().ShouldBe(PolicyJson(5));
    }

    [Fact]
    public void Reload_with_a_new_valid_file_replaces_the_policy_and_the_lkg()
    {
        WritePolicy(PolicyJson(5));
        _store.Initialize();

        WritePolicy(PolicyJson(6, "example.org"));
        var result = _store.Reload();

        result.Changed.ShouldBeTrue();
        _store.Current.PolicyVersion.ShouldBe(6);
        ReadLkg().ShouldBe(PolicyJson(6, "example.org"));
    }

    [Fact]
    public void Reload_of_identical_bytes_is_not_a_change()
    {
        WritePolicy(PolicyJson(5));
        _store.Initialize();
        var before = _store.Current;

        var result = _store.Reload();

        result.Changed.ShouldBeFalse();
        _store.Current.ShouldBeSameAs(before);
    }

    [Fact]
    public void A_good_reload_after_a_bad_one_clears_the_errors()
    {
        WritePolicy(PolicyJson(5));
        _store.Initialize();
        WritePolicy(Broken);
        _store.Reload();

        WritePolicy(PolicyJson(5));
        _store.Reload();

        _store.LastErrors.ShouldBeEmpty();
    }

    [Fact]
    public void Fixing_the_policy_file_after_starting_from_lkg_switches_back_to_the_file()
    {
        WritePolicy(Broken);
        WriteLkg(PolicyJson(4));
        _store.Initialize();

        WritePolicy(PolicyJson(4));
        var result = _store.Reload();

        result.Changed.ShouldBeTrue();
        _store.CurrentSource.ShouldBe(PolicySource.PolicyFile);
    }

    [Fact]
    public void PolicyChanged_is_raised_only_for_real_changes()
    {
        var raised = new List<long>();
        _store.PolicyChanged += (_, e) => raised.Add(e.Policy.PolicyVersion);

        WritePolicy(PolicyJson(5));
        _store.Initialize();
        _store.Reload();
        WritePolicy(Broken);
        _store.Reload();
        WritePolicy(PolicyJson(6));
        _store.Reload();

        raised.ShouldBe([5, 6]);
    }
}
