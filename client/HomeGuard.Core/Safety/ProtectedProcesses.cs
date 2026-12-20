namespace HomeGuard.Core.Safety;

/// <summary>Where a protected executable is expected to live.</summary>
public enum ProtectedLocation
{
    /// <summary>Under %windir%.</summary>
    Windows,

    /// <summary>Under one of the Microsoft Defender folders.</summary>
    Defender,

    /// <summary>In HomeGuard's install folder.</summary>
    HomeGuard,
}

/// <summary>
/// Processes, publishers and packages that HomeGuard must never terminate, whatever the policy says.
/// Policy validation rejects rules naming any of them; at runtime <see cref="ProtectedProcessGuard"/>
/// also checks the image location, so a renamed game called explorer.exe in Downloads is not protected.
/// </summary>
public static class ProtectedProcesses
{
    private static readonly Dictionary<string, ProtectedLocation> s_fileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["System"] = ProtectedLocation.Windows,
        ["Registry"] = ProtectedLocation.Windows,
        ["smss.exe"] = ProtectedLocation.Windows,
        ["csrss.exe"] = ProtectedLocation.Windows,
        ["wininit.exe"] = ProtectedLocation.Windows,
        ["winlogon.exe"] = ProtectedLocation.Windows,
        ["services.exe"] = ProtectedLocation.Windows,
        ["lsass.exe"] = ProtectedLocation.Windows,
        ["lsaiso.exe"] = ProtectedLocation.Windows,
        ["svchost.exe"] = ProtectedLocation.Windows,
        ["dwm.exe"] = ProtectedLocation.Windows,
        ["explorer.exe"] = ProtectedLocation.Windows,
        ["fontdrvhost.exe"] = ProtectedLocation.Windows,
        ["sihost.exe"] = ProtectedLocation.Windows,
        ["ctfmon.exe"] = ProtectedLocation.Windows,
        ["LogonUI.exe"] = ProtectedLocation.Windows,
        ["userinit.exe"] = ProtectedLocation.Windows,
        ["taskhostw.exe"] = ProtectedLocation.Windows,
        ["RuntimeBroker.exe"] = ProtectedLocation.Windows,
        ["SearchHost.exe"] = ProtectedLocation.Windows,
        ["StartMenuExperienceHost.exe"] = ProtectedLocation.Windows,
        ["ShellExperienceHost.exe"] = ProtectedLocation.Windows,
        ["TextInputHost.exe"] = ProtectedLocation.Windows,
        ["conhost.exe"] = ProtectedLocation.Windows,
        ["dllhost.exe"] = ProtectedLocation.Windows,
        ["SecurityHealthService.exe"] = ProtectedLocation.Windows,
        ["spoolsv.exe"] = ProtectedLocation.Windows,
        ["audiodg.exe"] = ProtectedLocation.Windows,
        ["WUDFHost.exe"] = ProtectedLocation.Windows,
        ["consent.exe"] = ProtectedLocation.Windows,
        ["MsMpEng.exe"] = ProtectedLocation.Defender,
        ["MpDefenderCoreService.exe"] = ProtectedLocation.Defender,
        ["NisSrv.exe"] = ProtectedLocation.Defender,
        ["HomeGuard.Service.exe"] = ProtectedLocation.HomeGuard,
        ["homeguard.exe"] = ProtectedLocation.HomeGuard,
        ["HomeGuard.Helper.exe"] = ProtectedLocation.HomeGuard,
    };

    // Signers of the OS itself. A rule on them would block large parts of Windows.
    private static readonly HashSet<string> s_publishers = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft Windows",
        "Microsoft Windows Publisher",
    };

    // Packaged parts of the Windows shell and sign-in.
    private static readonly HashSet<string> s_packageFamilyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft.Windows.ShellExperienceHost_cw5n1h2txyewy",
        "Microsoft.Windows.StartMenuExperienceHost_cw5n1h2txyewy",
        "MicrosoftWindows.Client.CBS_cw5n1h2txyewy",
        "MicrosoftWindows.Client.Core_cw5n1h2txyewy",
        "Microsoft.Windows.Search_cw5n1h2txyewy",
        "Microsoft.Windows.CloudExperienceHost_cw5n1h2txyewy",
        "Microsoft.AAD.BrokerPlugin_cw5n1h2txyewy",
        "Microsoft.LockApp_cw5n1h2txyewy",
        "Microsoft.Windows.SecHealthUI_cw5n1h2txyewy",
    };

    /// <summary>File names of protected processes, compared case-insensitively.</summary>
    public static IReadOnlyCollection<string> FileNames => s_fileNames.Keys;

    public static IReadOnlySet<string> Publishers => s_publishers;

    public static IReadOnlySet<string> PackageFamilyNames => s_packageFamilyNames;

    /// <summary>True when <paramref name="fileName"/> (a bare file name, no path) is protected.</summary>
    public static bool IsProtectedFileName(string fileName) => s_fileNames.ContainsKey(fileName);

    /// <summary>The folder a protected file name must live in to be protected at runtime.</summary>
    public static bool TryGetLocation(string fileName, out ProtectedLocation location) =>
        s_fileNames.TryGetValue(fileName, out location);

    public static bool IsProtectedPublisher(string publisher) => s_publishers.Contains(publisher.Trim());

    public static bool IsProtectedPackageFamilyName(string packageFamilyName) =>
        s_packageFamilyNames.Contains(packageFamilyName.Trim());
}
