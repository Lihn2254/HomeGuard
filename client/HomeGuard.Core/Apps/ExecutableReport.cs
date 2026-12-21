using HomeGuard.Core.Policies;
using HomeGuard.Core.Safety;

namespace HomeGuard.Core.Apps;

/// <summary>
/// What <c>homeguard inspect</c> shows for an executable: the values an app rule can match on,
/// as the service will see them, and a suggested rule (decision D1).
/// </summary>
public sealed record ExecutableReport
{
    /// <summary>The schema's limit on a rule label.</summary>
    public const int MaxLabelLength = 100;

    public required string Path { get; init; }

    /// <summary>The value an originalFileName rule is compared with (".mui" stripped, or the file name; see <see cref="OriginalFileNameIsFallback"/>).</summary>
    public string? OriginalFileName { get; init; }

    /// <summary>True when the executable has no OriginalFilename and the file's own name is used (decision D3).</summary>
    public bool OriginalFileNameIsFallback { get; init; }

    public string? Sha256 { get; init; }

    /// <summary>Subject CN of the embedded Authenticode signer; null without an embedded signature.</summary>
    public string? Publisher { get; init; }

    /// <summary>Derived from the install folder; null if the file is not inside a Store package.</summary>
    public string? PackageFamilyName { get; init; }

    /// <summary>A rule to paste into policy.json; null when HomeGuard would refuse every possible rule.</summary>
    public AppRule? SuggestedRule { get; init; }

    /// <summary>Why some fields cannot or should not be used in a rule.</summary>
    public required IReadOnlyList<string> Notes { get; init; }

    /// <summary>
    /// Builds the report. Preference for the suggested rule: package family name (Store apps), then
    /// original file name, then SHA-256. A publisher rule is never suggested: it blocks everything a
    /// vendor signs, which is rarely what is wanted.
    /// </summary>
    /// <param name="path">Full path of the executable.</param>
    /// <param name="inspector">Reads version info, hash and signature.</param>
    /// <param name="label">Label for the suggested rule, e.g. the file description; defaults to the file name.</param>
    public static ExecutableReport Create(string path, IExecutableInspector inspector, string? label = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(inspector);

        var facts = new ExecutableFacts(path, inspector);
        var (originalFileName, fallback) = facts.OriginalFileName;
        var sha256 = facts.Sha256;
        var publisher = facts.Publisher;
        PackagePaths.TryGetPackageFamilyName(path, out var packageFamilyName);

        var notes = new List<string>();
        var protectedFileName = originalFileName is not null && ProtectedProcesses.IsProtectedFileName(originalFileName);
        var protectedPackage = packageFamilyName is not null && ProtectedProcesses.IsProtectedPackageFamilyName(packageFamilyName);

        if (protectedFileName || protectedPackage)
        {
            notes.Add("This is a protected Windows or HomeGuard program: HomeGuard rejects rules naming it and never closes it.");
        }

        if (publisher is not null && ProtectedProcesses.IsProtectedPublisher(publisher))
        {
            notes.Add($"'{publisher}' signs Windows itself: a publisher rule on it is rejected.");
        }
        else if (publisher is null)
        {
            notes.Add("No embedded signature, so there is no publisher to match. (Windows and Store files are usually catalog-signed, which publisher rules do not use.)");
        }

        if (fallback)
        {
            notes.Add("No OriginalFilename in the version info: an originalFileName rule matches the file's own name, so renaming the file defeats it.");
        }

        if (packageFamilyName is not null)
        {
            notes.Add("The package family name was derived from the install folder; confirm it with Get-AppxPackage.");
        }

        AppMatch? match = null;
        if (packageFamilyName is not null && !protectedPackage && !protectedFileName)
        {
            match = new AppMatch { PackageFamilyName = packageFamilyName };
        }
        else if (originalFileName is not null && !fallback && !protectedFileName && !protectedPackage)
        {
            match = new AppMatch { OriginalFileName = originalFileName };
        }
        else if (sha256 is not null && !protectedFileName && !protectedPackage)
        {
            match = new AppMatch { Sha256 = sha256 };
            notes.Add("Suggesting a sha256 rule: it stops matching after every update of the program.");
        }

        var ruleLabel = string.IsNullOrWhiteSpace(label) ? System.IO.Path.GetFileNameWithoutExtension(path) : label.Trim();
        if (ruleLabel.Length > MaxLabelLength)
        {
            ruleLabel = ruleLabel[..MaxLabelLength].TrimEnd();
        }

        return new ExecutableReport
        {
            Path = path,
            OriginalFileName = originalFileName,
            OriginalFileNameIsFallback = fallback,
            Sha256 = sha256,
            Publisher = publisher,
            PackageFamilyName = packageFamilyName,
            SuggestedRule = match is null ? null : new AppRule { Label = ruleLabel, Match = match },
            Notes = notes,
        };
    }
}
