using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Whisper.net;
using Whisper.net.LibraryLoader;
using Whisper.net.Logger;

namespace Transcriber.Engine;

public sealed record WhisperOptions(
    string ModelPath,
    string ModelDisplayName,
    bool EnglishOnly,
    string Language = "auto",
    bool Translate = false,
    int? Threads = null,
    string? Prompt = null,
    bool UseGpu = true,
    bool Verbose = false);

public sealed partial class WhisperEngine : IDisposable
{
    private static readonly object LogInitLock = new();
    private static bool _logConfigured;

    private readonly WhisperFactory _factory;
    private readonly WhisperOptions _options;
    private readonly int _threads;

    public string BackendName { get; }
    public int Threads => _threads;
    public string EffectiveLanguage { get; }

    private WhisperEngine(WhisperFactory factory, WhisperOptions options, int threads, string backendName)
    {
        _factory = factory;
        _options = options;
        _threads = threads;
        BackendName = backendName;
        EffectiveLanguage = ResolveLanguage(options);
    }

    public static WhisperEngine Create(WhisperOptions options)
    {
        ConfigureLogging(options.Verbose);
        ConfigureRuntimeOrder(options.UseGpu);

        var threads = options.Threads is > 0
            ? options.Threads.Value
            : Math.Clamp(Environment.ProcessorCount, 2, 8);

        var factoryOptions = new WhisperFactoryOptions
        {
            UseGpu = options.UseGpu,
            UseFlashAttention = false
        };

        var factory = WhisperFactory.FromPath(options.ModelPath, factoryOptions);
        var backend = DescribeBackend(RuntimeOptions.LoadedLibrary);
        return new WhisperEngine(factory, options, threads, backend);
    }

    public async Task<TranscriptResult> TranscribeAsync(
        string sourceName,
        float[] samples,
        Action<int>? onProgress = null,
        Action<TranscriptSegment>? onSegment = null,
        CancellationToken cancellationToken = default)
    {
        var audioDuration = TimeSpan.FromSeconds((double)samples.Length / Audio.AudioDecoder.TargetSampleRate);
        var sw = Stopwatch.StartNew();

        var builder = BuildProcessor(EffectiveLanguage, _options.Prompt, onProgress);
        await using var processor = builder.Build();

        var segments = new List<TranscriptSegment>();
        var detectedLanguage = EffectiveLanguage == "auto" ? "unknown" : EffectiveLanguage;

        await foreach (var raw in processor.ProcessAsync(samples, cancellationToken))
        {
            var cleaned = CleanText(raw.Text);
            if (string.IsNullOrWhiteSpace(cleaned))
                continue;

            if (!string.IsNullOrWhiteSpace(raw.Language))
                detectedLanguage = raw.Language;

            var segment = new TranscriptSegment(
                Start: raw.Start,
                End: raw.End,
                Text: cleaned,
                Probability: raw.Probability,
                Language: detectedLanguage);

            segments.Add(segment);
            onSegment?.Invoke(segment);
        }

        sw.Stop();
        onProgress?.Invoke(100);

        return new TranscriptResult(
            Source: sourceName,
            AudioDuration: audioDuration,
            ProcessingDuration: sw.Elapsed,
            ModelName: _options.ModelDisplayName,
            Backend: BackendName,
            DetectedLanguage: detectedLanguage,
            Segments: segments);
    }

