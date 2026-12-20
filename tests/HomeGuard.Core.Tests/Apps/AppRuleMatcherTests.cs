using HomeGuard.Core.Apps;
using HomeGuard.Core.Policies;
using Shouldly;

namespace HomeGuard.Core.Tests.Apps;

public class AppRuleMatcherTests
{
    private const string GamePath = @"C:\Games\Example\examplegame.exe";
    private const string GameHash = "3f79bb7b435b05321651daefd374cdc681dc06faa65e374e38337b88ca046dea";
    private const string GamePublisher = "Example Games Ltd";
    private const string GamePackage = "ExampleGames.ExampleGame_8wekyb3d8bbwe";

    private readonly FakeExecutableInspector _inspector = new FakeExecutableInspector()
        .Add(GamePath, originalFileName: "ExampleGame.exe", sha256: GameHash, publisher: GamePublisher);

    private static AppRule Rule(string? originalFileName = null, string? sha256 = null, string? publisher = null, string? packageFamilyName = null) => new()
    {
        Label = "Example Game",
        Match = new AppMatch
        {
            OriginalFileName = originalFileName,
            Sha256 = sha256,
            Publisher = publisher,
            PackageFamilyName = packageFamilyName,
        },
    };

    private AppRuleMatch? Match(ProcessFacts process, params AppRule[] rules) =>
        AppRuleMatcher.FindMatch(rules, process, _inspector);

    [Fact]
    public void Original_file_name_alone_matches_case_insensitively()
    {
        var match = Match(TestProcesses.Child(GamePath), Rule(originalFileName: "examplegame.EXE"));

        match.ShouldNotBeNull();
        match.MatchedFields.ShouldBe(AppMatchFields.OriginalFileName);
        match.UsedFileNameFallback.ShouldBeFalse();
    }

    [Fact]
    public void Sha256_alone_matches_case_insensitively()
    {
        var match = Match(TestProcesses.Child(GamePath), Rule(sha256: GameHash.ToUpperInvariant()));

        match.ShouldNotBeNull();
        match.MatchedFields.ShouldBe(AppMatchFields.Sha256);
    }

    [Fact]
    public void Publisher_alone_matches_case_insensitively()
    {
        var match = Match(TestProcesses.Child(GamePath), Rule(publisher: "example games ltd"));

        match.ShouldNotBeNull();
        match.MatchedFields.ShouldBe(AppMatchFields.Publisher);
    }

    [Fact]
    public void Package_family_name_alone_matches_case_insensitively()
    {
        var process = TestProcesses.Child(@"C:\Program Files\WindowsApps\ExampleGame\game.exe", GamePackage);

        var match = Match(process, Rule(packageFamilyName: GamePackage.ToUpperInvariant()));

        match.ShouldNotBeNull();
        match.MatchedFields.ShouldBe(AppMatchFields.PackageFamilyName);
    }

    [Theory]
    [InlineData("other.exe", null, null)]
    [InlineData(null, "0000000000000000000000000000000000000000000000000000000000000000", null)]
    [InlineData(null, null, "Someone Else")]
    public void A_field_that_differs_does_not_match(string? originalFileName, string? sha256, string? publisher)
    {
        Match(TestProcesses.Child(GamePath), Rule(originalFileName, sha256, publisher)).ShouldBeNull();
    }

    [Fact]
    public void Package_rule_does_not_match_an_unpackaged_process()
    {
        Match(TestProcesses.Child(GamePath), Rule(packageFamilyName: GamePackage)).ShouldBeNull();
    }

    [Fact]
    public void Combined_fields_match_when_all_match()
    {
        var match = Match(
            TestProcesses.Child(GamePath),
            Rule(originalFileName: "examplegame.exe", sha256: GameHash, publisher: GamePublisher));

        match.ShouldNotBeNull();
        match.MatchedFields.ShouldBe(AppMatchFields.OriginalFileName | AppMatchFields.Sha256 | AppMatchFields.Publisher);
    }

    [Theory]
    [InlineData("other.exe", GameHash, GamePublisher)]
    [InlineData("examplegame.exe", "0000000000000000000000000000000000000000000000000000000000000000", GamePublisher)]
    [InlineData("examplegame.exe", GameHash, "Someone Else")]
    public void Combined_fields_do_not_match_when_any_differs(string originalFileName, string sha256, string publisher)
    {
        Match(TestProcesses.Child(GamePath), Rule(originalFileName, sha256, publisher)).ShouldBeNull();
    }

