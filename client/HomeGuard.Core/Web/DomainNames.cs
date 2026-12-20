using System.Globalization;
using System.Text.RegularExpressions;

namespace HomeGuard.Core.Web;

/// <summary>
/// Host name rules shared by policy validation and tools. Policies store names in canonical
/// form (lower-case ASCII, punycode for international names); <see cref="TryNormalize"/> turns
/// what a person types into that form, e.g. for the CLI.
/// </summary>
public static partial class DomainNames
{
    private static readonly IdnMapping s_idn = new() { AllowUnassigned = false, UseStd3AsciiRules = true };

    /// <summary>True when <paramref name="value"/> is a canonical host name as the schema requires.</summary>
    public static bool IsCanonical(string? value) =>
        value is { Length: > 0 and <= 253 } && HostNamePattern().IsMatch(value);

    /// <summary>True when <paramref name="value"/> is a single canonical DNS label (for subdomains).</summary>
    public static bool IsCanonicalLabel(string? value) =>
        value is { Length: > 0 } && LabelPattern().IsMatch(value);

    /// <summary>
    /// Converts user input such as " Bücher.Example. " to canonical form ("xn--bcher-kva.example").
    /// Rejects anything with a scheme, path, port or wildcard rather than guessing.
    /// </summary>
    public static bool TryNormalize(string? input, out string normalized)
    {
        normalized = "";
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        var candidate = input.Trim();
        if (candidate.EndsWith('.'))
        {
            candidate = candidate[..^1];
        }

        string ascii;
        try
        {
            ascii = s_idn.GetAscii(candidate).ToLowerInvariant();
        }
        catch (ArgumentException)
        {
            return false;
        }

        if (!IsCanonical(ascii))
        {
            return false;
        }

        normalized = ascii;
        return true;
    }

    // Keep in step with $defs/hostName and $defs/dnsLabel in schema/policy.schema.json.
    [GeneratedRegex("^(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\\.)+(?:[a-z]{2,63}|xn--[a-z0-9-]{1,59})$", RegexOptions.CultureInvariant)]
    private static partial Regex HostNamePattern();

    [GeneratedRegex("^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$", RegexOptions.CultureInvariant)]
    private static partial Regex LabelPattern();
}
