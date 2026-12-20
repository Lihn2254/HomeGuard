using System.Text.Json;
using Json.Schema;

namespace HomeGuard.Core.Policies;

/// <summary>Validates JSON against schema/policy.schema.json, which is embedded in this assembly.</summary>
internal static class PolicySchema
{
    private const string ResourceName = "HomeGuard.Core.policy.schema.json";

    private static readonly Lazy<JsonSchema> s_schema = new(Build);

    private static readonly EvaluationOptions s_options = new()
    {
        OutputFormat = OutputFormat.List,
        RequireFormatValidation = true,
        IncludeApplicatorErrors = true,
    };

    // Applicator keywords whose errors only summarise failures already reported on child values.
    private static readonly HashSet<string> s_summaryKeywords = new(StringComparer.Ordinal)
    {
        "properties", "items", "prefixItems", "$ref", "allOf", "additionalProperties",
    };

    // Plain-language hints for values whose pattern/format errors are otherwise just "does not match".
    // Keyed by the property name at the end of the JSON Pointer ("subdomains" covers its items).
    private static readonly Dictionary<string, string> s_formatHints = new(StringComparer.Ordinal)
    {
        ["updatedAtUtc"] = "Use a UTC timestamp ending in Z, e.g. 2026-12-19T10:00:00Z.",
        ["label"] = "Use a non-blank name of up to 100 characters.",
        ["originalFileName"] = "Use a bare file name ending in .exe, e.g. game.exe (no folder).",
        ["sha256"] = "Use the 64-character hex SHA-256 of the file (Get-FileHash).",
        ["publisher"] = "Use the signer's name as shown on the file's Digital Signatures tab.",
        ["packageFamilyName"] = "Use the form Name_publisherid, e.g. Contoso.App_8wekyb3d8bbwe (Get-AppxPackage).",
        ["domain"] = "Use a bare lower-case host name such as example.com: no https://, path, port or *; punycode (xn--) for international names.",
        ["subdomains"] = "Use single lower-case labels such as m or cdn, without dots.",
    };

    /// <summary>The raw schema text, for tools that need it (e.g. the CLI or tests).</summary>
    public static string ReadText()
    {
        using var stream = OpenResource();
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    /// <summary>Returns one error per failing value; an empty list means the instance is valid.</summary>
    public static IReadOnlyList<PolicyError> Validate(JsonElement instance)
    {
        var results = s_schema.Value.Evaluate(instance, s_options);
        if (results.IsValid)
        {
            return [];
        }

        var errors = new List<PolicyError>();
        var summaries = new List<PolicyError>();
        var seen = new HashSet<(string, string)>();

        foreach (var node in Flatten(results))
        {
            // Failures inside individual anyOf alternatives are expected (most alternatives fail
            // even when the anyOf passes). The anyOf keyword itself reports when all of them fail.
            if (node.Errors is not { Count: > 0 }
                || node.EvaluationPath.ToString().Contains("/anyOf/", StringComparison.Ordinal))
            {
                continue;
            }

            var instancePath = node.InstanceLocation.ToString();
            foreach (var (keyword, message) in node.Errors)
            {
                var text = Describe(keyword, message, instancePath);
                if (!seen.Add((instancePath, text)))
                {
                    continue;
                }

                var error = new PolicyError(PolicyErrorKind.Schema, instancePath, text);
                (s_summaryKeywords.Contains(keyword) ? summaries : errors).Add(error);
            }
        }

        // Only fall back to summary messages when nothing more specific was reported.
        if (errors.Count == 0)
        {
            errors.AddRange(summaries);
        }

        if (errors.Count == 0)
        {
            errors.Add(new PolicyError(PolicyErrorKind.Schema, "", "The policy does not match the schema."));
        }

        return errors;
    }

    private static string Describe(string keyword, string message, string instancePath)
    {
        switch (keyword)
        {
            case "anyOf":
                return AnyOfMessage(instancePath);
            case "":
                // A "false" schema: in this schema that only happens for additionalProperties: false.
                return $"Unknown property '{LastSegment(instancePath)}'. Check the spelling; only properties defined in the schema are allowed.";
            case "pattern" or "format" or "minLength" or "maxLength":
                var hint = HintFor(instancePath);
                return hint is null ? $"{message} ({keyword})" : $"Invalid value. {hint}";
            default:
                return $"{message} ({keyword})";
        }
    }

    private static string? HintFor(string instancePath)
    {
        var segments = instancePath.Split('/');
        for (var i = segments.Length - 1; i >= 0; i--)
        {
            if (s_formatHints.TryGetValue(segments[i], out var hint))
            {
                return hint;
            }

            // Only look past an array index (e.g. /subdomains/0), not past a named property.
            if (!segments[i].All(char.IsAsciiDigit))
            {
                break;
            }
        }

        return null;
    }

    private static string LastSegment(string pointer) =>
        pointer[(pointer.LastIndexOf('/') + 1)..].Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);

    private static string AnyOfMessage(string owner) =>
        owner.EndsWith("/match", StringComparison.Ordinal)
            ? "At least one of originalFileName, sha256, publisher or packageFamilyName must be set (non-null)."
            : "The value does not match any of the allowed forms.";

    private static IEnumerable<EvaluationResults> Flatten(EvaluationResults root)
    {
        var stack = new Stack<EvaluationResults>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            yield return current;
            if (current.Details is { } details)
            {
                for (var i = details.Count - 1; i >= 0; i--)
                {
                    stack.Push(details[i]);
                }
            }
        }
    }

    private static JsonSchema Build()
    {
        using var stream = OpenResource();
        using var document = JsonDocument.Parse(stream);
        return JsonSchema.Build(document.RootElement.Clone());
    }

    private static Stream OpenResource() =>
        typeof(PolicySchema).Assembly.GetManifestResourceStream(ResourceName)
        ?? throw new InvalidOperationException($"Embedded resource '{ResourceName}' is missing from the build.");
}
