using System.Text.Json;
using Transcriber.Engine;
using Transcriber.Output;
using Xunit;

namespace Transcriber.Tests;

public sealed class TranscriptFormatterTests
{
    private static TranscriptResult CreateSampleResult() => new(
        Source: "demo.mp3",
        AudioDuration: TimeSpan.FromSeconds(12.5),
        ProcessingDuration: TimeSpan.FromSeconds(1.25),
        ModelName: "base.en-q5",
        Backend: "CPU (ARM64)",
        DetectedLanguage: "en",
        Segments:
        [
            new(TimeSpan.FromMilliseconds(250), TimeSpan.FromSeconds(3.5), "Hello world.", 0.96f, "en"),
            new(TimeSpan.FromSeconds(4.1), TimeSpan.FromHours(1) + TimeSpan.FromMinutes(2) + TimeSpan.FromSeconds(3.456), "Second line here.", 0.91f, "en")
        ]);

    [Fact]
    public void FormatSrt_ProducesValidSubRipCueIndicesAndCommaTimestamps()
    {
        var srt = TranscriptFormatter.Format(CreateSampleResult(), OutputFormat.Srt);

        Assert.Contains("1\r\n00:00:00,250 --> 00:00:03,500\r\nHello world.", srt.Replace("\n", "\r\n").Replace("\r\r\n", "\r\n"));
        Assert.Contains("00:00:04,100 --> 01:02:03,456", srt);
        Assert.Contains("Second line here.", srt);
    }

    [Fact]
    public void FormatVtt_StartsWithWebVttHeaderAndUsesDotMillis()
    {
        var vtt = TranscriptFormatter.Format(CreateSampleResult(), OutputFormat.Vtt);

        Assert.StartsWith("WEBVTT", vtt);
        Assert.Contains("00:00:00.250 --> 00:00:03.500", vtt);
        Assert.Contains("00:00:04.100 --> 01:02:03.456", vtt);
    }

    [Fact]
    public void FormatJson_SerializesStructuredMetadataAndSegments()
    {
        var json = TranscriptFormatter.Format(CreateSampleResult(), OutputFormat.Json);
        using var doc = JsonDocument.Parse(json);

        var root = doc.RootElement;
        Assert.Equal("demo.mp3", root.GetProperty("source").GetString());
        Assert.Equal("en", root.GetProperty("language").GetString());
        Assert.Equal(5, root.GetProperty("wordCount").GetInt32());
        Assert.Equal(10.0, root.GetProperty("realtimeFactor").GetDouble());
        Assert.Equal(2, root.GetProperty("segments").GetArrayLength());
    }

    [Fact]
    public void FormatPlainText_RespectsTimestampFlag()
    {
        var result = CreateSampleResult();

        var plain = TranscriptFormatter.Format(result, OutputFormat.Txt, includeTimestamps: false);
        Assert.DoesNotContain("->", plain);
        Assert.Contains("Hello world.", plain);

        var timed = TranscriptFormatter.Format(result, OutputFormat.Txt, includeTimestamps: true);
        Assert.Contains("[00:00.25 -> 00:03.50] Hello world.", timed);
    }

    [Theory]
    [InlineData("out.srt", OutputFormat.Srt)]
    [InlineData("out.vtt", OutputFormat.Vtt)]
    [InlineData("out.json", OutputFormat.Json)]
    [InlineData("notes.md", OutputFormat.Markdown)]
    [InlineData("notes.txt", OutputFormat.Txt)]
    [InlineData("notes.unknown", OutputFormat.Txt)]
    public void InferFromPath_MapsExtensionsCorrectly(string path, OutputFormat expected)
    {
        Assert.Equal(expected, TranscriptFormatter.InferFromPath(path));
    }
}
