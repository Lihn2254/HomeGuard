namespace HomeGuard.Core.Policies;

/// <summary>Where the policy currently in force came from.</summary>
public enum PolicySource
{
    /// <summary>No valid policy was ever loaded; <see cref="Policy.Empty"/> is in force (decision D4).</summary>
    None,

    /// <summary>Loaded from policy.json.</summary>
    PolicyFile,

    /// <summary>policy.json was invalid at start-up, so the last-known-good copy is in force.</summary>
    LastKnownGood,
}

/// <summary>Result of <see cref="PolicyStore.Initialize"/> or <see cref="PolicyStore.Reload"/>.</summary>
/// <param name="Changed">True when the policy in force was replaced.</param>
/// <param name="Policy">The policy in force after the operation.</param>
/// <param name="Source">Where <paramref name="Policy"/> came from.</param>
/// <param name="Errors">Why policy.json was rejected; empty if it loaded (or was unchanged).</param>
/// <param name="Warnings">Non-fatal problems, e.g. the last-known-good copy could not be written.</param>
public sealed record PolicyUpdateResult(
    bool Changed,
    Policy Policy,
    PolicySource Source,
    IReadOnlyList<PolicyError> Errors,
    IReadOnlyList<string> Warnings);

/// <summary>Raised after the policy in force has been replaced.</summary>
public sealed class PolicyChangedEventArgs(Policy policy, PolicySource source) : EventArgs
{
    public Policy Policy { get; } = policy;

    public PolicySource Source { get; } = source;
}

/// <summary>
/// Owns the policy in force. Loads policy.json from the data directory, falls back to the
/// last-known-good copy (policy.lkg.json) at start-up, and never replaces a working policy
/// with an invalid one (overview principle 6, "fail safe"). Thread-safe.
/// </summary>
public sealed class PolicyStore
{
    public const string PolicyFileName = "policy.json";
    public const string LastKnownGoodFileName = "policy.lkg.json";

    private readonly Lock _gate = new();
    private readonly TimeProvider _time;
    private volatile Snapshot _current = new(Policy.Empty, PolicySource.None, null, [], null);

    public PolicyStore(string dataDirectory, TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        PolicyFilePath = Path.Combine(dataDirectory, PolicyFileName);
        LastKnownGoodFilePath = Path.Combine(dataDirectory, LastKnownGoodFileName);
    }

    /// <summary>Raised after the policy in force changes. Handlers run on the caller's thread; keep them short.</summary>
    public event EventHandler<PolicyChangedEventArgs>? PolicyChanged;

    public string PolicyFilePath { get; }

    public string LastKnownGoodFilePath { get; }

    /// <summary>The policy in force. Never null; <see cref="Policy.Empty"/> until something valid loads.</summary>
    public Policy Current => _current.Policy;

    public PolicySource CurrentSource => _current.Source;

    /// <summary>When the policy in force was put in force by this instance; null while it is <see cref="Policy.Empty"/>.</summary>
    public DateTimeOffset? CurrentLoadedAtUtc => _current.LoadedAtUtc;

    /// <summary>Errors from the most recent load attempt of policy.json; empty if it succeeded.</summary>
    public IReadOnlyList<PolicyError> LastErrors => _current.LastErrors;

    /// <summary>
    /// Start-up load: policy.json, else the last-known-good copy, else the empty policy.
    /// Call once before enforcement starts.
    /// </summary>
    public PolicyUpdateResult Initialize()
    {
        PolicyUpdateResult result;
        lock (_gate)
        {
            var warnings = new List<string>();
            var primary = PolicyLoader.LoadFile(PolicyFilePath, out var bytes);
            if (primary.IsValid)
            {
                SaveLastKnownGood(bytes!, warnings);
                result = Apply(new Snapshot(primary.Policy, PolicySource.PolicyFile, bytes, [], null), warnings);
            }
            else
            {
                var fallback = PolicyLoader.LoadFile(LastKnownGoodFilePath, out var lkgBytes);
                if (fallback.IsValid)
                {
                    warnings.Add($"{PolicyFileName} is invalid; using the last-known-good copy (version {fallback.Policy.PolicyVersion}).");
                    result = Apply(new Snapshot(fallback.Policy, PolicySource.LastKnownGood, lkgBytes, primary.Errors, null), warnings);
                }
                else
                {
                    warnings.Add($"No valid policy or last-known-good copy; nothing is enforced. Last-known-good: {string.Join("; ", fallback.Errors)}");
                    result = Apply(new Snapshot(Policy.Empty, PolicySource.None, null, primary.Errors, null), warnings);
                }
            }
        }

        RaiseIfChanged(result);
        return result;
    }

    /// <summary>
    /// Re-reads policy.json. A valid, different policy replaces the current one and becomes the new
    /// last-known-good copy; an invalid one is reported and the current policy stays in force.
    /// </summary>
    public PolicyUpdateResult Reload()
    {
        PolicyUpdateResult result;
        lock (_gate)
        {
            var warnings = new List<string>();
            var current = _current;
            var loaded = PolicyLoader.LoadFile(PolicyFilePath, out var bytes);
            if (!loaded.IsValid)
            {
                _current = current with { LastErrors = loaded.Errors };
                result = new PolicyUpdateResult(false, current.Policy, current.Source, loaded.Errors, warnings);
            }
            else if (current.Source == PolicySource.PolicyFile && SameBytes(current.Bytes, bytes))
            {
                _current = current with { LastErrors = [] };
                result = new PolicyUpdateResult(false, current.Policy, current.Source, [], warnings);
            }
            else
            {
                SaveLastKnownGood(bytes!, warnings);
                result = Apply(new Snapshot(loaded.Policy, PolicySource.PolicyFile, bytes, [], null), warnings);
            }
        }

        RaiseIfChanged(result);
        return result;
    }

    private PolicyUpdateResult Apply(Snapshot next, List<string> warnings)
    {
        var previous = _current;
        var changed = previous.Source != next.Source || !SameBytes(previous.Bytes, next.Bytes);
        var loadedAt = next.Source == PolicySource.None ? null : changed ? _time.GetUtcNow() : previous.LoadedAtUtc;
        _current = next with { LoadedAtUtc = loadedAt };
        return new PolicyUpdateResult(changed, next.Policy, next.Source, next.LastErrors, warnings);
    }

    private static bool SameBytes(byte[]? a, byte[]? b) =>
        a is null || b is null ? a is null && b is null : a.AsSpan().SequenceEqual(b);

    private void RaiseIfChanged(PolicyUpdateResult result)
    {
        if (result.Changed)
        {
            PolicyChanged?.Invoke(this, new PolicyChangedEventArgs(result.Policy, result.Source));
        }
    }

    private void SaveLastKnownGood(byte[] bytes, List<string> warnings)
    {
        try
        {
            if (File.Exists(LastKnownGoodFilePath)
                && File.ReadAllBytes(LastKnownGoodFilePath).AsSpan().SequenceEqual(bytes))
            {
                return;
            }

            AtomicFile.WriteAllBytes(LastKnownGoodFilePath, bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warnings.Add($"Could not update {LastKnownGoodFileName}: {ex.Message}");
        }
    }

    private sealed record Snapshot(Policy Policy, PolicySource Source, byte[]? Bytes, IReadOnlyList<PolicyError> LastErrors, DateTimeOffset? LoadedAtUtc);
}
