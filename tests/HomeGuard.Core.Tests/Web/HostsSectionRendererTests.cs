using HomeGuard.Core.Policies;
using HomeGuard.Core.Web;
using Shouldly;

namespace HomeGuard.Core.Tests.Web;

public class HostsSectionRendererTests
{
    private static WebSection Web(params DomainRule[] rules) => new() { BlockedDomains = rules };

    [Fact]
    public void Expands_www_and_subdomains_sorted_and_without_duplicates()
    {
        var names = HostsSectionRenderer.RenderNames(Web(
            new DomainRule("video.example", Subdomains: ["m", "api", "www"]),
            new DomainRule("chat.example", IncludeWww: false),
            new DomainRule("www.games.example")));

        names.ShouldBe(
        [
            "api.video.example",
            "chat.example",
            "m.video.example",
            "video.example",
            "www.games.example",
            "www.video.example",
        ]);
    }

    [Fact]
    public void Each_name_is_sent_to_both_sinks()
    {
        HostsSectionRenderer.RenderLines(Web(new DomainRule("example.com", IncludeWww: false)))
            .ShouldBe(["0.0.0.0 example.com", ":: example.com"]);
    }

    [Fact]
    public void No_rules_render_no_lines()
    {
        HostsSectionRenderer.RenderLines(Web()).ShouldBeEmpty();
    }

    [Fact]
    public void Output_does_not_depend_on_rule_order()
    {
        var a = HostsSectionRenderer.RenderLines(Web(new DomainRule("b.example"), new DomainRule("a.example")));
        var b = HostsSectionRenderer.RenderLines(Web(new DomainRule("a.example"), new DomainRule("b.example")));

        a.ShouldBe(b);
    }

    [Fact]
    public void The_overview_example_renders()
    {
        var policy = PolicyLoader.LoadFile(Path.Combine(Fixtures.ValidPolicies, "overview-example.json"));
        policy.IsValid.ShouldBeTrue();

        var lines = HostsSectionRenderer.RenderLines(policy.Policy.Web);

        lines.Count.ShouldBeGreaterThan(0);
        lines.Count.ShouldBe(lines.Distinct().Count());
    }
}
