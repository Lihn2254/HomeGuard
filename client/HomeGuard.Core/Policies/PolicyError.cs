namespace HomeGuard.Core.Policies;

/// <summary>Which stage of loading rejected the policy.</summary>
public enum PolicyErrorKind
{
    /// <summary>The file could not be read (missing, locked, too large).</summary>
    Io,

    /// <summary>The bytes are not strict, well-formed JSON.</summary>
    Parse,

    /// <summary>The JSON does not satisfy schema/policy.schema.json.</summary>
    Schema,

    /// <summary>Schema-valid, but breaks a rule the schema cannot express (duplicates, protected processes).</summary>
    Semantic,
}

/// <summary>One reason a policy was rejected.</summary>
/// <param name="Kind">The loading stage that failed.</param>
/// <param name="Path">JSON Pointer to the offending value (RFC 6901), or "" for the whole document.</param>
/// <param name="Message">Human-readable explanation.</param>
public sealed record PolicyError(PolicyErrorKind Kind, string Path, string Message)
{
    public override string ToString() =>
        Path.Length == 0 ? $"[{Kind}] {Message}" : $"[{Kind}] {Path}: {Message}";
}
