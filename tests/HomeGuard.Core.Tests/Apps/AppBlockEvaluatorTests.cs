using HomeGuard.Core.Apps;
using HomeGuard.Core.Policies;
using HomeGuard.Core.Safety;
using Shouldly;

namespace HomeGuard.Core.Tests.Apps;

public class AppBlockEvaluatorTests
{
    private const string GamePath = @"C:\Games\examplegame.exe";

    private static readonly ProtectedPaths s_paths = new(
        @"C:\Windows",
        [@"C:\ProgramData\Microsoft\Windows Defender"],
        @"C:\Program Files\HomeGuard");

    private readonly FakeExecutableInspector _inspector = new FakeExecutableInspector()
        .Add(GamePath, originalFileName: "examplegame.exe", sha256: new string('a', 64))
        .Add(@"C:\Users\kid\Downloads\explorer.exe", originalFileName: "examplegame.exe");

    private static readonly AppsSection s_apps = new()
    {
        Blocked =
        [
            new AppRule { Label = "Example Game", Match = new AppMatch { OriginalFileName = "examplegame.exe" } },
            new AppRule { Label = "Everything Microsoft", Match = new AppMatch { Publisher = "Microsoft Corporation" } },
        ],
    };

    private AppDecision Evaluate(ProcessFacts process, AppsSection? apps = null) =>
        new AppBlockEvaluator(new ProtectedProcessGuard(s_paths), _inspector).Evaluate(apps ?? s_apps, process);

    [Fact]
    public void A_matching_process_of_the_child_is_blocked()
    {
        var decision = Evaluate(TestProcesses.Child(GamePath));

        decision.Verdict.ShouldBe(AppVerdict.Block);
        decision.Exemption.ShouldBe(AppExemption.None);
        decision.Match.ShouldNotBeNull().Rule.Label.ShouldBe("Example Game");
    }

    [Fact]
    public void A_process_no_rule_matches_is_allowed()
    {
        _inspector.Add(@"C:\Tools\notes.exe", originalFileName: "notes.exe");

        Evaluate(TestProcesses.Child(@"C:\Tools\notes.exe")).ShouldBe(AppDecision.Allowed);
    }

    [Fact]
    public void An_empty_policy_allows_everything()
    {
        Evaluate(TestProcesses.Child(GamePath), new AppsSection { Blocked = [] }).ShouldBe(AppDecision.Allowed);
    }

    [Theory]
    [InlineData(true, false, AppExemption.Elevated)]
    [InlineData(false, true, AppExemption.Administrator)]
    public void An_admin_or_elevated_process_is_exempt_but_the_match_is_reported(bool elevated, bool admin, AppExemption expected)
    {
        var process = TestProcesses.Child(GamePath) with { IsElevated = elevated, IsAdminMember = admin };

        var decision = Evaluate(process);

        decision.Verdict.ShouldBe(AppVerdict.Exempt);
        decision.Exemption.ShouldBe(expected);
        decision.Match.ShouldNotBeNull();
    }

    [Fact]
    public void A_session_0_process_is_exempt_without_reading_the_file()
    {
        var decision = Evaluate(TestProcesses.Child(GamePath) with { SessionId = 0 });

        decision.Verdict.ShouldBe(AppVerdict.Exempt);
        decision.Exemption.ShouldBe(AppExemption.SystemSession);
        decision.Match.ShouldBeNull();
        _inspector.OriginalFileNameCalls.ShouldBe(0);
    }

    [Theory]
    [InlineData(@"C:\Windows\explorer.exe")]
    [InlineData(@"C:\Windows\System32\svchost.exe")]
    [InlineData(@"C:\Windows\SystemApps\Microsoft.Windows.StartMenuExperienceHost_cw5n1h2txyewy\StartMenuExperienceHost.exe")]
    [InlineData(@"C:\ProgramData\Microsoft\Windows Defender\Platform\4.18.24090.11-0\MsMpEng.exe")]
    [InlineData(@"C:\Program Files\HomeGuard\HomeGuard.Service.exe")]
    public void A_protected_process_is_never_blocked_even_when_a_rule_matches(string imagePath)
    {
        // Every one of these is signed by Microsoft or matches by name; none may be touched.
        _inspector.Add(imagePath, originalFileName: Path.GetFileName(imagePath), publisher: "Microsoft Corporation");
        var apps = new AppsSection
        {
            Blocked = [new AppRule { Label = "Name", Match = new AppMatch { OriginalFileName = Path.GetFileName(imagePath) } }, .. s_apps.Blocked],
        };

        var decision = Evaluate(TestProcesses.Child(imagePath), apps);

        decision.Verdict.ShouldBe(AppVerdict.Exempt);
        decision.Exemption.ShouldBe(AppExemption.ProtectedProcess);
        decision.Match.ShouldBeNull();
    }

    [Fact]
    public void A_game_renamed_to_explorer_exe_outside_windows_is_still_blocked()
    {
        var decision = Evaluate(TestProcesses.Child(@"C:\Users\kid\Downloads\explorer.exe"));

        decision.Verdict.ShouldBe(AppVerdict.Block);
        decision.Match.ShouldNotBeNull().Rule.Label.ShouldBe("Example Game");
    }

    [Fact]
    public void A_protected_shell_package_is_never_blocked()
    {
        var process = TestProcesses.Child(
            @"C:\Users\kid\AppData\Local\fake\examplegame.exe",
            packageFamilyName: "Microsoft.Windows.ShellExperienceHost_cw5n1h2txyewy");
        _inspector.Add(process.ImagePath, originalFileName: "examplegame.exe");

        Evaluate(process).Exemption.ShouldBe(AppExemption.ProtectedProcess);
    }
}
