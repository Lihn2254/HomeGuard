namespace HomeGuard.Core.Apps;

/// <summary>The fields of an <see cref="Policies.AppMatch"/> that took part in a match.</summary>
[Flags]
public enum AppMatchFields
{
    None = 0,
    OriginalFileName = 1,
    Sha256 = 2,
    Publisher = 4,
    PackageFamilyName = 8,
}

/// <summary>A rule that matched a process.</summary>
/// <param name="Rule">The matching rule.</param>
/// <param name="RuleIndex">Its index in <c>apps.blocked</c>, for logs.</param>
/// <param name="MatchedFields">The rule's non-null fields; all of them matched.</param>
/// <param name="UsedFileNameFallback">
/// True when the executable has no OriginalFilename in its version info and the image's file name
/// was compared instead (decision D3).
/// </param>
public sealed record AppRuleMatch(
    Policies.AppRule Rule,
    int RuleIndex,
    AppMatchFields MatchedFields,
    bool UsedFileNameFallback);
