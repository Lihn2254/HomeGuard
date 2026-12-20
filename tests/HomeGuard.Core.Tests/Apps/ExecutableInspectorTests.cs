using System.Security.Cryptography.X509Certificates;
using HomeGuard.Core.Apps;
using Shouldly;

namespace HomeGuard.Core.Tests.Apps;

/// <summary>Reads real files: a temp file and the signed .NET runtime the tests run on.</summary>
public class ExecutableInspectorTests
{
    private static readonly string s_coreLib = typeof(object).Assembly.Location;

    [Fact]
    public void Sha256_is_lower_case_hex_of_the_contents()
    {
        using var dir = new TempDirectory();
        var path = Path.Combine(dir.Path, "abc.bin");
        File.WriteAllText(path, "abc");

        ExecutableInspector.Instance.GetSha256(path)
            .ShouldBe("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad");
    }

    [Fact]
    public void A_file_without_version_info_or_signature_reports_nothing()
    {
        using var dir = new TempDirectory();
        var path = Path.Combine(dir.Path, "plain.exe");
        File.WriteAllText(path, "not really an exe");

        ExecutableInspector.Instance.GetOriginalFileName(path).ShouldBeNull();
        ExecutableInspector.Instance.GetPublisher(path).ShouldBeNull();
    }

    [Fact]
    public void A_missing_file_reports_nothing()
    {
        var path = Path.Combine(Path.GetTempPath(), $"homeguard-missing-{Guid.NewGuid():N}.exe");

        ExecutableInspector.Instance.GetOriginalFileName(path).ShouldBeNull();
        ExecutableInspector.Instance.GetSha256(path).ShouldBeNull();
        ExecutableInspector.Instance.GetPublisher(path).ShouldBeNull();
    }

    [Fact]
    public void Original_file_name_comes_from_version_info()
    {
        ExecutableInspector.Instance.GetOriginalFileName(s_coreLib).ShouldBe("System.Private.CoreLib.dll", StringCompareShould.IgnoreCase);
    }

    [Fact]
    public void A_signed_file_reports_its_signer()
    {
        // The runtime is Authenticode-signed; the exact CN has changed over releases (".NET" today).
        ExecutableInspector.Instance.GetPublisher(s_coreLib).ShouldNotBeNullOrWhiteSpace();
    }

    [Theory]
    [InlineData("CN=Example Games Ltd, O=Example Games Ltd, L=Leeds, C=GB", "Example Games Ltd")]
    [InlineData("O=No Common Name, C=GB", null)]
    public void Common_name_is_read_from_the_subject(string subject, string? expected)
    {
        ExecutableInspector.GetCommonName(new X500DistinguishedName(subject)).ShouldBe(expected);
    }
}
