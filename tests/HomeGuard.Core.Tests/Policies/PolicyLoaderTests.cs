using System.Text;
using HomeGuard.Core.Policies;
using Shouldly;

namespace HomeGuard.Core.Tests.Policies;

public class PolicyLoaderTests
{
    private const string Minimal =
        """{ "schemaVersion": 1, "policyVersion": 3, "updatedAtUtc": "2026-12-19T10:00:00Z", "apps": { "blocked": [] }, "web": { "blockedDomains": [ { "domain": "example.com" } ] } }""";

    [Fact]
    public void Omitted_optional_domain_fields_take_their_schema_defaults()
    {
        var result = PolicyLoader.Load(Encoding.UTF8.GetBytes(Minimal));

        result.IsValid.ShouldBeTrue();
        var rule = result.Policy.Web.BlockedDomains.ShouldHaveSingleItem();
        rule.IncludeWww.ShouldBeTrue();
        rule.Subdomains.ShouldBeEmpty();
        result.Policy.ScreenTime.ShouldBeNull();
    }

    [Fact]
    public void Overview_example_maps_every_field()
    {
        var result = PolicyLoader.LoadFile(Path.Combine(Fixtures.ValidPolicies, "overview-example.json"));

        result.IsValid.ShouldBeTrue();
        var policy = result.Policy;
        policy.PolicyVersion.ShouldBe(12);
        policy.UpdatedAtUtc.ShouldBe(new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero));
        var app = policy.Apps.Blocked.ShouldHaveSingleItem();
        app.Label.ShouldBe("Example Game");
        app.Match.OriginalFileName.ShouldBe("examplegame.exe");
        app.Match.Sha256.ShouldBeNull();
        var domain = policy.Web.BlockedDomains.ShouldHaveSingleItem();
        domain.Domain.ShouldBe("example.com");
        domain.IncludeWww.ShouldBeTrue();
        domain.Subdomains.ShouldBe(["m", "cdn"]);
    }

    [Fact]
    public void A_utf8_byte_order_mark_is_tolerated()
    {
        var bytes = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(Minimal)).ToArray();

        PolicyLoader.Load(bytes).IsValid.ShouldBeTrue();
    }

    [Fact]
    public void Invalid_utf8_is_a_parse_error()
    {
        byte[] bytes = [.. Encoding.UTF8.GetBytes("{ \"schemaVersion\": \""), 0xFF, 0xFE, .. "\" }"u8];

        var result = PolicyLoader.Load(bytes);

        result.Errors.ShouldHaveSingleItem().Kind.ShouldBe(PolicyErrorKind.Parse);
    }

    [Fact]
    public void Oversized_input_is_rejected_before_parsing()
    {
        var result = PolicyLoader.Load(new byte[PolicyLoader.MaxPolicyBytes + 1]);

        result.Errors.ShouldHaveSingleItem().Kind.ShouldBe(PolicyErrorKind.Io);
    }

    [Fact]
    public void Parse_errors_report_line_and_position()
    {
        var result = PolicyLoader.Load("{\n  \"schemaVersion\": 1,\n  oops\n}"u8.ToArray());

        result.Errors.ShouldHaveSingleItem().Message.ShouldContain("line 3");
    }

    [Fact]
    public void Missing_file_is_an_io_error_not_an_exception()
    {
        var result = PolicyLoader.LoadFile(Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.json"));

        var error = result.Errors.ShouldHaveSingleItem();
        error.Kind.ShouldBe(PolicyErrorKind.Io);
        error.Message.ShouldContain("not found");
    }

    [Fact]
    public void Several_problems_are_all_reported()
    {
        const string json =
            """{ "schemaVersion": 1, "policyVersion": 0, "updatedAtUtc": "yesterday", "apps": { "blocked": [] }, "web": { "blockedDomains": [ { "domain": "HTTPS://x" } ] } }""";

        var result = PolicyLoader.Load(Encoding.UTF8.GetBytes(json));

        result.Errors.Select(e => e.Path).Distinct().ShouldBe(
            ["/policyVersion", "/updatedAtUtc", "/web/blockedDomains/0/domain"], ignoreOrder: true);
    }

    [Fact]
    public void Timestamps_are_written_back_in_utc_z_form()
    {
        var policy = PolicyLoader.Load(Encoding.UTF8.GetBytes(Minimal)).Policy!;

        PolicyLoader.Serialize(policy).ShouldContain("\"updatedAtUtc\": \"2026-12-19T10:00:00Z\"");
    }

    [Fact]
    public void Error_to_string_includes_kind_and_path()
    {
        new PolicyError(PolicyErrorKind.Schema, "/a/b", "bad").ToString().ShouldBe("[Schema] /a/b: bad");
        new PolicyError(PolicyErrorKind.Parse, "", "bad").ToString().ShouldBe("[Parse] bad");
    }
}
