using HomeGuard.Core.Policies;

namespace HomeGuard.Core.Apps;

/// <summary>
/// Matches processes against app rules (overview section 3.4): a rule matches when all of its
/// non-null fields match, and a process is blocked when any rule matches. All comparisons are
/// case-insensitive. Cheap fields are compared first, so a file is only hashed or its signature
/// read when every other field of the rule already matched.
/// </summary>
public static class AppRuleMatcher
{
    /// <summary>The first rule that matches <paramref name="process"/>, or null.</summary>
    public static AppRuleMatch? FindMatch(
        IReadOnlyList<AppRule> rules,
        ProcessFacts process,
        IExecutableInspector inspector)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(process);
        ArgumentNullException.ThrowIfNull(inspector);

        if (rules.Count == 0)
        {
            return null;
        }

        var file = new ExecutableFacts(process.ImagePath, inspector);
        for (var i = 0; i < rules.Count; i++)
        {
            if (TryMatch(rules[i].Match, process, file, out var fields, out var usedFallback))
            {
                return new AppRuleMatch(rules[i], i, fields, usedFallback);
            }
        }

        return null;
    }

    internal static bool TryMatch(
        AppMatch match,
        ProcessFacts process,
        ExecutableFacts file,
        out AppMatchFields fields,
        out bool usedFallback)
    {
        fields = AppMatchFields.None;
        usedFallback = false;

        if (match.PackageFamilyName is { } packageFamilyName)
        {
            if (!EqualsIgnoreCase(process.PackageFamilyName, packageFamilyName))
            {
                return false;
            }

            fields |= AppMatchFields.PackageFamilyName;
        }

        if (match.OriginalFileName is { } originalFileName)
        {
            var (actual, fallback) = file.OriginalFileName;
            if (!EqualsIgnoreCase(actual, originalFileName))
            {
                return false;
            }

            fields |= AppMatchFields.OriginalFileName;
            usedFallback = fallback;
        }

        if (match.Publisher is { } publisher)
        {
            if (!EqualsIgnoreCase(file.Publisher, publisher))
            {
                return false;
            }

            fields |= AppMatchFields.Publisher;
        }

        if (match.Sha256 is { } sha256)
        {
            if (!EqualsIgnoreCase(file.Sha256, sha256))
            {
                return false;
            }

            fields |= AppMatchFields.Sha256;
        }

        // A match with no fields cannot pass the schema; never let it match everything.
        return fields != AppMatchFields.None;
    }

    private static bool EqualsIgnoreCase(string? actual, string expected) =>
        actual is not null && string.Equals(actual.Trim(), expected.Trim(), StringComparison.OrdinalIgnoreCase);
}
