namespace HomeGuard.Core.Apps;

/// <summary>
/// What the service knows about a running process when it decides whether to block it.
/// Facts read from the executable file (original file name, hash, publisher) are not here:
/// they are gathered lazily through <see cref="IExecutableInspector"/>, and only when a rule needs them.
/// </summary>
public sealed record ProcessFacts
{
    public required int ProcessId { get; init; }

    /// <summary>Full Win32 path of the process image, e.g. <c>C:\Games\game.exe</c>.</summary>
    public required string ImagePath { get; init; }

    /// <summary>Package family name for a packaged (Microsoft Store) app, otherwise null.</summary>
    public string? PackageFamilyName { get; init; }

    /// <summary>Terminal Services session. 0 is the services session (decision D2: never enforced).</summary>
    public required int SessionId { get; init; }

    /// <summary>The process token is elevated (UAC "Run as administrator").</summary>
    public required bool IsElevated { get; init; }

    /// <summary>
    /// The process owner belongs to the local Administrators group, including through a
    /// UAC-filtered token where the group is present but deny-only.
    /// </summary>
    public required bool IsAdminMember { get; init; }
}
