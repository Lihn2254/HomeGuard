using HomeGuard.Core.Policies;
using HomeGuard.Core.Safety;

namespace HomeGuard.Core.Apps;

public enum AppVerdict
{
    /// <summary>No rule matches.</summary>
    Allow,

    /// <summary>A rule matches and the process is in scope: terminate it.</summary>
    Block,

    /// <summary>The process is protected or out of scope; <see cref="AppDecision.Match"/> may still be set.</summary>
    Exempt,
}

/// <summary>The outcome of evaluating one process against the app rules.</summary>
/// <param name="Verdict">What to do.</param>
/// <param name="Exemption">Why the process is exempt, or <see cref="AppExemption.None"/>.</param>
/// <param name="Match">
/// The matching rule. Also reported for elevated and admin processes, so logs can show that a rule
/// was deliberately not applied; protected and session-0 processes are not matched at all.
/// </param>
public sealed record AppDecision(AppVerdict Verdict, AppExemption Exemption, AppRuleMatch? Match)
{
    public static AppDecision Allowed { get; } = new(AppVerdict.Allow, AppExemption.None, null);
}

/// <summary>Combines the safety list, the enforcement scope (D2) and the rule matcher.</summary>
public sealed class AppBlockEvaluator
{
    private readonly ProtectedProcessGuard _guard;
    private readonly IExecutableInspector _inspector;

    public AppBlockEvaluator(ProtectedProcessGuard guard, IExecutableInspector inspector)
    {
        ArgumentNullException.ThrowIfNull(guard);
        ArgumentNullException.ThrowIfNull(inspector);
        _guard = guard;
        _inspector = inspector;
    }

    public AppDecision Evaluate(AppsSection apps, ProcessFacts process)
    {
        ArgumentNullException.ThrowIfNull(apps);
        ArgumentNullException.ThrowIfNull(process);

        if (_guard.IsProtected(process))
        {
            return new AppDecision(AppVerdict.Exempt, AppExemption.ProtectedProcess, null);
        }

        var exemption = EnforcementScope.Check(process);
        if (exemption == AppExemption.SystemSession)
        {
            // Services start often and are never enforced: skip matching (and hashing) entirely.
            return new AppDecision(AppVerdict.Exempt, exemption, null);
        }

        var match = AppRuleMatcher.FindMatch(apps.Blocked, process, _inspector);
        if (exemption != AppExemption.None)
        {
            return new AppDecision(AppVerdict.Exempt, exemption, match);
        }

        return match is null ? AppDecision.Allowed : new AppDecision(AppVerdict.Block, AppExemption.None, match);
    }
}