    /// <summary>
    /// Fast chunk transcription for live microphone / loopback streams.
    /// Offsets segment timestamps by <paramref name="chunkStartOffset"/> and carries recent prompt context.
    /// </summary>
    public async Task<IReadOnlyList<TranscriptSegment>> TranscribeChunkAsync(
        float[] samples,
        TimeSpan chunkStartOffset,
        string? rollingPrompt = null,
        CancellationToken cancellationToken = default)
    {
        var combinedPrompt = string.IsNullOrWhiteSpace(_options.Prompt)
            ? rollingPrompt
            : string.IsNullOrWhiteSpace(rollingPrompt)
                ? _options.Prompt
                : $"{_options.Prompt} {rollingPrompt}";

        var builder = BuildProcessor(EffectiveLanguage, combinedPrompt, onProgress: null);
        builder.WithNoSpeechThreshold(0.55f);

        await using var processor = builder.Build();

        var results = new List<TranscriptSegment>();
        await foreach (var raw in processor.ProcessAsync(samples, cancellationToken))
        {
            var cleaned = CleanText(raw.Text);
            if (string.IsNullOrWhiteSpace(cleaned) || IsNoiseArtifact(cleaned))
                continue;

            results.Add(new TranscriptSegment(
                Start: chunkStartOffset + raw.Start,
                End: chunkStartOffset + raw.End,
                Text: cleaned,
                Probability: raw.Probability,
                Language: string.IsNullOrWhiteSpace(raw.Language) ? EffectiveLanguage : raw.Language));
        }

        return results;
    }

    private WhisperProcessorBuilder BuildProcessor(
        string language,
        string? prompt,
        Action<int>? onProgress)
    {
        var builder = _factory.CreateBuilder()
            .WithThreads(_threads);

        if (language.Equals("auto", StringComparison.OrdinalIgnoreCase))
            builder.WithLanguageDetection();
        else
            builder.WithLanguage(language);

        if (_options.Translate)
            builder.WithTranslate();

        if (!string.IsNullOrWhiteSpace(prompt))
        {
            // Keep prompt compact so it stays well within Whisper's 224-token prompt budget.
            var trimmed = prompt.Length > 320 ? prompt[^320..] : prompt;
            builder.WithPrompt(trimmed);
        }

        if (onProgress is not null)
            builder.WithProgressHandler(p => onProgress(Math.Clamp(p, 0, 100)));

        return builder;
    }

    internal static string CleanText(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        var collapsed = WhitespaceRegex().Replace(text, " ").Trim();
        return collapsed;
    }

    internal static bool IsNoiseArtifact(string text)
    {
        var trimmed = text.Trim();
        if (trimmed.Length == 0)
            return true;

        // Whisper sometimes emits bracketed/parenthesized non-speech tags on quiet mic pauses.
        if ((trimmed.StartsWith('[') && trimmed.EndsWith(']')) ||
            (trimmed.StartsWith('(') && trimmed.EndsWith(')')))
        {
            return true;
        }

        return trimmed is "." or ".." or "..." or "♪" or "♫";
    }

    private static string ResolveLanguage(WhisperOptions options)
    {
        if (options.EnglishOnly)
            return "en";

        return string.IsNullOrWhiteSpace(options.Language) ? "auto" : options.Language.Trim().ToLowerInvariant();
    }

    private static void ConfigureRuntimeOrder(bool useGpu)
    {
        RuntimeOptions.RuntimeLibraryOrder = useGpu
            ? [RuntimeLibrary.Vulkan, RuntimeLibrary.Cpu, RuntimeLibrary.CpuNoAvx]
            : [RuntimeLibrary.Cpu, RuntimeLibrary.CpuNoAvx];
    }

    private static void ConfigureLogging(bool verbose)
    {
        lock (LogInitLock)
        {
            if (_logConfigured)
                return;
            _logConfigured = true;

            if (verbose)
            {
                LogProvider.AddLogger((level, message) =>
                    Console.Error.WriteLine($"[whisper:{level}] {message?.TrimEnd()}"));
            }
            else
            {
                // Register a no-op logger to keep whisper.cpp stderr output from corrupting the live TUI.
                LogProvider.AddLogger((_, _) => { });
            }
        }
    }

    private static string DescribeBackend(RuntimeLibrary? loaded)
    {
        var arch = RuntimeInformation.ProcessArchitecture.ToString().ToUpperInvariant();
        return loaded switch
        {
            RuntimeLibrary.Vulkan => $"Vulkan GPU ({arch})",
            RuntimeLibrary.Cuda => $"CUDA GPU ({arch})",
            RuntimeLibrary.Cpu => $"CPU ({arch})",
            RuntimeLibrary.CpuNoAvx => $"CPU-NoAVX ({arch})",
            _ => $"CPU ({arch})"
        };
    }

    public void Dispose() => _factory.Dispose();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}
