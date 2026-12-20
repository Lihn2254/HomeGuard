using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace HomeGuard.Core.Apps;

/// <summary>Reads executable facts straight from disk. Wrap it in <see cref="CachingExecutableInspector"/>.</summary>
/// <remarks>
/// The publisher comes from the signature embedded in the file. It is read but not verified:
/// for blocking that is the stricter choice, since a tampered copy of a blocked app still reports
/// the original signer. Files signed only through a Windows catalog (most OS binaries) have no
/// embedded signature and report no publisher.
/// </remarks>
public sealed class ExecutableInspector : IExecutableInspector
{
    private const string CommonNameOid = "2.5.4.3";

    public static ExecutableInspector Instance { get; } = new();

    public string? GetOriginalFileName(string imagePath)
    {
        try
        {
            var value = FileVersionInfo.GetVersionInfo(imagePath).OriginalFilename;
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }
        catch (Exception ex) when (IsFileAccessError(ex))
        {
            return null;
        }
    }

    public string? GetSha256(string imagePath)
    {
        try
        {
            using var stream = new FileStream(
                imagePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 1 << 16,
                FileOptions.SequentialScan);
            return Convert.ToHexStringLower(SHA256.HashData(stream));
        }
        catch (Exception ex) when (IsFileAccessError(ex))
        {
            return null;
        }
    }

    public string? GetPublisher(string imagePath)
    {
        try
        {
            // SYSLIB0057 points to X509CertificateLoader, which cannot read Authenticode signatures.
            // CreateFromSignedFile is still the supported way to get the embedded signer on Windows.
#pragma warning disable SYSLIB0057
            using var signer = X509Certificate.CreateFromSignedFile(imagePath);
#pragma warning restore SYSLIB0057
            using var certificate = new X509Certificate2(signer);
            return GetCommonName(certificate.SubjectName);
        }
        catch (CryptographicException)
        {
            // Not signed, or not a file type that carries an embedded signature.
            return null;
        }
        catch (Exception ex) when (IsFileAccessError(ex))
        {
            return null;
        }
    }

    internal static string? GetCommonName(X500DistinguishedName name)
    {
        foreach (var rdn in name.EnumerateRelativeDistinguishedNames())
        {
            if (rdn.GetSingleElementType().Value == CommonNameOid)
            {
                var value = rdn.GetSingleElementValue();
                return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            }
        }

        return null;
    }

    private static bool IsFileAccessError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;
}
