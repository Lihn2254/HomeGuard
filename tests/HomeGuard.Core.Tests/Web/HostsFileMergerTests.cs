using System.Text;
using HomeGuard.Core.Web;
using Shouldly;

namespace HomeGuard.Core.Tests.Web;

public class HostsFileMergerTests
{
    /// <summary>The section every fixture's .expected file contains: example.com with www.</summary>
    private static readonly IReadOnlyList<string> s_entries =
    [
        "0.0.0.0 example.com",
        ":: example.com",
        "0.0.0.0 www.example.com",
        ":: www.example.com",
    ];

    public static TheoryData<string> Inputs() => Fixtures.FileNames(Fixtures.Hosts, "*.input");

    private static byte[] Read(string name) => File.ReadAllBytes(Path.Combine(Fixtures.Hosts, name));

    private static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);

    [Theory]
    [MemberData(nameof(Inputs))]
    public void Fixture_merges_to_its_expected_bytes(string input)
    {
        var expected = Read(Path.ChangeExtension(input, ".expected"));

        var merged = HostsFileMerger.Merge(Read(input), s_entries);

        // Compare as text first for a readable failure, then byte for byte.
        Encoding.Latin1.GetString(merged).ShouldBe(Encoding.Latin1.GetString(expected));
        merged.ShouldBe(expected);
    }

    [Theory]
    [MemberData(nameof(Inputs))]
    public void Merging_is_idempotent(string input)
    {
        var once = HostsFileMerger.Merge(Read(input), s_entries);

        HostsFileMerger.Merge(once, s_entries).ShouldBe(once);
        HostsFileMerger.IsUpToDate(once, s_entries).ShouldBeTrue();
    }

    [Theory]
    [MemberData(nameof(Inputs))]
    public void Removing_the_section_leaves_no_marker_or_entry(string input)
    {
        var removed = HostsFileMerger.Merge(HostsFileMerger.Merge(Read(input), s_entries), null);
        var text = Encoding.Latin1.GetString(removed);

        text.ShouldNotContain("HomeGuard managed section");
        text.ShouldNotContain("example.com");
        HostsFileMerger.Merge(removed, null).ShouldBe(removed);
    }

    [Fact]
    public void Adding_then_removing_restores_a_file_that_ends_with_a_newline()
    {
        foreach (var name in new[] { "windows-default.input", "utf8-bom.input", "ansi-comment.input", "empty.input" })
        {
            var original = Read(name);

            HostsFileMerger.Merge(HostsFileMerger.Merge(original, s_entries), null).ShouldBe(original, name);
        }
    }

    [Fact]
    public void Content_outside_the_section_survives_every_change()
    {
        var original = Read("ansi-comment.input");
        var withSection = HostsFileMerger.Merge(original, s_entries);

        var changed = HostsFileMerger.Merge(withSection, ["0.0.0.0 other.example", ":: other.example"]);

        changed.AsSpan(0, original.Length).SequenceEqual(original).ShouldBeTrue();
    }

    [Fact]
    public void A_deleted_line_inside_the_section_is_detected_and_restored()
    {
        var good = HostsFileMerger.Merge(Read("windows-default.input"), s_entries);
        var tampered = Ascii(Encoding.ASCII.GetString(good).Replace("0.0.0.0 www.example.com\r\n", string.Empty, StringComparison.Ordinal));

        HostsFileMerger.IsUpToDate(tampered, s_entries).ShouldBeFalse();
        HostsFileMerger.Merge(tampered, s_entries).ShouldBe(good);
    }

    [Fact]
    public void An_empty_entry_list_keeps_the_markers()
    {
        var merged = Encoding.ASCII.GetString(HostsFileMerger.Merge(Ascii("# top\r\n"), []));

        merged.ShouldBe($"# top\r\n{HostsFileMerger.BeginMarker}\r\n{HostsFileMerger.EndMarker}\r\n");
    }

    [Fact]
    public void A_user_entry_next_to_an_intact_section_is_kept()
    {
        var input = Ascii($"0.0.0.0 ads.example\r\n{HostsFileMerger.BeginMarker}\r\n{HostsFileMerger.EndMarker}\r\n0.0.0.0 tracker.example\r\n");

        var text = Encoding.ASCII.GetString(HostsFileMerger.Merge(input, s_entries));

        text.ShouldStartWith("0.0.0.0 ads.example\r\n");
        text.ShouldEndWith("0.0.0.0 tracker.example\r\n");
    }
}
