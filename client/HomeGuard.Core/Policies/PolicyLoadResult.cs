using System.Diagnostics.CodeAnalysis;

namespace HomeGuard.Core.Policies;

/// <summary>Outcome of loading a policy: either a policy or at least one error, never both.</summary>
public sealed class PolicyLoadResult
{
    private PolicyLoadResult(Policy? policy, IReadOnlyList<PolicyError> errors)
    {
        Policy = policy;
        Errors = errors;
    }

    /// <summary>The loaded policy, when <see cref="IsValid"/> is true.</summary>
    public Policy? Policy { get; }

    /// <summary>Why the policy was rejected; empty when <see cref="IsValid"/> is true.</summary>
    public IReadOnlyList<PolicyError> Errors { get; }

    [MemberNotNullWhen(true, nameof(Policy))]
    public bool IsValid => Policy is not null;

    public static PolicyLoadResult Success(Policy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        return new PolicyLoadResult(policy, []);
    }

    public static PolicyLoadResult Failure(IReadOnlyList<PolicyError> errors)
    {
        ArgumentNullException.ThrowIfNull(errors);
        if (errors.Count == 0)
        {
            throw new ArgumentException("A failed result needs at least one error.", nameof(errors));
        }

        return new PolicyLoadResult(null, errors);
    }

    public static PolicyLoadResult Failure(PolicyError error) => Failure([error]);
}
