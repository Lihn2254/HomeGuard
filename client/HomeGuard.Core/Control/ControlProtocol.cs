using System.Buffers.Binary;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using HomeGuard.Core.Policies;

namespace HomeGuard.Core.Control;

/// <summary>
/// The local control channel between the admin CLI and the service: a named pipe that only SYSTEM
/// and Administrators can open. One request and one response per connection, each a small JSON
/// document preceded by its length (4 bytes, little-endian).
/// </summary>
public static class ControlChannel
{
    /// <summary>Pipe name; the full path is \\.\pipe\HomeGuard.Control.</summary>
    public const string PipeName = "HomeGuard.Control";

    /// <summary>Upper bound on one message. Real messages are a few kilobytes.</summary>
    public const int MaxMessageBytes = 1024 * 1024;

    /// <summary>The longest break-glass pause, in minutes.</summary>
    public const int MaxPauseMinutes = 240;

    /// <summary>How many recent blocks <c>status</c> reports.</summary>
    public const int RecentBlockCount = 10;

    public static async Task WriteAsync<T>(Stream stream, T message, JsonTypeInfo<T> typeInfo, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var body = JsonSerializer.SerializeToUtf8Bytes(message, typeInfo);
        if (body.Length > MaxMessageBytes)
        {
            throw new InvalidDataException($"The message is {body.Length} bytes; the limit is {MaxMessageBytes}.");
        }

        var frame = new byte[4 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, body.Length);
        body.CopyTo(frame, 4);
        await stream.WriteAsync(frame, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads one message. Throws <see cref="InvalidDataException"/> for a malformed or oversized message.</summary>
    public static async Task<T> ReadAsync<T>(Stream stream, JsonTypeInfo<T> typeInfo, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stream);
        var header = new byte[4];
        await ReadExactlyAsync(stream, header, cancellationToken).ConfigureAwait(false);
        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length <= 0 || length > MaxMessageBytes)
        {
            throw new InvalidDataException($"Invalid message length {length}.");
        }

        var body = new byte[length];
        await ReadExactlyAsync(stream, body, cancellationToken).ConfigureAwait(false);
        try
        {
            return JsonSerializer.Deserialize(body, typeInfo) ?? throw new InvalidDataException("The message is null.");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"The message is not valid: {ex.Message}", ex);
        }
    }

    private static async Task ReadExactlyAsync(Stream stream, byte[] buffer, CancellationToken cancellationToken)
    {
        try
        {
            await stream.ReadExactlyAsync(buffer, cancellationToken).ConfigureAwait(false);
        }
        catch (EndOfStreamException ex)
        {
            throw new InvalidDataException("The connection closed before the whole message arrived.", ex);
        }
    }
}

/// <summary>Command names understood by the service.</summary>
public static class ControlCommands
{
    public const string Status = "status";
    public const string Reload = "reload";
    public const string Pause = "pause";
}

/// <summary>A request from the CLI.</summary>
/// <param name="Command">One of <see cref="ControlCommands"/>.</param>
/// <param name="Minutes">For <see cref="ControlCommands.Pause"/>: how long, 0 to resume.</param>
public sealed record ControlRequest(string Command, int? Minutes = null);

/// <summary>The service's answer. Exactly one report is set when <see cref="Ok"/> is true.</summary>
public sealed record ControlResponse
{
    public required bool Ok { get; init; }

    /// <summary>Why the request failed, when <see cref="Ok"/> is false.</summary>
    public string? Error { get; init; }

    public StatusReport? Status { get; init; }

    public ReloadReport? Reload { get; init; }

    public PauseReport? Pause { get; init; }

    public static ControlResponse Failure(string error) => new() { Ok = false, Error = error };
}

/// <summary>Answer to <c>status</c>.</summary>
public sealed record StatusReport
{
    public required string ServiceVersion { get; init; }

    public required DateTimeOffset StartedAtUtc { get; init; }

    public required bool DryRun { get; init; }

    public required long PolicyVersion { get; init; }

    public required PolicySource PolicySource { get; init; }

    /// <summary>When the policy in force was put in force by this service process; null if none ever was.</summary>
    public DateTimeOffset? PolicyLoadedAtUtc { get; init; }

    /// <summary>The policy's own updatedAtUtc.</summary>
    public required DateTimeOffset PolicyUpdatedAtUtc { get; init; }

    /// <summary>Why policy.json was last rejected; empty if it loaded.</summary>
    public required IReadOnlyList<string> PolicyErrors { get; init; }

    /// <summary>Enforcement is paused until this time; null when active.</summary>
    public DateTimeOffset? PausedUntilUtc { get; init; }

    public required int AppRuleCount { get; init; }

    public required int DomainRuleCount { get; init; }

    /// <summary>Host names in the managed hosts section (domains expanded with www. and subdomains).</summary>
    public required int BlockedHostnameCount { get; init; }

    /// <summary>The most recent app blocks, newest first.</summary>
    public required IReadOnlyList<BlockRecord> RecentBlocks { get; init; }
}

/// <summary>One closed (or, in dry run, would-be closed) process.</summary>
public sealed record BlockRecord(DateTimeOffset TimeUtc, string Rule, string ImagePath, string User, bool DryRun);

/// <summary>Answer to <c>reload</c>.</summary>
/// <param name="Changed">True when a different policy was put in force.</param>
/// <param name="PolicyVersion">The version in force afterwards.</param>
/// <param name="PolicySource">Where the policy in force came from.</param>
/// <param name="Errors">Why policy.json was rejected; empty if it is valid.</param>
public sealed record ReloadReport(bool Changed, long PolicyVersion, PolicySource PolicySource, IReadOnlyList<string> Errors);

/// <summary>Answer to <c>pause</c>.</summary>
/// <param name="PausedUntilUtc">The new deadline; null when enforcement was resumed.</param>
public sealed record PauseReport(DateTimeOffset? PausedUntilUtc);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    UseStringEnumConverter = true)]
[JsonSerializable(typeof(ControlRequest))]
[JsonSerializable(typeof(ControlResponse))]
public sealed partial class ControlJsonContext : JsonSerializerContext;
