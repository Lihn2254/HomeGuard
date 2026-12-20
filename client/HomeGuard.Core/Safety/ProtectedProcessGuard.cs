using HomeGuard.Core.Apps;

namespace HomeGuard.Core.Safety;

/// <summary>Folders that make a protected file name genuine.</summary>
/// <param name="WindowsDirectory">%windir%, e.g. C:\Windows.</param>
/// <param name="DefenderDirectories">Microsoft Defender's program and platform folders.</param>
/// <param name="HomeGuardDirectory">HomeGuard's install folder.</param>
public sealed record ProtectedPaths(
    string WindowsDirectory,
    IReadOnlyList<string> DefenderDirectories,
    string HomeGuardDirectory)
{
    /// <summary>The folders on this machine; <paramref name="homeGuardDirectory"/> is usually AppContext.BaseDirectory.</summary>
    public static ProtectedPaths ForThisMachine(string homeGuardDirectory) => new(
        Environment.GetFolderPath(Environment.SpecialFolder.Windows),
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Microsoft", "Windows Defender"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windows Defender"),
        ],
        homeGuardDirectory);
}

/// <summary>
/// Runtime safety net: decides whether a process must never be terminated, regardless of policy.
/// A process is protected when it is the System or Idle process, has no known image, runs a
/// protected package, or has a protected file name <em>and</em> lives in the folder expected for it.
/// </summary>
public sealed class ProtectedProcessGuard
{
    private const int IdleProcessId = 0;
    private const int SystemProcessId = 4;

    private readonly string _windows;
    private readonly string[] _defender;
    private readonly string _homeGuard;

    public ProtectedProcessGuard(ProtectedPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        _windows = NormalizeDirectory(paths.WindowsDirectory);
        _defender = [.. paths.DefenderDirectories.Select(NormalizeDirectory)];
        _homeGuard = NormalizeDirectory(paths.HomeGuardDirectory);
    }

    public bool IsProtected(ProcessFacts process)
    {
        ArgumentNullException.ThrowIfNull(process);

        if (process.PackageFamilyName is { } packageFamilyName
            && ProtectedProcesses.IsProtectedPackageFamilyName(packageFamilyName))
        {
            return true;
        }

        return IsProtected(process.ProcessId, process.ImagePath);
    }

    public bool IsProtected(int processId, string? imagePath)
    {
        if (processId is IdleProcessId or SystemProcessId)
        {
            return true;
        }

        // Without an image there is nothing to identify the process by: fail safe, never kill it.
        if (string.IsNullOrWhiteSpace(imagePath) || NormalizePath(imagePath) is not { } fullPath)
        {
            return true;
        }

        var fileName = Path.GetFileName(fullPath);
        if (!ProtectedProcesses.TryGetLocation(fileName, out var location))
        {
            return false;
        }

        return location switch
        {
            ProtectedLocation.Windows => IsUnder(fullPath, _windows),
            ProtectedLocation.Defender => _defender.Any(d => IsUnder(fullPath, d)),
            ProtectedLocation.HomeGuard => IsUnder(fullPath, _homeGuard),
            _ => false,
        };
    }

    private static bool IsUnder(string fullPath, string directory) =>
        directory.Length > 0 && fullPath.StartsWith(directory, StringComparison.OrdinalIgnoreCase);

    private static string NormalizeDirectory(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || NormalizePath(directory) is not { } full)
        {
            return string.Empty;
        }

        return Path.EndsInDirectorySeparator(full) ? full : full + Path.DirectorySeparatorChar;
    }

    /// <summary>Full path without "\\?\" prefixes or ".." segments, or null if it is not a valid path.</summary>
    private static string? NormalizePath(string path)
    {
        var trimmed = path.Trim().Replace('/', '\\');
        if (trimmed.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = @"\\" + trimmed[8..];
        }
        else if (trimmed.StartsWith(@"\\?\", StringComparison.Ordinal) || trimmed.StartsWith(@"\??\", StringComparison.Ordinal))
        {
            trimmed = trimmed[4..];
        }

        if (!Path.IsPathFullyQualified(trimmed))
        {
            return null;
        }

        try
        {
            return Path.GetFullPath(trimmed);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }
}
