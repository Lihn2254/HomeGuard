using HomeGuard.Core.Control;
using HomeGuard.Core.Policies;
using Shouldly;

namespace HomeGuard.Cli.Tests;

public sealed class CliAppTests : IDisposable
{
    private static readonly DateTimeOffset s_now = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);

    private readonly FakeControlClient _client = new();
    private readonly StringWriter _out = new();
    private readonly StringWriter _err = new();
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "homeguard-cli-tests", Guid.NewGuid().ToString("N"));

    public CliAppTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        _out.Dispose();
        _err.Dispose();
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // Best effort.
        }
    }

    private string Output => _out.ToString();

    private string Error => _err.ToString();

    private Task<int> RunAsync(params string[] args) =>
        CliApp.RunAsync(args, _client, _out, _err, new UtcTime(), Path.Combine(_dir, "policy.json"), TestContext.Current.CancellationToken);

    private static StatusReport Status(Func<StatusReport, StatusReport>? change = null)
    {
        var status = new StatusReport
        {
            ServiceVersion = "0.1.0",
            StartedAtUtc = s_now.AddHours(-1),
            DryRun = false,
            PolicyVersion = 30,
            PolicySource = PolicySource.PolicyFile,
            PolicyLoadedAtUtc = s_now.AddMinutes(-59),
            PolicyUpdatedAtUtc = s_now.AddDays(-1),
            PolicyErrors = [],
            AppRuleCount = 2,
            DomainRuleCount = 2,
            BlockedHostnameCount = 5,
            RecentBlocks = [new BlockRecord(s_now.AddMinutes(-5), "Character Map", @"C:\Windows\System32\charmap.exe", @"VM\kid", DryRun: false)],
        };
        return change is null ? status : change(status);
    }

    private string WritePolicy(string json)
    {
        var path = Path.Combine(_dir, "policy.json");
        File.WriteAllText(path, json);
        return path;
    }

    private static string ValidPolicy() => PolicyLoader.Serialize(Policy.Empty with
    {
        PolicyVersion = 30,
        Apps = new AppsSection { Blocked = [new AppRule { Label = "Character Map", Match = new AppMatch { OriginalFileName = "charmap.exe" } }] },
        Web = new WebSection { BlockedDomains = [new DomainRule("example.com"), new DomainRule("example.net", IncludeWww: false)] },
    });

    [Fact]
    public async Task Status_prints_the_service_state()
    {
        _client.Respond(new ControlResponse { Ok = true, Status = Status() });

        (await RunAsync("status")).ShouldBe(ExitCodes.Success);

        _client.Requests.ShouldHaveSingleItem().Command.ShouldBe("status");
        Output.ShouldContain("HomeGuard 0.1.0, running since 2026-12-20 09:00:00");
        Output.ShouldContain("version 30 from policy.json, in force since 2026-12-20 09:01:00");
        Output.ShouldContain("2 app rule(s); 2 domain rule(s), 5 host name(s)");
        Output.ShouldContain("Enforcement:  active");
        Output.ShouldContain("Policy file:  OK");
        Output.ShouldContain(@"2026-12-20 09:55:00  Character Map  C:\Windows\System32\charmap.exe  VM\kid");
        Output.ShouldNotContain("DRY RUN");
        Error.ShouldBeEmpty();
    }

    [Fact]
    public async Task Status_json_is_machine_readable()
    {
        _client.Respond(new ControlResponse { Ok = true, Status = Status() });

        (await RunAsync("status", "--json")).ShouldBe(ExitCodes.Success);

        using var document = System.Text.Json.JsonDocument.Parse(Output);
        var root = document.RootElement;
        root.GetProperty("policyVersion").GetInt64().ShouldBe(30);
        root.GetProperty("policySource").GetString().ShouldBe("PolicyFile");
        root.GetProperty("policyErrors").GetArrayLength().ShouldBe(0);
        root.GetProperty("recentBlocks")[0].GetProperty("rule").GetString().ShouldBe("Character Map");
        root.TryGetProperty("pausedUntilUtc", out _).ShouldBeFalse();
    }

    [Fact]
    public async Task Status_shows_a_pause_a_rejected_policy_and_dry_run()
    {
        _client.Respond(new ControlResponse
        {
            Ok = true,
            Status = Status(s => s with
            {
                DryRun = true,
                PausedUntilUtc = s_now.AddMinutes(12).AddSeconds(30),
                PolicySource = PolicySource.LastKnownGood,
                PolicyErrors = ["[Parse] Not valid JSON (line 3, position 1)"],
                RecentBlocks = [],
            }),
        });

        (await RunAsync("status")).ShouldBe(ExitCodes.Success);

        Output.ShouldContain("DRY RUN");
        Output.ShouldContain("PAUSED until 2026-12-20 10:12:30 (13 min left");
        Output.ShouldContain("last-known-good copy (policy.json is invalid)");
        Output.ShouldContain("REJECTED, still enforcing version 30:");
        Output.ShouldContain("[Parse] Not valid JSON (line 3, position 1)");
        Output.ShouldContain("none since the service started");
    }

    [Fact]
    public async Task Status_with_no_policy_says_nothing_is_enforced()
    {
        _client.Respond(new ControlResponse { Ok = true, Status = Status(s => s with { PolicySource = PolicySource.None, PolicyVersion = 0, PolicyLoadedAtUtc = null }) });

        await RunAsync("status");

        Output.ShouldContain("nothing is enforced");
    }

    [Theory]
    [InlineData(ControlFailure.Unavailable, ExitCodes.ServiceUnreachable)]
    [InlineData(ControlFailure.Protocol, ExitCodes.ServiceUnreachable)]
    [InlineData(ControlFailure.AccessDenied, ExitCodes.AccessDenied)]
    public async Task Channel_failures_map_to_exit_codes(ControlFailure failure, int exitCode)
    {
        _client.Fail(new ControlChannelException(failure, "the reason"));

        foreach (var command in new[] { "status", "reload", "pause 5" })
        {
            (await RunAsync(command.Split(' '))).ShouldBe(exitCode);
        }

        Error.ShouldContain("the reason");
        Output.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_refusal_is_a_failure()
    {
        _client.Respond(ControlResponse.Failure("Could not update state.json"));

        (await RunAsync("pause", "5")).ShouldBe(ExitCodes.Failure);

        Error.ShouldContain("refused the request: Could not update state.json");
    }

    [Fact]
    public async Task An_answer_without_the_expected_report_is_reported()
    {
        _client.Respond(new ControlResponse { Ok = true });

        (await RunAsync("status")).ShouldBe(ExitCodes.ServiceUnreachable);

        Error.ShouldContain("unexpected answer");
    }

    [Fact]
    public async Task Reload_reports_a_new_version()
    {
        _client.Respond(new ControlResponse { Ok = true, Reload = new ReloadReport(true, 31, PolicySource.PolicyFile, []) });

        (await RunAsync("reload")).ShouldBe(ExitCodes.Success);

        Output.ShouldContain("Policy version 31 is now in force.");
    }

    [Fact]
    public async Task Reload_of_an_unchanged_file()
    {
        _client.Respond(new ControlResponse { Ok = true, Reload = new ReloadReport(false, 31, PolicySource.PolicyFile, []) });

        (await RunAsync("reload")).ShouldBe(ExitCodes.Success);

        Output.ShouldContain("already in force");
    }

    [Fact]
    public async Task Reload_with_errors_fails_and_lists_them()
    {
        _client.Respond(new ControlResponse { Ok = true, Reload = new ReloadReport(false, 30, PolicySource.PolicyFile, ["[Schema] /apps: bad", "[Semantic] /web: dup"]) });

        (await RunAsync("reload")).ShouldBe(ExitCodes.Failure);

        Error.ShouldContain("still enforcing version 30");
        Error.ShouldContain("[Schema] /apps: bad");
        Error.ShouldContain("[Semantic] /web: dup");
    }

    [Fact]
    public async Task Pause_sends_the_minutes_and_prints_the_deadline()
    {
        _client.Respond(new ControlResponse { Ok = true, Pause = new PauseReport(s_now.AddMinutes(30)) });

        (await RunAsync("pause", "30")).ShouldBe(ExitCodes.Success);

        var request = _client.Requests.ShouldHaveSingleItem();
        request.Command.ShouldBe("pause");
        request.Minutes.ShouldBe(30);
        Output.ShouldContain("paused until 2026-12-20 10:30:00");
        Output.ShouldContain("pause 0");
    }

    [Fact]
    public async Task Pause_zero_resumes()
    {
        _client.Respond(new ControlResponse { Ok = true, Pause = new PauseReport(null) });

        (await RunAsync("pause", "0")).ShouldBe(ExitCodes.Success);

        _client.Requests.ShouldHaveSingleItem().Minutes.ShouldBe(0);
        Output.ShouldContain("Enforcement resumed.");
    }

    [Theory]
    [InlineData("241")]
    [InlineData("-1")]
    [InlineData("soon")]
    public async Task Pause_rejects_bad_minutes_without_asking_the_service(string minutes)
    {
        (await RunAsync("pause", minutes)).ShouldBe(ExitCodes.Failure);

        _client.Requests.ShouldBeEmpty();
        Error.ShouldNotBeEmpty();
    }

    [Fact]
    public async Task Pause_needs_minutes()
    {
        (await RunAsync("pause")).ShouldBe(ExitCodes.Failure);
        _client.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_unknown_command_fails()
    {
        (await RunAsync("uninstall")).ShouldBe(ExitCodes.Failure);
        _client.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task Validate_policy_accepts_a_valid_file_without_the_service()
    {
        var path = WritePolicy(ValidPolicy());

        (await RunAsync("validate-policy", path)).ShouldBe(ExitCodes.Success);

        _client.Requests.ShouldBeEmpty();
        Output.ShouldContain("is valid: policy version 30, 1 app rule(s), 2 domain rule(s) (3 host name(s))");
    }

    [Fact]
    public async Task Validate_policy_uses_the_installed_policy_by_default()
    {
        WritePolicy(ValidPolicy());

        (await RunAsync("validate-policy")).ShouldBe(ExitCodes.Success);

        Output.ShouldContain(Path.Combine(_dir, "policy.json"));
    }

    [Fact]
    public async Task Validate_policy_lists_every_problem()
    {
        var path = WritePolicy("""{ "schemaVersion": 1, "policyVersion": 1 }""");

        (await RunAsync("validate-policy", path)).ShouldBe(ExitCodes.Failure);

        Error.ShouldContain("is NOT valid");
        Error.ShouldContain("[Schema]");
    }

    [Fact]
    public async Task Validate_policy_of_a_missing_file_fails()
    {
        (await RunAsync("validate-policy", Path.Combine(_dir, "nope.json"))).ShouldBe(ExitCodes.Failure);

        Error.ShouldContain("not found");
    }

    [Fact]
    public async Task Inspect_prints_the_rule_fields_of_a_real_file()
    {
        var exe = Environment.ProcessPath.ShouldNotBeNull();

        (await RunAsync("inspect", exe)).ShouldBe(ExitCodes.Success);

        _client.Requests.ShouldBeEmpty();
        Output.ShouldContain($"File:               {exe}");
        Output.ShouldMatch(@"sha256:\s+[0-9a-f]{64}");
        Output.ShouldContain("packageFamilyName:  (not a Store app)");
        Output.ShouldContain("\"label\":");
    }

    [Fact]
    public async Task Inspect_of_a_missing_file_or_a_folder_fails()
    {
        (await RunAsync("inspect", Path.Combine(_dir, "nope.exe"))).ShouldBe(ExitCodes.Failure);
        (await RunAsync("inspect", _dir)).ShouldBe(ExitCodes.Failure);

        Error.ShouldContain("not found");
        Error.ShouldContain("is a folder");
    }

    [Fact]
    public void A_suggested_rule_is_printed_as_policy_json()
    {
        var rule = new AppRule { Label = "Calculator", Match = new AppMatch { PackageFamilyName = "Microsoft.WindowsCalculator_8wekyb3d8bbwe" } };

        var json = CliApp.FormatRule(rule).ReplaceLineEndings("\n");

        json.ShouldBe("""
            {
              "label": "Calculator",
              "match": {
                "packageFamilyName": "Microsoft.WindowsCalculator_8wekyb3d8bbwe"
              }
            }
            """.ReplaceLineEndings("\n"));
    }

    private sealed class UtcTime : TimeProvider
    {
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

        public override DateTimeOffset GetUtcNow() => s_now;
    }
}

internal sealed class FakeControlClient : IControlClient
{
    private Func<ControlRequest, ControlResponse> _answer = _ => throw new InvalidOperationException("No answer configured.");

    public List<ControlRequest> Requests { get; } = [];

    public void Respond(ControlResponse response) => _answer = _ => response;

    public void Fail(ControlChannelException exception) => _answer = _ => throw exception;

    public Task<ControlResponse> SendAsync(ControlRequest request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        return Task.FromResult(_answer(request));
    }
}
