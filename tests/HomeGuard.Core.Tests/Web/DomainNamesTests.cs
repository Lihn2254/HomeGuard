using HomeGuard.Core.Web;
using Shouldly;

namespace HomeGuard.Core.Tests.Web;

public class DomainNamesTests
{
    [Theory]
    [InlineData("example.com", "example.com")]
    [InlineData("  Example.COM  ", "example.com")]
    [InlineData("example.com.", "example.com")]
    [InlineData("Bücher.example", "xn--bcher-kva.example")]
    [InlineData("sub-domain.video.example.net", "sub-domain.video.example.net")]
    public void TryNormalize_produces_the_canonical_form(string input, string expected)
    {
        DomainNames.TryNormalize(input, out var normalized).ShouldBeTrue();
        normalized.ShouldBe(expected);
        DomainNames.IsCanonical(normalized).ShouldBeTrue();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("localhost")]
    [InlineData("https://example.com")]
    [InlineData("example.com/path")]
    [InlineData("example.com:443")]
    [InlineData("*.example.com")]
    [InlineData("-bad.example.com")]
    [InlineData("exa mple.com")]
    [InlineData("192.168.1.1")]
    public void TryNormalize_rejects_anything_that_is_not_a_plain_host_name(string? input)
    {
        DomainNames.TryNormalize(input, out var normalized).ShouldBeFalse();
        normalized.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("m", true)]
    [InlineData("api-v2", true)]
    [InlineData("a.b", false)]
    [InlineData("M", false)]
    [InlineData("-x", false)]
    [InlineData("", false)]
    public void IsCanonicalLabel_accepts_single_lower_case_labels(string label, bool expected)
    {
        DomainNames.IsCanonicalLabel(label).ShouldBe(expected);
    }
}
