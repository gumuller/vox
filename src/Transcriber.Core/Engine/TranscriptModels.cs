namespace Transcriber.Engine;

public sealed record TranscriptSegment(
    TimeSpan Start,
    TimeSpan End,
    string Text,
    float Probability,
    string Language);

public sealed record TranscriptResult(
    string Source,
    TimeSpan AudioDuration,
    TimeSpan ProcessingDuration,
    string ModelName,
    string Backend,
    string DetectedLanguage,
    IReadOnlyList<TranscriptSegment> Segments)
{
    public string FullText => string.Join(
        " ",
        Segments
            .Select(s => s.Text.Trim())
            .Where(t => !string.IsNullOrWhiteSpace(t)));

    public int WordCount => string.IsNullOrWhiteSpace(FullText)
        ? 0
        : FullText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

    public double RealtimeFactor => ProcessingDuration.TotalSeconds > 0.001
        ? AudioDuration.TotalSeconds / ProcessingDuration.TotalSeconds
        : 0.0;
}
