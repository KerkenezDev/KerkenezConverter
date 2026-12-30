using System.Globalization;
using System.Text;

namespace Kerkenez.Converter.Core.Tools.Ocr;

public sealed record TranscriptSegment(TimeSpan Start, TimeSpan End, string Text);

public static class TranscriptFormatter
{
    public static string Format(
        IReadOnlyList<TranscriptSegment> segments,
        string format,
        string? title = null,
        bool includeTimestamps = true)
    {
        ArgumentNullException.ThrowIfNull(segments);
        return format.Trim().ToLowerInvariant() switch
        {
            "srt" => FormatSrt(segments),
            "vtt" => FormatVtt(segments),
            "md" => FormatMarkdown(segments, title ?? "Transcript", includeTimestamps),
            _ => FormatTxt(segments, includeTimestamps)
        };
    }

    public static string FormatSrt(IReadOnlyList<TranscriptSegment> segments)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < segments.Count; i++)
        {
            var seg = segments[i];
            sb.AppendLine((i + 1).ToString(CultureInfo.InvariantCulture));
            sb.Append(FormatTimestamp(seg.Start, ','));
            sb.Append(" --> ");
            sb.AppendLine(FormatTimestamp(seg.End, ','));
            sb.AppendLine(seg.Text.Trim());
            sb.AppendLine();
        }
        return sb.ToString();
    }

    public static string FormatVtt(IReadOnlyList<TranscriptSegment> segments)
    {
        var sb = new StringBuilder();
        sb.AppendLine("WEBVTT");
        sb.AppendLine();
        foreach (var seg in segments)
        {
            sb.Append(FormatTimestamp(seg.Start, '.'));
            sb.Append(" --> ");
            sb.AppendLine(FormatTimestamp(seg.End, '.'));
            sb.AppendLine(seg.Text.Trim());
            sb.AppendLine();
        }
        return sb.ToString();
    }

    public static string FormatTxt(IReadOnlyList<TranscriptSegment> segments, bool includeTimestamps)
    {
        var sb = new StringBuilder();
        foreach (var seg in segments)
        {
            var text = seg.Text.Trim();
            if (text.Length == 0) continue;

            if (includeTimestamps)
            {
                sb.Append('[');
                sb.Append(FormatShortTimestamp(seg.Start));
                sb.Append("] ");
            }
            sb.AppendLine(text);
        }
        return sb.ToString();
    }

    public static string FormatMarkdown(IReadOnlyList<TranscriptSegment> segments, string title, bool includeTimestamps)
    {
        var sb = new StringBuilder();
        sb.Append("# ").AppendLine(title);
        sb.AppendLine();

        foreach (var seg in segments)
        {
            var text = seg.Text.Trim();
            if (text.Length == 0) continue;

            if (includeTimestamps)
            {
                sb.Append("- **`[");
                sb.Append(FormatShortTimestamp(seg.Start));
                sb.Append(" - ");
                sb.Append(FormatShortTimestamp(seg.End));
                sb.Append("]`** ");
            }
            else
            {
                sb.Append("- ");
            }
            sb.AppendLine(text);
        }
        return sb.ToString();
    }

    private static string FormatTimestamp(TimeSpan ts, char millisSeparator)
    {
        if (ts < TimeSpan.Zero) ts = TimeSpan.Zero;
        var hours = (int)ts.TotalHours;
        return string.Format(
            CultureInfo.InvariantCulture,
            "{0:D2}:{1:D2}:{2:D2}{3}{4:D3}",
            hours, ts.Minutes, ts.Seconds, millisSeparator, ts.Milliseconds);
    }

    private static string FormatShortTimestamp(TimeSpan ts)
    {
        if (ts < TimeSpan.Zero) ts = TimeSpan.Zero;
        var hours = (int)ts.TotalHours;
        return hours > 0
            ? string.Format(CultureInfo.InvariantCulture, "{0:D2}:{1:D2}:{2:D2}", hours, ts.Minutes, ts.Seconds)
            : string.Format(CultureInfo.InvariantCulture, "{0:D2}:{1:D2}", ts.Minutes, ts.Seconds);
    }
}
