using System.Text.Json;
using System.Text.Json.Serialization;
using HomeGuard.Core.Policies;

namespace HomeGuard.Core.State;

/// <summary>
/// Runtime state kept in %ProgramData%\HomeGuard\state.json, separate from the policy.
/// M7's <c>homeguard pause</c> writes it; enforcers read it.
/// </summary>
public sealed record ServiceState
{
    public static ServiceState Default { get; } = new();

    /// <summary>Enforcement is paused until this UTC time; null or a past time means not paused.</summary>
    [JsonConverter(typeof(UtcTimestampConverter))]
    public DateTimeOffset? PausedUntilUtc { get; init; }

    /// <summary>
    /// What each managed registry value looked like before HomeGuard first changed it, so the
    /// uninstaller can put it back (M6). One entry per key and value name.
    /// </summary>
    public IReadOnlyList<RegistryValueBackup>? RegistryBackups { get; init; }

    public bool IsPausedAt(DateTimeOffset now) => PausedUntilUtc is { } until && until > now;
}

/// <summary>A registry value as it was before HomeGuard changed it.</summary>
/// <param name="Key">Path below HKEY_LOCAL_MACHINE.</param>
/// <param name="Name">Value name.</param>
/// <param name="Existed">False when the value did not exist: restoring means deleting it.</param>
/// <param name="Kind">The original RegistryValueKind name (String, ExpandString, DWord, QWord, MultiString, Binary).</param>
/// <param name="Data">The original data as text: as-is for strings, decimal for numbers, NUL-separated for multi-strings, base64 for binary.</param>
public sealed record RegistryValueBackup(string Key, string Name, bool Existed, string? Kind = null, string? Data = null);

/// <summary>Reads and writes state.json.</summary>
public static class ServiceStateFile
{
    public const string FileName = "state.json";

    private const int MaxBytes = 64 * 1024;

    /// <summary>
    /// Reads the state. A missing file is the default state. Returns false with a reason when the
    /// file exists but cannot be read or parsed; <paramref name="state"/> is then the default.
    /// </summary>
    public static bool TryRead(string path, out ServiceState state, out string? error)
    {
        state = ServiceState.Default;
        error = null;
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > MaxBytes)
            {
                error = $"{FileName} is larger than {MaxBytes} bytes.";
                return false;
            }

            state = JsonSerializer.Deserialize(stream, ServiceStateJsonContext.Default.ServiceState) ?? ServiceState.Default;
            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            error = ex.Message;
            return false;
        }
    }

    public static void Write(string path, ServiceState state) =>
        AtomicFile.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(state, ServiceStateJsonContext.Default.ServiceState));
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true,
    IndentSize = 2)]
[JsonSerializable(typeof(ServiceState))]
internal sealed partial class ServiceStateJsonContext : JsonSerializerContext;
