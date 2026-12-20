using System.Text.Json;
using System.Text.Json.Serialization;

namespace HomeGuard.Core.Policies;

// C# view of schema/policy.schema.json (schema version 1). Property names map to camelCase JSON
// through PolicyJsonContext. Deserialization disallows unmapped members, so a schema property
// missing here fails the fixture tests instead of being silently dropped.

/// <summary>A complete, validated HomeGuard policy.</summary>
public sealed record Policy
{
    /// <summary>The only schema version this client understands.</summary>
    public const int CurrentSchemaVersion = 1;

    public required int SchemaVersion { get; init; }

    public required long PolicyVersion { get; init; }

    [JsonConverter(typeof(UtcTimestampConverter))]
    public required DateTimeOffset UpdatedAtUtc { get; init; }

    public required AppsSection Apps { get; init; }

    public required WebSection Web { get; init; }

    /// <summary>Reserved for phase 3; always null in schema version 1.</summary>
    public JsonElement? ScreenTime { get; init; }

    /// <summary>
    /// The policy in force before any valid policy has ever been loaded (decision D4): enforces nothing.
    /// Version 0 is below every real policy, which starts at 1.
    /// </summary>
    public static Policy Empty { get; } = new()
    {
        SchemaVersion = CurrentSchemaVersion,
        PolicyVersion = 0,
        UpdatedAtUtc = DateTimeOffset.UnixEpoch,
        Apps = new AppsSection { Blocked = [] },
        Web = new WebSection { BlockedDomains = [] },
    };
}

public sealed record AppsSection
{
    public required IReadOnlyList<AppRule> Blocked { get; init; }
}

/// <summary>Blocks a process when all of the non-null fields of <see cref="Match"/> match.</summary>
public sealed record AppRule
{
    public required string Label { get; init; }

    public required AppMatch Match { get; init; }
}

/// <summary>Match criteria for an app rule. At least one field is non-null (enforced by the schema).</summary>
public sealed record AppMatch
{
    /// <summary>OriginalFilename from the executable's version resource, compared case-insensitively.</summary>
    public string? OriginalFileName { get; init; }

    /// <summary>SHA-256 of the executable as hex, compared case-insensitively.</summary>
    public string? Sha256 { get; init; }

    /// <summary>Subject CN of the Authenticode signer.</summary>
    public string? Publisher { get; init; }

    /// <summary>Package family name of a Microsoft Store app.</summary>
    public string? PackageFamilyName { get; init; }
}

public sealed record WebSection
{
    public required IReadOnlyList<DomainRule> BlockedDomains { get; init; }
}

/// <summary>Blocks a domain, optionally its www. form, and an explicit list of subdomains.</summary>
/// <remarks>
/// Optional members are constructor parameters on purpose: System.Text.Json honours parameter
/// defaults, whereas a missing init-only property would be set to default(T), turning an omitted
/// includeWww into false.
/// </remarks>
/// <param name="Domain">Lower-case ASCII host name (punycode for international names).</param>
/// <param name="IncludeWww">Also block www.&lt;domain&gt;. Defaults to true.</param>
/// <param name="Subdomains">Extra single labels to block as &lt;label&gt;.&lt;domain&gt;.</param>
[method: JsonConstructor]
public sealed record DomainRule(string Domain, bool IncludeWww = true, IReadOnlyList<string>? Subdomains = null)
{
    public IReadOnlyList<string> Subdomains { get; init; } = Subdomains ?? [];
}
