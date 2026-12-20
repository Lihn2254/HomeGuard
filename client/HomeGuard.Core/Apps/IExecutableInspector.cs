namespace HomeGuard.Core.Apps;

/// <summary>
/// Reads facts from an executable file. Every method returns null when the fact is absent
/// (no version info, unsigned file) or the file cannot be read.
/// </summary>
public interface IExecutableInspector
{
    /// <summary>OriginalFilename from the version resource, as stored in the file.</summary>
    string? GetOriginalFileName(string imagePath);

    /// <summary>SHA-256 of the file contents as lower-case hex.</summary>
    string? GetSha256(string imagePath);

    /// <summary>Subject common name (CN) of the Authenticode signer certificate.</summary>
    string? GetPublisher(string imagePath);
}
