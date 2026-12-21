using System.Text;

namespace HomeGuard.Core.Web;

/// <summary>
/// Puts HomeGuard's managed section into the hosts file without touching anything else.
/// <para>
/// Works on bytes, line by line: every byte outside the section (comments in any encoding, a UTF-8
/// BOM, the user's own entries, their line endings) is copied unchanged. The section is written in
/// ASCII with the file's own line ending (CRLF if the file has none yet).
/// </para>
/// <para>
/// Repairs: duplicate sections are merged into one at the place of the first; an orphaned begin
/// marker (no end) drops the entry lines that follow it; an orphaned end marker (no begin) drops the
/// entry lines just before it. Entry lines are "0.0.0.0 name" and ":: name", the only kind the
/// section contains. User content after or before the orphan is kept.
/// </para>
/// </summary>
public static class HostsFileMerger
{
    public const string BeginMarker = "# >>> HomeGuard managed section - do not edit, changes are overwritten >>>";
    public const string EndMarker = "# <<< HomeGuard managed section <<<";

    private static readonly byte[] s_utf8Bom = [0xEF, 0xBB, 0xBF];

    /// <summary>
    /// Returns the file content with the managed section holding exactly <paramref name="entryLines"/>.
    /// With null, the section (markers included) is removed entirely, as on uninstall.
    /// The result equals the input when nothing needs to change.
    /// </summary>
    public static byte[] Merge(ReadOnlySpan<byte> current, IReadOnlyList<string>? entryLines)
    {
        var lines = SplitLines(current);
        var newline = DetectNewline(current);

        var output = new List<Line>(lines.Count);
        int? insertAt = null;
        var inside = false;
        var buffered = new List<Line>();

        foreach (var line in lines)
        {
            var kind = Classify(line.Content(current));
            if (!inside)
            {
                switch (kind)
                {
                    case LineKind.Begin:
                        insertAt ??= output.Count;
                        inside = true;
                        buffered.Clear();
                        break;
                    case LineKind.End:
                        // Orphaned end: its begin was deleted; the entries above it are ours.
                        while (output.Count > 0 && IsEntryOrBlank(output[^1].Content(current)))
                        {
                            output.RemoveAt(output.Count - 1);
                        }

                        insertAt = insertAt is null ? output.Count : Math.Min(insertAt.Value, output.Count);
                        break;
                    default:
                        output.Add(line);
                        break;
                }
            }
            else
            {
                switch (kind)
                {
                    case LineKind.Begin:
                        // A second begin inside a section: one section's end marker was lost.
                        buffered.Clear();
                        break;
                    case LineKind.End:
                        inside = false;
                        buffered.Clear();
                        break;
                    default:
                        buffered.Add(line);
                        break;
                }
            }
        }

        if (inside)
        {
            // Orphaned begin: drop our entry lines, keep whatever the user has after them.
            var firstKept = 0;
            while (firstKept < buffered.Count && IsEntryOrBlank(buffered[firstKept].Content(current)))
            {
                firstKept++;
            }

            output.AddRange(buffered.Skip(firstKept));
        }

        return Build(current, output, insertAt, entryLines, newline);
    }

    /// <summary>True when the file holds a complete managed section with exactly these lines.</summary>
    public static bool IsUpToDate(ReadOnlySpan<byte> current, IReadOnlyList<string>? entryLines) =>
        current.SequenceEqual(Merge(current, entryLines));

    private static byte[] Build(ReadOnlySpan<byte> source, List<Line> kept, int? insertAt, IReadOnlyList<string>? entryLines, string newline)
    {
        var result = new MemoryStream(source.Length + ((entryLines?.Count ?? 0) * 40) + 256);
        var section = entryLines is null ? null : RenderSection(entryLines, newline);
        var position = insertAt ?? kept.Count;

        for (var i = 0; i <= kept.Count; i++)
        {
            if (i == position && section is not null)
            {
                EnsureLineStart(result, newline);
                result.Write(section);
            }

            if (i < kept.Count)
            {
                var line = kept[i];
                var bytes = source.Slice(line.Start, line.Length);

                // The BOM belongs to the file, not to the line that happened to carry it.
                if (line.Start == 0 && bytes.StartsWith(s_utf8Bom) && result.Length > 0)
                {
                    bytes = bytes[s_utf8Bom.Length..];
                }

                result.Write(bytes);
            }
        }

        if (source.StartsWith(s_utf8Bom) && !result.GetBuffer().AsSpan(0, (int)result.Length).StartsWith(s_utf8Bom))
        {
            return [.. s_utf8Bom, .. result.ToArray()];
        }

        return result.ToArray();
    }

    /// <summary>If the output so far ends in the middle of a line, ends that line first.</summary>
    private static void EnsureLineStart(MemoryStream result, string newline)
    {
        if (result.Length == 0)
        {
            return;
        }

        var span = result.GetBuffer().AsSpan(0, (int)result.Length);
        if (span[^1] != (byte)'\n' && !span.SequenceEqual(s_utf8Bom))
        {
            result.Write(Encoding.ASCII.GetBytes(newline));
        }
    }

    private static byte[] RenderSection(IReadOnlyList<string> entryLines, string newline)
    {
        var text = new StringBuilder();
        text.Append(BeginMarker).Append(newline);
        foreach (var line in entryLines)
        {
            text.Append(line).Append(newline);
        }

        text.Append(EndMarker).Append(newline);
        return Encoding.ASCII.GetBytes(text.ToString());
    }

    private static string DetectNewline(ReadOnlySpan<byte> content)
    {
        var lf = content.IndexOf((byte)'\n');
        if (lf < 0)
        {
            return "\r\n";
        }

        return lf > 0 && content[lf - 1] == (byte)'\r' ? "\r\n" : "\n";
    }

    private static List<Line> SplitLines(ReadOnlySpan<byte> content)
    {
        var lines = new List<Line>();
        var start = 0;
        while (start < content.Length)
        {
            var lf = content[start..].IndexOf((byte)'\n');
            var length = lf < 0 ? content.Length - start : lf + 1;
            lines.Add(new Line(start, length));
            start += length;
        }

        return lines;
    }

    private static LineKind Classify(ReadOnlySpan<byte> line)
    {
        var text = Trimmed(line);
        if (text.Equals(BeginMarker, StringComparison.OrdinalIgnoreCase))
        {
            return LineKind.Begin;
        }

        return text.Equals(EndMarker, StringComparison.OrdinalIgnoreCase) ? LineKind.End : LineKind.Other;
    }

    private static bool IsEntryOrBlank(ReadOnlySpan<byte> line)
    {
        var text = Trimmed(line);
        if (text.Length == 0)
        {
            return true;
        }

        var parts = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 2
            && (parts[0] == HostsSectionRenderer.IPv4Sink || parts[0] == HostsSectionRenderer.IPv6Sink)
            && DomainNames.IsCanonical(parts[1]);
    }

    /// <summary>The line as text without BOM, line ending or surrounding whitespace. Non-ASCII bytes never match a marker.</summary>
    private static string Trimmed(ReadOnlySpan<byte> line)
    {
        if (line.StartsWith(s_utf8Bom))
        {
            line = line[s_utf8Bom.Length..];
        }

        return Encoding.Latin1.GetString(line).Trim();
    }

    private enum LineKind
    {
        Other,
        Begin,
        End,
    }

    private readonly record struct Line(int Start, int Length)
    {
        public ReadOnlySpan<byte> Content(ReadOnlySpan<byte> source) => source.Slice(Start, Length);
    }
}
