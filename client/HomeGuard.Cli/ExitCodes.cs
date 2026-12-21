namespace HomeGuard.Cli;

/// <summary>Process exit codes of homeguard.exe, for scripts (the M8 installer checks them).</summary>
internal static class ExitCodes
{
    public const int Success = 0;

    /// <summary>Invalid policy, rejected request or bad command line.</summary>
    public const int Failure = 1;

    /// <summary>The service is not running or did not answer.</summary>
    public const int ServiceUnreachable = 2;

    /// <summary>Not an elevated administrator.</summary>
    public const int AccessDenied = 3;
}
