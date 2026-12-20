namespace HomeGuard.Service.Configuration;

/// <summary>
/// Service settings from the "HomeGuard" section of appsettings.json. These describe how the
/// service runs; what it enforces comes from the policy file. Read once at start-up: restart the
/// service after changing them.
/// </summary>
public sealed class HomeGuardOptions
{
    public const string SectionName = "HomeGuard";

    /// <summary>Folder holding policy.json, policy.lkg.json, state.json and logs\. Environment variables are expanded.</summary>
    public string DataDirectory { get; set; } = @"%ProgramData%\HomeGuard";

    /// <summary>The hosts file the web blocker manages (M5). Overridable so tests can use a scratch copy.</summary>
    public string HostsFilePath { get; set; } = @"%SystemRoot%\System32\drivers\etc\hosts";

    /// <summary>Log what would be blocked or written, without killing processes or changing system files.</summary>
    public bool DryRun { get; set; }

    /// <summary>
    /// Outside a Windows service (e.g. dotnet run), DryRun is forced on unless this is true.
    /// Protects the development machine; only set it inside the test VM.
    /// </summary>
    public bool AllowConsoleEnforcement { get; set; }

    /// <summary>Wait after the last change notification before re-reading policy.json.</summary>
    public int PolicyReloadDebounceMilliseconds { get; set; } = 500;

    /// <summary>Backstop re-read of policy.json in case a file change notification is missed.</summary>
    public int PolicyRecheckIntervalSeconds { get; set; } = 60;

    /// <summary>App blocker safety-net sweep of running processes (M4).</summary>
    public int ProcessSweepIntervalSeconds { get; set; } = 15;

    /// <summary>Web blocker check of the hosts file and browser policies (M5, M6).</summary>
    public int HostsCheckIntervalSeconds { get; set; } = 60;

    /// <summary>Days of daily log files to keep.</summary>
    public int LogRetentionDays { get; set; } = 14;

    public string LogDirectory => Path.Combine(DataDirectory, "logs");

    /// <summary>Expands environment variables and makes paths absolute. Call once after binding.</summary>
    public HomeGuardOptions Normalize()
    {
        DataDirectory = Path.GetFullPath(Environment.ExpandEnvironmentVariables(DataDirectory));
        HostsFilePath = Path.GetFullPath(Environment.ExpandEnvironmentVariables(HostsFilePath));
        return this;
    }

    /// <summary>
    /// Forces <see cref="DryRun"/> when running interactively without explicit permission.
    /// Returns true if it changed the setting, so the caller can log it.
    /// </summary>
    public bool ApplyConsoleSafety(bool isWindowsService)
    {
        if (isWindowsService || DryRun || AllowConsoleEnforcement)
        {
            return false;
        }

        DryRun = true;
        return true;
    }

    /// <summary>Returns a description of every invalid setting; empty when all are valid.</summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(DataDirectory))
        {
            errors.Add($"{nameof(DataDirectory)} is required.");
        }

        if (string.IsNullOrWhiteSpace(HostsFilePath))
        {
            errors.Add($"{nameof(HostsFilePath)} is required.");
        }

        CheckRange(errors, nameof(PolicyReloadDebounceMilliseconds), PolicyReloadDebounceMilliseconds, 0, 10_000);
        CheckRange(errors, nameof(PolicyRecheckIntervalSeconds), PolicyRecheckIntervalSeconds, 5, 3600);
        CheckRange(errors, nameof(ProcessSweepIntervalSeconds), ProcessSweepIntervalSeconds, 1, 600);
        CheckRange(errors, nameof(HostsCheckIntervalSeconds), HostsCheckIntervalSeconds, 5, 3600);
        CheckRange(errors, nameof(LogRetentionDays), LogRetentionDays, 1, 365);
        return errors;
    }

    private static void CheckRange(List<string> errors, string name, int value, int min, int max)
    {
        if (value < min || value > max)
        {
            errors.Add($"{name} must be between {min} and {max} (was {value}).");
        }
    }
}