    [Fact]
    public void A_renamed_exe_is_still_matched_by_original_file_name()
    {
        const string RenamedPath = @"C:\Users\kid\Downloads\notgame.exe";
        _inspector.Add(RenamedPath, originalFileName: "ExampleGame.exe");

        var match = Match(TestProcesses.Child(RenamedPath), Rule(originalFileName: "examplegame.exe"));

        match.ShouldNotBeNull();
        match.UsedFileNameFallback.ShouldBeFalse();
    }

    [Fact]
    public void Missing_version_info_falls_back_to_the_image_file_name()
    {
        const string NoVersionInfo = @"C:\Tools\unversioned.exe";
        _inspector.Add(NoVersionInfo, originalFileName: null);

        var match = Match(TestProcesses.Child(NoVersionInfo), Rule(originalFileName: "Unversioned.exe"));

        match.ShouldNotBeNull();
        match.MatchedFields.ShouldBe(AppMatchFields.OriginalFileName);
        match.UsedFileNameFallback.ShouldBeTrue();
    }

    [Fact]
    public void The_fallback_does_not_apply_when_version_info_exists()
    {
        // The image is named like the rule, but its version info says it is something else.
        const string Disguised = @"C:\Tools\examplegame.exe";
        _inspector.Add(Disguised, originalFileName: "harmless.exe");

        Match(TestProcesses.Child(Disguised), Rule(originalFileName: "examplegame.exe")).ShouldBeNull();
    }

    [Theory]
    [InlineData("NOTEPAD.EXE.MUI")]
    [InlineData("  notepad.exe  ")]
    public void Version_info_values_are_normalized(string versionInfoValue)
    {
        const string Notepad = @"C:\Windows\System32\notepad.exe";
        _inspector.Add(Notepad, originalFileName: versionInfoValue);

        Match(TestProcesses.Child(Notepad), Rule(originalFileName: "notepad.exe")).ShouldNotBeNull();
    }

    [Fact]
    public void An_unsigned_file_never_matches_a_publisher_rule()
    {
        const string Unsigned = @"C:\Tools\unsigned.exe";
        _inspector.Add(Unsigned, originalFileName: "unsigned.exe", publisher: null);

        Match(TestProcesses.Child(Unsigned), Rule(publisher: GamePublisher)).ShouldBeNull();
    }

    [Fact]
    public void The_first_matching_rule_wins_and_its_index_is_reported()
    {
        var match = Match(
            TestProcesses.Child(GamePath),
            Rule(originalFileName: "other.exe"),
            Rule(publisher: GamePublisher),
            Rule(sha256: GameHash));

        match.ShouldNotBeNull();
        match.RuleIndex.ShouldBe(1);
        match.MatchedFields.ShouldBe(AppMatchFields.Publisher);
    }

    [Fact]
    public void No_rules_means_no_match_and_no_file_access()
    {
        Match(TestProcesses.Child(GamePath)).ShouldBeNull();

        _inspector.OriginalFileNameCalls.ShouldBe(0);
        _inspector.Sha256Calls.ShouldBe(0);
        _inspector.PublisherCalls.ShouldBe(0);
    }

    [Fact]
    public void A_match_with_no_fields_never_matches()
    {
        Match(TestProcesses.Child(GamePath), Rule()).ShouldBeNull();
    }

    [Fact]
    public void The_file_is_not_hashed_or_signature_checked_unless_a_rule_needs_it()
    {
        Match(TestProcesses.Child(GamePath), Rule(originalFileName: "other.exe"), Rule(packageFamilyName: GamePackage));

        _inspector.Sha256Calls.ShouldBe(0);
        _inspector.PublisherCalls.ShouldBe(0);
    }

    [Fact]
    public void Expensive_fields_are_skipped_when_a_cheap_field_already_differs()
    {
        Match(TestProcesses.Child(GamePath), Rule(originalFileName: "other.exe", sha256: GameHash, publisher: GamePublisher));

        _inspector.Sha256Calls.ShouldBe(0);
        _inspector.PublisherCalls.ShouldBe(0);
    }

    [Fact]
    public void Each_fact_is_read_at_most_once_per_evaluation()
    {
        Match(
            TestProcesses.Child(GamePath),
            Rule(originalFileName: "a.exe"),
            Rule(originalFileName: "examplegame.exe", publisher: "Nobody"),
            Rule(publisher: "Somebody"),
            Rule(sha256: "1111111111111111111111111111111111111111111111111111111111111111"),
            Rule(sha256: GameHash));

        _inspector.OriginalFileNameCalls.ShouldBe(1);
        _inspector.PublisherCalls.ShouldBe(1);
        _inspector.Sha256Calls.ShouldBe(1);
    }
}
