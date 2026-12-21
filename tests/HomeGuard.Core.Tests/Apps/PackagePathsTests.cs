using HomeGuard.Core.Apps;
using Shouldly;

namespace HomeGuard.Core.Tests.Apps;

public sealed class PackagePathsTests
{
    [Theory]
    [InlineData(@"C:\Program Files\WindowsApps\Microsoft.WindowsCalculator_11.2502.2.0_x64__8wekyb3d8bbwe\CalculatorApp.exe", "Microsoft.WindowsCalculator_8wekyb3d8bbwe")]
    [InlineData(@"D:\WindowsApps\Microsoft.MinecraftUWP_1.21.5101.0_x64__8wekyb3d8bbwe\Minecraft.Windows.exe", "Microsoft.MinecraftUWP_8wekyb3d8bbwe")]
    [InlineData(@"C:\Program Files\WindowsApps\Some-App.Name_1.0.0.0_neutral_split.scale-100_abcdefghjkmnp\bin\app.exe", "Some-App.Name_abcdefghjkmnp")]
    [InlineData(@"C:\Windows\SystemApps\Microsoft.Windows.StartMenuExperienceHost_cw5n1h2txyewy\StartMenuExperienceHost.exe", "Microsoft.Windows.StartMenuExperienceHost_cw5n1h2txyewy")]
    public void A_package_install_folder_gives_the_family_name(string path, string expected)
    {
        PackagePaths.TryGetPackageFamilyName(path, out var family).ShouldBeTrue();
        family.ShouldBe(expected);
    }

    [Theory]
    [InlineData(@"C:\Windows\System32\charmap.exe")]
    [InlineData(@"C:\Games\my_game_1.0_x64__notapublisher\game.exe")]
    [InlineData(@"C:\Tools\Microsoft.WindowsCalculator_8wekyb3d8bbwe\calc.exe")]
    [InlineData(@"C:\Program Files\WindowsApps\Microsoft.WindowsCalculator_11.2502.2.0_x64__8wekyb3d8bbwe")]
    [InlineData("")]
    public void Other_paths_give_nothing(string path)
    {
        PackagePaths.TryGetPackageFamilyName(path, out var family).ShouldBeFalse();
        family.ShouldBeNull();
    }
}
