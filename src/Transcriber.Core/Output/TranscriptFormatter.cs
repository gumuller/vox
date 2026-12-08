using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Transcriber.Engine;

namespace Transcriber.Output;

public enum OutputFormat
{
    Pretty,
    Txt,
    Srt,
    Vtt,
    Json,
    Markdown
}

public static class TranscriptFormatter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public static bool TryParseFormat(string value, out OutputFormat format)
    {
        switch (value.Trim().ToLowerInvariant())
        {
            case "pretty":
                format = OutputFormat.Pretty;
                return true;
            case "txt" or "text" or "plain":
                format = OutputFormat.Txt;
                return true;
            case "srt":
                format = OutputFormat.Srt;
                return true;
            case "vtt" or "webvtt":
                format = OutputFormat.Vtt;
                return true;
            case "json":
                format = OutputFormat.Json;
                return true;
            case "md" or "markdown":
                format = OutputFormat.Markdown;
                return true;
            default:
                format = OutputFormat.Pretty;
                return false;
        }
    }

    public static OutputFormat InferFromPath(string outputPath, OutputFormat fallback = OutputFormat.Txt)
    {
        return Path.GetExtension(outputPath).ToLowerInvariant() switch
        {
            ".srt" => OutputFormat.Srt,
            ".vtt" => OutputFormat.Vtt,
            ".json" => OutputFormat.Json,
            ".md" or ".markdown" => OutputFormat.Markdown,
            ".txt" => OutputFormat.Txt,
            _ => fallback
        };
    }

    public static string Format(TranscriptResult result, OutputFormat format, bool includeTimestamps = false) =>
        format switch
        {
            OutputFormat.Srt => FormatSrt(result.Segments),
            OutputFormat.Vtt => FormatVtt(result.Segments),
            OutputFormat.Json => FormatJson(result),
            OutputFormat.Markdown => FormatMarkdown(result),
            _ => FormatPlainText(result.Segments, includeTimestamps)
        };

    public static string FormatPlainText(IReadOnlyList<TranscriptSegment> segments, bool includeTimestamps)
    {
        if (segments.Count == 0)
            return string.Empty;

        if (!includeTimestamps)
            return string.Join(Environment.NewLine, segments.Select(s => s.Text.Trim()).Where(t => t.Length > 0));

        var sb = new StringBuilder();
        foreach (var seg in segments)
        {
            sb.Append('[')
              .Append(FormatShortTimestamp(seg.Start))
              .Append(" -> ")
              .Append(FormatShortTimestamp(seg.End))
              .Append("] ")
              .AppendLine(seg.Text.Trim());
        }
        return sb.ToString().TrimEnd();
    }

    public static string FormatSrt(IReadOnlyList<TranscriptSegment> segments)
    {
        var sb = new StringBuilder();
        for (var i = 0; i < segments.Count; i++)
        {
            var seg = segments[i];
            sb.AppendLine((i + 1).ToString());
            sb.Append(FormatSubtitleTimestamp(seg.Start, ','))
              .Append(" --> ")
              .AppendLine(FormatSubtitleTimestamp(seg.End, ','));
            sb.AppendLine(seg.Text.Trim());
            sb.AppendLine();
        }
        return sb.ToString().TrimEnd();
    }

    public static string FormatVtt(IReadOnlyList<TranscriptSegment> segments)
    {
        var sb = new StringBuilder();
        sb.AppendLine("WEBVTT");
        sb.AppendLine();

        foreach (var seg in segments)
        {
            sb.Append(FormatSubtitleTimestamp(seg.Start, '.'))
              .Append(" --> ")
              .AppendLine(FormatSubtitleTimestamp(seg.End, '.'));
            sb.AppendLine(seg.Text.Trim());
            sb.AppendLine();
        }
        return sb.ToString().TrimEnd();
    }

    public static string FormatJson(TranscriptResult result)
    {
        var dto = new
        {
            source = result.Source,
            model = result.ModelName,
            backend = result.Backend,
            language = result.DetectedLanguage,
            audioDurationSeconds = Math.Round(result.AudioDuration.TotalSeconds, 3),
            processingDurationSeconds = Math.Round(result.ProcessingDuration.TotalSeconds, 3),
            realtimeFactor = Math.Round(result.RealtimeFactor, 2),
            wordCount = result.WordCount,
            text = result.FullText,
            segments = result.Segments.Select((s, i) => new
            {
                id = i + 1,
                start = Math.Round(s.Start.TotalSeconds, 3),
                end = Math.Round(s.End.TotalSeconds, 3),
                text = s.Text,
                probability = Math.Round(s.Probability, 4)
            })
        };

        return JsonSerializer.Serialize(dto, JsonOptions);
    }

    public static string FormatMarkdown(TranscriptResult result)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Transcript — {result.Source}");
        sb.AppendLine();
        sb.AppendLine($"- **Model:** `{result.ModelName}` ({result.Backend})");
        sb.AppendLine($"- **Language:** `{result.DetectedLanguage}`");
        sb.AppendLine($"- **Duration:** `{FormatShortTimestamp(result.AudioDuration)}`");
        sb.AppendLine($"- **Words:** {result.WordCount:N0}");
        sb.AppendLine();
        sb.AppendLine("## Segments");
        sb.AppendLine();

        foreach (var seg in result.Segments)
        {
            sb.Append("- **`")
              .Append(FormatShortTimestamp(seg.Start))
              .Append("`** ")
              .AppendLine(seg.Text.Trim());
        }

        return sb.ToString().TrimEnd();
    }

    public static string FormatShortTimestamp(TimeSpan ts)
    {
        if (ts < TimeSpan.Zero)
            ts = TimeSpan.Zero;

        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours:00}:{ts.Minutes:00}:{ts.Seconds:00}.{ts.Milliseconds / 10:00}"
            : $"{ts.Minutes:00}:{ts.Seconds:00}.{ts.Milliseconds / 10:00}";
    }

    public static string FormatSubtitleTimestamp(TimeSpan ts, char millisSeparator)
    {
        if (ts < TimeSpan.Zero)
            ts = TimeSpan.Zero;

        return $"{(int)ts.TotalHours:00}:{ts.Minutes:00}:{ts.Seconds:00}{millisSeparator}{ts.Milliseconds:000}";
    }
}
