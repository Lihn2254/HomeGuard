using System.Text.Json;
using System.Text.Unicode;

namespace HomeGuard.Core.Policies;

/// <summary>
/// Turns raw policy bytes into a validated <see cref="Policy"/>:
/// strict JSON parse, then JSON Schema validation, then deserialization, then semantic checks.
/// Works on raw bytes so phase 2 can verify a signature over the exact same bytes before parsing.
/// </summary>
public static class PolicyLoader
{
    /// <summary>Upper bound on a policy file. Real policies are a few kilobytes.</summary>
    public const int MaxPolicyBytes = 1024 * 1024;

    private static readonly JsonDocumentOptions s_documentOptions = new()
    {
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
        AllowDuplicateProperties = false,
        MaxDepth = 32,
    };

    /// <summary>Validates and loads a policy from its raw bytes. A leading UTF-8 BOM is tolerated.</summary>
    public static PolicyLoadResult Load(ReadOnlyMemory<byte> bytes)
    {
        if (bytes.Length > MaxPolicyBytes)
        {
            return PolicyLoadResult.Failure(new PolicyError(
                PolicyErrorKind.Io, "", $"The policy is {bytes.Length} bytes; the limit is {MaxPolicyBytes}."));
        }

        bytes = StripUtf8Bom(bytes);
        if (bytes.IsEmpty)
        {
            return PolicyLoadResult.Failure(new PolicyError(PolicyErrorKind.Parse, "", "The policy is empty."));
        }

        // System.Text.Json does not validate UTF-8 inside string values, so check the whole input.
        if (!Utf8.IsValid(bytes.Span))
        {
            return PolicyLoadResult.Failure(new PolicyError(PolicyErrorKind.Parse, "", "The policy is not valid UTF-8 text."));
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(bytes, s_documentOptions);
        }
        catch (JsonException ex)
        {
            return PolicyLoadResult.Failure(new PolicyError(PolicyErrorKind.Parse, "", DescribeParseError(ex)));
        }

        using (document)
        {
            var schemaErrors = PolicySchema.Validate(document.RootElement);
            if (schemaErrors.Count > 0)
            {
                return PolicyLoadResult.Failure(schemaErrors);
            }

            Policy? policy;
            try
            {
                policy = document.RootElement.Deserialize(PolicyJsonContext.Default.Policy);
            }
            catch (JsonException ex)
            {
                // Only reachable if the C# model and the schema drift apart.
                return PolicyLoadResult.Failure(new PolicyError(
                    PolicyErrorKind.Schema, ToPointer(ex.Path), $"The policy does not fit the client model: {ex.Message}"));
            }

            if (policy is null)
            {
                return PolicyLoadResult.Failure(new PolicyError(PolicyErrorKind.Schema, "", "The policy is null."));
            }

            var semanticErrors = PolicySemanticValidator.Validate(policy);
            return semanticErrors.Count > 0
                ? PolicyLoadResult.Failure(semanticErrors)
                : PolicyLoadResult.Success(policy);
        }
    }

    /// <summary>Reads and loads a policy file. Never throws for I/O problems; they become errors.</summary>
    public static PolicyLoadResult LoadFile(string path) => LoadFile(path, out _);

    /// <summary>As <see cref="LoadFile(string)"/>, also returning the bytes read (null if reading failed).</summary>
    public static PolicyLoadResult LoadFile(string path, out byte[]? bytes)
    {
        var readError = TryReadFile(path, out bytes);
        return readError is not null ? PolicyLoadResult.Failure(readError) : Load(bytes!);
    }

    /// <summary>Serializes a policy in the canonical indented form (used by tests and tools).</summary>
    public static string Serialize(Policy policy) =>
        JsonSerializer.Serialize(policy, PolicyJsonContext.Default.Policy);

    internal static PolicyError? TryReadFile(string path, out byte[]? bytes)
    {
        bytes = null;
        try
        {
            // Share everything so an editor that still holds the file open does not block us.
            using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > MaxPolicyBytes)
            {
                return new PolicyError(
                    PolicyErrorKind.Io, "", $"'{path}' is {stream.Length} bytes; the limit is {MaxPolicyBytes}.");
            }

            var buffer = new byte[stream.Length];
            stream.ReadExactly(buffer);
            bytes = buffer;
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            var reason = ex is FileNotFoundException or DirectoryNotFoundException ? "not found" : ex.Message;
            return new PolicyError(PolicyErrorKind.Io, "", $"Cannot read '{path}': {reason}");
        }
    }

    private static ReadOnlyMemory<byte> StripUtf8Bom(ReadOnlyMemory<byte> bytes) =>
        bytes.Span.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? bytes[3..] : bytes;

    private static string DescribeParseError(JsonException ex)
    {
        var where = ex.LineNumber is { } line
            ? $" (line {line + 1}, position {(ex.BytePositionInLine ?? 0) + 1})"
            : "";
        return $"Not valid JSON{where}: {ex.Message}";
    }

    /// <summary>Converts System.Text.Json's "$.apps.blocked[0].label" into "/apps/blocked/0/label".</summary>
    private static string ToPointer(string? jsonPath)
    {
        if (string.IsNullOrEmpty(jsonPath) || jsonPath == "$")
        {
            return "";
        }

        var pointer = jsonPath.TrimStart('$').Replace("[", ".", StringComparison.Ordinal)
            .Replace("]", "", StringComparison.Ordinal).Replace("'", "", StringComparison.Ordinal);
        return pointer.Replace('.', '/');
    }
}
