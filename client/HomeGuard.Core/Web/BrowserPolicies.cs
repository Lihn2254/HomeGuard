namespace HomeGuard.Core.Web;

/// <summary>The type of a managed registry value.</summary>
public enum PolicyValueKind
{
    /// <summary>REG_SZ.</summary>
    Text,
    /// <summary>REG_DWORD.</summary>
    DWord,
}

/// <summary>A machine-wide browser policy value that HomeGuard sets under HKLM.</summary>
/// <param name="Browser">For logs.</param>
/// <param name="Key">Path below HKEY_LOCAL_MACHINE.</param>
/// <param name="Name">Value name.</param>
/// <param name="Kind">REG_SZ (Text) or REG_DWORD.</param>
/// <param name="Value">A string for <see cref="PolicyValueKind.Text"/>, an int for <see cref="PolicyValueKind.DWord"/>.</param>
public sealed record BrowserPolicyValue(string Browser, string Key, string Name, PolicyValueKind Kind, object Value);

/// <summary>
/// Policies that stop browsers from resolving names with their own encrypted DNS (DoH), which
/// would bypass the hosts file. Re-verify after major browser updates: policy names can change.
/// </summary>
public static class BrowserPolicies
{
    /// <summary>Nothing above this key is ever created or deleted.</summary>
    public const string PoliciesRoot = @"SOFTWARE\Policies";

    public static IReadOnlyList<BrowserPolicyValue> All { get; } =
    [
        new("Chrome", @"SOFTWARE\Policies\Google\Chrome", "DnsOverHttpsMode", PolicyValueKind.Text, "off"),
        new("Edge", @"SOFTWARE\Policies\Microsoft\Edge", "DnsOverHttpsMode", PolicyValueKind.Text, "off"),
        new("Brave", @"SOFTWARE\Policies\BraveSoftware\Brave", "DnsOverHttpsMode", PolicyValueKind.Text, "off"),
        new("Firefox", @"SOFTWARE\Policies\Mozilla\Firefox\DNSOverHTTPS", "Enabled", PolicyValueKind.DWord, 0),
        new("Firefox", @"SOFTWARE\Policies\Mozilla\Firefox\DNSOverHTTPS", "Locked", PolicyValueKind.DWord, 1),
    ];
}
