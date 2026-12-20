namespace HomeGuard.Core.Apps;

/// <summary>Why a process is not subject to app rules.</summary>
public enum AppExemption
{
    None,

    /// <summary>On the hard-coded safety list (<see cref="Safety.ProtectedProcessGuard"/>).</summary>
    ProtectedProcess,

    /// <summary>Runs in session 0 (services), not in a user's interactive session.</summary>
    SystemSession,

    /// <summary>Runs with an elevated token.</summary>
    Elevated,

    /// <summary>Owned by a member of the Administrators group.</summary>
    Administrator,
}

/// <summary>
/// Decision D2: app rules apply only to processes in an interactive session whose owner is not
/// elevated and not an administrator, so a rule can never lock the admin account out.
/// </summary>
public static class EnforcementScope
{
    public static AppExemption Check(ProcessFacts process)
    {
        ArgumentNullException.ThrowIfNull(process);

        if (process.SessionId == 0)
        {
            return AppExemption.SystemSession;
        }

        if (process.IsElevated)
        {
            return AppExemption.Elevated;
        }

        return process.IsAdminMember ? AppExemption.Administrator : AppExemption.None;
    }
}
