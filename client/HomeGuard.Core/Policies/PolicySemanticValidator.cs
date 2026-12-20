using HomeGuard.Core.Safety;

namespace HomeGuard.Core.Policies;

/// <summary>
/// Checks a schema-valid policy for problems JSON Schema cannot express.
/// The hub (phase 2) must implement the same rules; the "invalid" fixtures cover them.
/// </summary>
internal static class PolicySemanticValidator
{
    public static IReadOnlyList<PolicyError> Validate(Policy policy)
    {
        var errors = new List<PolicyError>();
        CheckProtectedProcesses(policy, errors);
        CheckDuplicateDomains(policy, errors);
        return errors;
    }

    private static void CheckProtectedProcesses(Policy policy, List<PolicyError> errors)
    {
        for (var i = 0; i < policy.Apps.Blocked.Count; i++)
        {
            var match = policy.Apps.Blocked[i].Match;
            var path = $"/apps/blocked/{i}/match";

            if (match.OriginalFileName is { } fileName && ProtectedProcesses.IsProtectedFileName(fileName))
            {
                errors.Add(new PolicyError(
                    PolicyErrorKind.Semantic,
                    $"{path}/originalFileName",
                    $"'{fileName}' is a protected Windows or HomeGuard process and cannot be blocked."));
            }

            if (match.Publisher is { } publisher && ProtectedProcesses.IsProtectedPublisher(publisher))
            {
                errors.Add(new PolicyError(
                    PolicyErrorKind.Semantic,
                    $"{path}/publisher",
                    $"'{publisher}' signs Windows itself; a rule on it would block large parts of the system."));
            }

            if (match.PackageFamilyName is { } packageFamilyName
                && ProtectedProcesses.IsProtectedPackageFamilyName(packageFamilyName))
            {
                errors.Add(new PolicyError(
                    PolicyErrorKind.Semantic,
                    $"{path}/packageFamilyName",
                    $"'{packageFamilyName}' is part of the Windows shell and cannot be blocked."));
            }
        }
    }

    private static void CheckDuplicateDomains(Policy policy, List<PolicyError> errors)
    {
        var firstIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < policy.Web.BlockedDomains.Count; i++)
        {
            var domain = policy.Web.BlockedDomains[i].Domain;
            if (firstIndex.TryGetValue(domain, out var first))
            {
                errors.Add(new PolicyError(
                    PolicyErrorKind.Semantic,
                    $"/web/blockedDomains/{i}/domain",
                    $"'{domain}' is already listed at /web/blockedDomains/{first}. Merge the two rules."));
            }
            else
            {
                firstIndex[domain] = i;
            }
        }
    }
}
