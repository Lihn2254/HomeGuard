namespace HomeGuard.Core.Safety;

/// <summary>
/// Windows processes that HomeGuard must never terminate, whatever the policy says.
/// In M1 this only feeds policy validation (a rule may not name one of these files).
/// M3 adds the runtime check, which also verifies the process image lives under %windir%,
/// so a renamed game called explorer.exe in Downloads is not protected.
/// </summary>
public static class ProtectedProcesses
{
    private static readonly HashSet<string> s_fileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "System",
        "Registry",
        "smss.exe",
        "csrss.exe",
        "wininit.exe",
        "winlogon.exe",
        "services.exe",
        "lsass.exe",
        "lsaiso.exe",
        "svchost.exe",
        "dwm.exe",
        "explorer.exe",
        "fontdrvhost.exe",
        "sihost.exe",
        "ctfmon.exe",
        "LogonUI.exe",
        "userinit.exe",
        "taskhostw.exe",
        "RuntimeBroker.exe",
        "SearchHost.exe",
        "StartMenuExperienceHost.exe",
        "ShellExperienceHost.exe",
        "TextInputHost.exe",
        "conhost.exe",
        "dllhost.exe",
        "MsMpEng.exe",
        "SecurityHealthService.exe",
        "spoolsv.exe",
        "audiodg.exe",
        "WUDFHost.exe",
        "consent.exe",
        "HomeGuard.Service.exe",
        "homeguard.exe",
        "HomeGuard.Helper.exe",
    };

    /// <summary>File names of protected processes, compared case-insensitively.</summary>
    public static IReadOnlySet<string> FileNames => s_fileNames;

    /// <summary>True when <paramref name="fileName"/> (a bare file name, no path) is protected.</summary>
    public static bool IsProtectedFileName(string fileName) => s_fileNames.Contains(fileName);
}
