using HomeGuard.Core.Policies;

namespace HomeGuard.Core.Web;

/// <summary>
/// Turns the web rules into hosts-file entries. The hosts file has no wildcards, so each domain is
/// expanded into the names to block: the domain, its www. form and each listed subdomain.
/// </summary>
public static class HostsSectionRenderer
{
    public const string IPv4Sink = "0.0.0.0";
    public const string IPv6Sink = "::";

    /// <summary>The host names to block, lower-case, sorted and without duplicates.</summary>
    public static IReadOnlyList<string> RenderNames(WebSection web)
    {
        ArgumentNullException.ThrowIfNull(web);

        var names = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var rule in web.BlockedDomains)
        {
            var domain = rule.Domain.ToLowerInvariant();
            names.Add(domain);

            if (rule.IncludeWww && !domain.StartsWith("www.", StringComparison.Ordinal))
            {
                names.Add("www." + domain);
            }

            foreach (var subdomain in rule.Subdomains)
            {
                names.Add(subdomain.ToLowerInvariant() + "." + domain);
            }
        }

        return [.. names];
    }

    /// <summary>The section's lines: every name mapped to both the IPv4 and the IPv6 sink.</summary>
    public static IReadOnlyList<string> RenderLines(IReadOnlyList<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);

        var lines = new List<string>(names.Count * 2);
        foreach (var name in names)
        {
            lines.Add($"{IPv4Sink} {name}");
            lines.Add($"{IPv6Sink} {name}");
        }

        return lines;
    }

    public static IReadOnlyList<string> RenderLines(WebSection web) => RenderLines(RenderNames(web));
}
