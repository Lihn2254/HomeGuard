using HomeGuard.Core.Safety;
using Shouldly;

namespace HomeGuard.Core.Tests.Safety;

public class ProtectedProcessGuardTests
{
    private readonly ProtectedProcessGuard _guard = new(new ProtectedPaths(
        @"C:\Windows",
        [@"C:\ProgramData\Microsoft\Windows Defender", @"C:\Program Files\Windows Defender"],
        @"C:\Program Files\HomeGuard\"));

    [Theory]
    [InlineData(@"C:\Windows\explorer.exe")]
    [InlineData(@"c:\windows\EXPLORER.EXE")]
    [InlineData(@"C:\Windows\System32\csrss.exe")]
    [InlineData(@"C:\Windows\System32\svchost.exe")]
    [InlineData(@"\\?\C:\Windows\System32\lsass.exe")]
    [InlineData(@"C:/Windows/System32/dwm.exe")]
    [InlineData(@"C:\ProgramData\Microsoft\Windows Defender\Platform\4.18.24090.11-0\MsMpEng.exe")]
    [InlineData(@"C:\Program Files\HomeGuard\HomeGuard.Service.exe")]
    [InlineData(@"C:\Program Files\HomeGuard\homeguard.exe")]
    public void Protected_names_in_their_expected_folder_are_protected(string imagePath)
    {
        _guard.IsProtected(1234, imagePath).ShouldBeTrue();
    }

    [Theory]
    [InlineData(@"C:\Users\kid\Downloads\explorer.exe")]
    [InlineData(@"C:\WindowsApps\explorer.exe")]
    [InlineData(@"C:\Windows\..\Users\kid\svchost.exe")]
    [InlineData(@"D:\Windows\System32\svchost.exe")]
    [InlineData(@"C:\Users\kid\Downloads\MsMpEng.exe")]
    [InlineData(@"C:\Windows\System32\homeguard.exe")]
    [InlineData(@"C:\Program Files\HomeGuardX\homeguard.exe")]
    [InlineData(@"C:\Windows\System32\notepad.exe")]
    [InlineData(@"C:\Games\examplegame.exe")]
    public void Lookalikes_and_ordinary_programs_are_not_protected(string imagePath)
    {
        _guard.IsProtected(1234, imagePath).ShouldBeFalse();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public void Idle_and_System_are_always_protected(int processId)
    {
        _guard.IsProtected(processId, @"C:\Games\examplegame.exe").ShouldBeTrue();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("examplegame.exe")]
    [InlineData(@"\Device\HarddiskVolume3\Games\examplegame.exe")]
    public void A_process_without_a_usable_image_path_is_protected(string? imagePath)
    {
        _guard.IsProtected(1234, imagePath).ShouldBeTrue();
    }

    [Fact]
    public void The_list_covers_every_process_named_in_the_plan()
    {
        string[] plan =
        [
            "System", "smss.exe", "csrss.exe", "wininit.exe", "winlogon.exe", "services.exe", "lsass.exe",
            "svchost.exe", "dwm.exe", "explorer.exe", "fontdrvhost.exe", "sihost.exe", "ctfmon.exe",
            "LogonUI.exe", "userinit.exe", "taskhostw.exe", "RuntimeBroker.exe", "SearchHost.exe",
            "StartMenuExperienceHost.exe", "ShellExperienceHost.exe", "MsMpEng.exe",
            "HomeGuard.Service.exe", "homeguard.exe",
        ];

        plan.ShouldAllBe(name => ProtectedProcesses.IsProtectedFileName(name));
    }

    [Fact]
    public void Protected_package_family_names_are_valid_policy_values()
    {
        ProtectedProcesses.PackageFamilyNames.ShouldAllBe(
            name => System.Text.RegularExpressions.Regex.IsMatch(name, "^[A-Za-z0-9.\\-]{3,50}_[a-z0-9]{13}$"));
    }

    [Fact]
    public void The_machine_paths_point_at_real_folders()
    {
        var paths = ProtectedPaths.ForThisMachine(AppContext.BaseDirectory);

        Directory.Exists(paths.WindowsDirectory).ShouldBeTrue();
        new ProtectedProcessGuard(paths)
            .IsProtected(1234, Path.Combine(paths.WindowsDirectory, "explorer.exe"))
            .ShouldBeTrue();
    }
}
