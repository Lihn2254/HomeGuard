using HomeGuard.Core.Apps;
using Shouldly;

namespace HomeGuard.Core.Tests.Apps;

public sealed class ExecutableReportTests
{
    private const string Hash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    [Fact]
    public void A_normal_program_gets_an_original_file_name_rule()
    {
        const string Path = @"C:\Games\Example\ExampleGame.exe";
        var inspector = new FakeExecutableInspector().Add(Path, "examplegame.exe.mui", Hash, "Example Studios");

        var report = ExecutableReport.Create(Path, inspector, "Example Game");

        report.OriginalFileName.ShouldBe("examplegame.exe");
        report.OriginalFileNameIsFallback.ShouldBeFalse();
        report.Sha256.ShouldBe(Hash);
        report.Publisher.ShouldBe("Example Studios");
        report.PackageFamilyName.ShouldBeNull();
        report.Notes.ShouldBeEmpty();
        var rule = report.SuggestedRule.ShouldNotBeNull();
        rule.Label.ShouldBe("Example Game");
        rule.Match.OriginalFileName.ShouldBe("examplegame.exe");
        rule.Match.Sha256.ShouldBeNull();
        rule.Match.Publisher.ShouldBeNull();
    }

    [Fact]
    public void A_store_app_gets_a_package_family_name_rule()
    {
        const string Path = @"C:\Program Files\WindowsApps\Microsoft.WindowsCalculator_11.2502.2.0_x64__8wekyb3d8bbwe\CalculatorApp.exe";
        var inspector = new FakeExecutableInspector().Add(Path, "CalculatorApp.exe", Hash, "Microsoft Corporation");

        var report = ExecutableReport.Create(Path, inspector);

        report.PackageFamilyName.ShouldBe("Microsoft.WindowsCalculator_8wekyb3d8bbwe");
        var rule = report.SuggestedRule.ShouldNotBeNull();
        rule.Label.ShouldBe("CalculatorApp");
        rule.Match.PackageFamilyName.ShouldBe("Microsoft.WindowsCalculator_8wekyb3d8bbwe");
        rule.Match.OriginalFileName.ShouldBeNull();
        report.Notes.ShouldContain(n => n.Contains("Get-AppxPackage", StringComparison.Ordinal));
    }

    [Fact]
    public void Without_version_info_the_suggestion_falls_back_to_the_hash()
    {
        const string Path = @"C:\Users\kid\Downloads\tool.exe";
        var inspector = new FakeExecutableInspector().Add(Path, null, Hash, null);

        var report = ExecutableReport.Create(Path, inspector);

        report.OriginalFileName.ShouldBe("tool.exe");
        report.OriginalFileNameIsFallback.ShouldBeTrue();
        report.SuggestedRule.ShouldNotBeNull().Match.Sha256.ShouldBe(Hash);
        report.Notes.ShouldContain(n => n.Contains("No embedded signature", StringComparison.Ordinal));
        report.Notes.ShouldContain(n => n.Contains("renaming the file defeats it", StringComparison.Ordinal));
        report.Notes.ShouldContain(n => n.Contains("every update", StringComparison.Ordinal));
    }

    [Fact]
    public void A_windows_publisher_is_flagged()
    {
        const string Path = @"C:\Windows\System32\charmap.exe";
        var inspector = new FakeExecutableInspector().Add(Path, "charmap.exe", Hash, "Microsoft Windows");

        var report = ExecutableReport.Create(Path, inspector, "Character Map");

        report.SuggestedRule.ShouldNotBeNull().Match.OriginalFileName.ShouldBe("charmap.exe");
        report.Notes.ShouldHaveSingleItem().ShouldContain("signs Windows itself");
    }

    [Theory]
    [InlineData(@"C:\Windows\explorer.exe", "EXPLORER.EXE")]
    [InlineData(@"C:\Program Files\HomeGuard\homeguard.exe", "homeguard.exe")]
    public void A_protected_program_gets_no_suggestion(string path, string originalFileName)
    {
        var inspector = new FakeExecutableInspector().Add(path, originalFileName, Hash, "Microsoft Windows");

        var report = ExecutableReport.Create(path, inspector);

        report.SuggestedRule.ShouldBeNull();
        report.Notes.ShouldContain(n => n.Contains("protected", StringComparison.Ordinal));
    }

    [Fact]
    public void A_protected_shell_package_gets_no_suggestion()
    {
        const string Path = @"C:\Windows\SystemApps\Microsoft.Windows.StartMenuExperienceHost_cw5n1h2txyewy\StartMenuExperienceHost2.exe";
        var inspector = new FakeExecutableInspector().Add(Path, "StartMenuExperienceHost2.exe", Hash, "Microsoft Corporation");

        ExecutableReport.Create(Path, inspector).SuggestedRule.ShouldBeNull();
    }

    [Fact]
    public void A_long_description_is_cut_to_the_label_limit()
    {
        const string Path = @"C:\Games\game.exe";
        var inspector = new FakeExecutableInspector().Add(Path, "game.exe", Hash, null);

        var report = ExecutableReport.Create(Path, inspector, new string('x', 150));

        report.SuggestedRule.ShouldNotBeNull().Label.Length.ShouldBe(ExecutableReport.MaxLabelLength);
    }
}
