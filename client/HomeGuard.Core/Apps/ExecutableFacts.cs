namespace HomeGuard.Core.Apps;

/// <summary>
/// Executable facts for one evaluation: each is read at most once, and only if a rule asks for it.
/// </summary>
internal sealed class ExecutableFacts
{
    private readonly string _imagePath;
    private readonly IExecutableInspector _inspector;
    private (string? Value, bool UsedFallback)? _originalFileName;
    private (string? Value, bool Loaded) _sha256;
    private (string? Value, bool Loaded) _publisher;

    public ExecutableFacts(string imagePath, IExecutableInspector inspector)
    {
        _imagePath = imagePath;
        _inspector = inspector;
    }

    /// <summary>
    /// The name to compare with a rule's originalFileName: the version-info value, or the image's
    /// own file name when the executable has none (decision D3).
    /// </summary>
    public (string? Value, bool UsedFallback) OriginalFileName =>
        _originalFileName ??= ReadOriginalFileName();

    public string? Sha256
    {
        get
        {
            if (!_sha256.Loaded)
            {
                _sha256 = (_inspector.GetSha256(_imagePath), true);
            }

            return _sha256.Value;
        }
    }

    public string? Publisher
    {
        get
        {
            if (!_publisher.Loaded)
            {
                _publisher = (_inspector.GetPublisher(_imagePath), true);
            }

            return _publisher.Value;
        }
    }

    private (string?, bool) ReadOriginalFileName()
    {
        var fromVersionInfo = NormalizeOriginalFileName(_inspector.GetOriginalFileName(_imagePath));
        if (fromVersionInfo is not null)
        {
            return (fromVersionInfo, false);
        }

        var fileName = Path.GetFileName(_imagePath);
        return (string.IsNullOrEmpty(fileName) ? null : fileName, true);
    }

    /// <summary>
    /// Trims the value and drops a trailing ".mui": many Windows binaries report e.g.
    /// "NOTEPAD.EXE.MUI", which a user writing "notepad.exe" expects to match.
    /// </summary>
    internal static string? NormalizeOriginalFileName(string? value)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return null;
        }

        const string Mui = ".mui";
        if (trimmed.Length > Mui.Length && trimmed.EndsWith(Mui, StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^Mui.Length];
        }

        return trimmed;
    }
}
