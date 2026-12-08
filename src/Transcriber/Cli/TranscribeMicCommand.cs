using System.Diagnostics;
using System.Text;
using System.Threading.Channels;
using Spectre.Console;
using Spectre.Console.Rendering;
using Transcriber.Audio;
using Transcriber.Engine;
using Transcriber.Models;
using Transcriber.Output;

namespace Transcriber.Cli;

public static class TranscribeMicCommand
{
    public static async Task<int> ExecuteAsync(
        CliOptions options,
        IAnsiConsole ui,
        CancellationToken cancellationToken)
    {
        if (!options.Quiet)
        {
            ConsoleTheme.RenderBanner(ui);
            ui.WriteLine();
        }

        var modelManager = new ModelManager();
        var resolvedModel = await ConsoleTheme.EnsureModelWithUiAsync(
            ui, modelManager, options.Model, options.Quiet, cancellationToken);

        WhisperEngine? engine = null;
        LiveAudioCapture? capture = null;

        try
        {
            if (options.Quiet)
            {
                engine = CreateEngine(resolvedModel, options);
            }
            else
            {
                await ui.Status()
                    .Spinner(Spinner.Known.Dots2)
                    .SpinnerStyle(new Style(Color.FromHex("00E5FF")))
                    .StartAsync($"[{ConsoleTheme.Cyan}]Warming up {Markup.Escape(resolvedModel.DisplayName)} for live audio...[/]", _ =>
                    {
                        engine = CreateEngine(resolvedModel, options);
                        return Task.CompletedTask;
                    });
            }

            capture = new LiveAudioCapture(options.DeviceIndex, options.Loopback);
            var chunker = new VoiceActivityChunker(
                sampleRate: AudioDecoder.TargetSampleRate,
                vadThreshold: options.VadThreshold,
                silenceMs: options.SilenceMs,
                maxChunkSeconds: options.MaxChunkSeconds);

            var chunkChannel = Channel.CreateUnbounded<SpeechChunk>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false
            });

            var stateLock = new object();
            var segments = new List<TranscriptSegment>();
            var pendingChunks = 0;
            var isTranscribing = false;
            var totalInferenceSeconds = 0.0;
            var totalSpeechSeconds = 0.0;
            var toastMessage = string.Empty;
            var toastUntil = DateTime.MinValue;
            Exception? captureError = null;

            void SetToast(string msg)
            {
                lock (stateLock)
                {
                    toastMessage = msg;
                    toastUntil = DateTime.UtcNow.AddSeconds(3.5);
                }
            }

            capture.SamplesAvailable += samples =>
            {
                IReadOnlyList<SpeechChunk> ready;
                lock (stateLock)
                {
                    ready = chunker.PushSamples(samples);
                }

                foreach (var chunk in ready)
                {
                    Interlocked.Increment(ref pendingChunks);
                    chunkChannel.Writer.TryWrite(chunk);
                }
            };

            capture.CaptureStopped += ex =>
            {
                if (ex is not null)
                    captureError = ex;
            };

            using var stopCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var sessionWatch = Stopwatch.StartNew();

            // Background worker keeps audio capture completely non-blocking.
            var workerTask = Task.Run(async () =>
            {
                var rollingContext = new StringBuilder();
                await foreach (var chunk in chunkChannel.Reader.ReadAllAsync(CancellationToken.None))
                {
                    lock (stateLock) isTranscribing = true;
                    var sw = Stopwatch.StartNew();
                    try
                    {
                        var contextPrompt = rollingContext.Length > 0 ? rollingContext.ToString() : null;
                        var newSegments = await engine!.TranscribeChunkAsync(
                            chunk.Samples,
                            chunk.StartOffset,
                            contextPrompt,
                            CancellationToken.None);

                        sw.Stop();
                        lock (stateLock)
                        {
                            totalInferenceSeconds += sw.Elapsed.TotalSeconds;
                            totalSpeechSeconds += chunk.Duration.TotalSeconds;

                            foreach (var seg in newSegments)
                            {
                                segments.Add(seg);
                                if (rollingContext.Length > 0)
                                    rollingContext.Append(' ');
                                rollingContext.Append(seg.Text);
                                if (rollingContext.Length > 360)
                                    rollingContext.Remove(0, rollingContext.Length - 280);

                                if (options.Quiet || Console.IsOutputRedirected)
                                {
                                    var line = options.IncludeTimestamps
                                        ? $"[{TranscriptFormatter.FormatShortTimestamp(seg.Start)}] {seg.Text}"
                                        : seg.Text;
                                    Console.WriteLine(line);
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        SetToast($"Decode error: {ex.Message}");
                    }
                    finally
                    {
                        Interlocked.Decrement(ref pendingChunks);
                        lock (stateLock) isTranscribing = false;
                    }
                }
            }, CancellationToken.None);

            capture.Start();

            if (options.Quiet || Console.IsOutputRedirected)
            {
                try
                {
                    await Task.Delay(Timeout.Infinite, stopCts.Token);
                }
                catch (OperationCanceledException)
                {
                    // Normal Ctrl+C stop
                }
            }
            else
            {
                IRenderable BuildDashboard()
                {
                    float[] meter;
                    bool speaking;
                    bool transcribing;
                    bool paused;
                    int queued;
                    List<TranscriptSegment> snapshot;
                    double speedRatio;
                    string activeToast;

                    lock (stateLock)
                    {
                        meter = chunker.GetMeterLevels();
                        speaking = chunker.IsSpeechActive;
                        transcribing = isTranscribing;
                        paused = capture.IsPaused;
                        queued = Volatile.Read(ref pendingChunks);
                        snapshot = [.. segments];
                        speedRatio = totalInferenceSeconds > 0.05 ? totalSpeechSeconds / totalInferenceSeconds : 0.0;
                        activeToast = DateTime.UtcNow < toastUntil ? toastMessage : string.Empty;
                    }

                    var sourceTag = capture.IsLoopback ? "LOOPBACK" : "MIC";
                    var statusBadge = paused
                        ? $"[bold {ConsoleTheme.Amber}]❚❚ PAUSED[/]"
                        : transcribing
                            ? $"[bold {ConsoleTheme.Violet}]⚡ TRANSCRIBING[/]"
                            : speaking
                                ? $"[bold {ConsoleTheme.Mint}]◉ SPEAKING[/]"
                                : $"[bold {ConsoleTheme.Cyan}]● LISTENING[/]";

                    var wordCount = snapshot.Sum(s =>
                        s.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length);

                    var header = new Markup(
                        $"{statusBadge}  [{ConsoleTheme.Dim}]•[/]  " +
                        $"[bold white]{sourceTag}:[/] [{ConsoleTheme.Cyan}]{Markup.Escape(Truncate(capture.DeviceName, 44))}[/]  " +
                        $"[{ConsoleTheme.Dim}]•[/]  [{ConsoleTheme.Slate}]{sessionWatch.Elapsed:mm\\:ss}[/]");

                    var waveformRow = new Markup(
                        $"[{ConsoleTheme.Dim}]LEVEL[/]  {ConsoleTheme.RenderWaveformMarkup(meter, speaking, paused)}  " +
                        $"[{ConsoleTheme.Dim}]queue:[/] [{(queued > 0 ? ConsoleTheme.Amber : ConsoleTheme.Slate)}]{queued}[/]");

                    var statsRow = ConsoleTheme.BuildKeyValueRow(
                        ("Model", resolvedModel.DisplayName, ConsoleTheme.Violet),
                        ("Engine", engine!.BackendName, ConsoleTheme.Mint),
                        ("Words", wordCount.ToString("N0"), "white"),
                        ("Speed", speedRatio > 0.05 ? $"{speedRatio:0.1}x" : "ready", ConsoleTheme.Amber));

                    IRenderable transcriptBody;
                    if (snapshot.Count == 0)
                    {
                        transcriptBody = new Markup(
                            $"[{ConsoleTheme.Dim}]Start speaking — phrases appear automatically as you pause...[/]");
                    }
                    else
                    {
                        var visible = snapshot.TakeLast(14).ToList();
                        var sb = new StringBuilder();
                        if (snapshot.Count > visible.Count)
                            sb.AppendLine($"[{ConsoleTheme.Dim}]... {snapshot.Count - visible.Count} earlier line(s) ...[/]");

                        foreach (var seg in visible)
                        {
                            sb.Append('[')
                              .Append(ConsoleTheme.Cyan)
                              .Append(']')
                              .Append(TranscriptFormatter.FormatShortTimestamp(seg.Start))
                              .Append("[/] ")
                              .AppendLine(Markup.Escape(seg.Text));
                        }
                        transcriptBody = new Markup(sb.ToString().TrimEnd());
                    }

                    var controls = new Markup(
                        $"[{ConsoleTheme.Mint}][[Space]][/] [{ConsoleTheme.Slate}]Pause[/]   " +
                        $"[{ConsoleTheme.Cyan}][[C]][/] [{ConsoleTheme.Slate}]Copy[/]   " +
                        $"[{ConsoleTheme.Violet}][[S]][/] [{ConsoleTheme.Slate}]Save[/]   " +
                        $"[{ConsoleTheme.Amber}][[R]][/] [{ConsoleTheme.Slate}]Clear[/]   " +
                        $"[{ConsoleTheme.Coral}][[Q / Esc]][/] [{ConsoleTheme.Slate}]Finish[/]");

                    var rows = new List<IRenderable>
                    {
                        header,
                        waveformRow,
                        statsRow,
                        new Rule($"[{ConsoleTheme.Dim}] Live Transcript [/]").RuleStyle(new Style(Color.FromHex("334155"))),
                        transcriptBody,
                        new Rule().RuleStyle(new Style(Color.FromHex("334155"))),
                        controls
                    };

                    if (!string.IsNullOrEmpty(activeToast))
                        rows.Add(new Markup($"[bold {ConsoleTheme.Mint}]{Markup.Escape(activeToast)}[/]"));

                    return new Panel(new Rows(rows))
                        .Header($"[bold {ConsoleTheme.Cyan}] VOX LIVE STUDIO [/]")
                        .Border(BoxBorder.Rounded)
                        .BorderStyle(new Style(paused ? Color.FromHex("FBBF24") : speaking ? Color.FromHex("34D399") : Color.FromHex("00E5FF")))
                        .Padding(1, 0, 1, 0);
                }

                await ui.Live(BuildDashboard())
                    .AutoClear(false)
                    .Overflow(VerticalOverflow.Ellipsis)
                    .StartAsync(async ctx =>
                    {
                        while (!stopCts.IsCancellationRequested && captureError is null)
                        {
                            if (!Console.IsInputRedirected && Console.KeyAvailable)
                            {
                                var key = Console.ReadKey(intercept: true);
                                switch (key.Key)
                                {
                                    case ConsoleKey.Q or ConsoleKey.Escape:
                                        stopCts.Cancel();
                                        break;
                                    case ConsoleKey.Spacebar:
                                        capture.IsPaused = !capture.IsPaused;
                                        SetToast(capture.IsPaused ? "Recording paused." : "Recording resumed.");
                                        break;
                                    case ConsoleKey.C:
                                        var copyResult = BuildResultSnapshot(segments, stateLock, capture, sessionWatch, resolvedModel, engine!, totalInferenceSeconds);
                                        var text = copyResult.FullText;
                                        if (string.IsNullOrWhiteSpace(text))
                                            SetToast("Nothing to copy yet.");
                                        else if (ClipboardHelper.TrySetText(text))
                                            SetToast($"✓ Copied {copyResult.WordCount:N0} words to clipboard!");
                                        else
                                            SetToast("Could not access Windows clipboard.");
                                        break;
                                    case ConsoleKey.S:
                                        var saveResult = BuildResultSnapshot(segments, stateLock, capture, sessionWatch, resolvedModel, engine!, totalInferenceSeconds);
                                        var savePath = ResolveLiveSavePath(options);
                                        var saveFmt = options.Format ?? TranscriptFormatter.InferFromPath(savePath, OutputFormat.Txt);
                                        var payload = TranscriptFormatter.Format(saveResult, saveFmt, options.IncludeTimestamps);
                                        var dir = Path.GetDirectoryName(savePath);
                                        if (!string.IsNullOrEmpty(dir))
                                            Directory.CreateDirectory(dir);
                                        await File.WriteAllTextAsync(savePath, payload, new UTF8Encoding(false), CancellationToken.None);
                                        SetToast($"✓ Saved to {Path.GetFileName(savePath)}");
                                        break;
                                    case ConsoleKey.R:
                                        lock (stateLock) segments.Clear();
                                        SetToast("Cleared live transcript.");
                                        break;
                                }
                            }

                            ctx.UpdateTarget(BuildDashboard());
                            try
                            {
                                await Task.Delay(55, stopCts.Token);
                            }
                            catch (OperationCanceledException)
                            {
                                break;
                            }
                        }

                        ctx.UpdateTarget(BuildDashboard());
                    });
            }

            // Stop capture & flush any trailing utterance so final words are never dropped.
            capture.Stop();
            SpeechChunk? tail;
            lock (stateLock)
                tail = chunker.Flush();

            if (tail is not null)
            {
                Interlocked.Increment(ref pendingChunks);
                chunkChannel.Writer.TryWrite(tail);
            }

            chunkChannel.Writer.TryComplete();

            if (!options.Quiet && Volatile.Read(ref pendingChunks) > 0)
            {
                await ui.Status()
                    .Spinner(Spinner.Known.Dots2)
                    .SpinnerStyle(new Style(Color.FromHex("A78BFA")))
                    .StartAsync($"[{ConsoleTheme.Violet}]Finalizing remaining audio...[/]", async _ => await workerTask);
            }
            else
            {
                await workerTask;
            }

            sessionWatch.Stop();

            if (captureError is not null)
            {
                ConsoleTheme.RenderError(ui, $"Audio capture error: {captureError.Message}");
                return 1;
            }

            var finalResult = BuildResultSnapshot(
                segments, stateLock, capture, sessionWatch, resolvedModel, engine!, totalInferenceSeconds);

            if (!string.IsNullOrWhiteSpace(options.OutputPath))
            {
                var fmt = options.Format ?? TranscriptFormatter.InferFromPath(options.OutputPath, OutputFormat.Txt);
                var formatted = TranscriptFormatter.Format(finalResult, fmt, options.IncludeTimestamps);
                var dir = Path.GetDirectoryName(options.OutputPath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                await File.WriteAllTextAsync(options.OutputPath, formatted, new UTF8Encoding(false), CancellationToken.None);
                if (!options.Quiet)
                    ui.MarkupLine($"[{ConsoleTheme.Mint}]✓[/] Saved transcript to [{ConsoleTheme.Cyan}]{Markup.Escape(options.OutputPath)}[/]");
            }

            if (options.CopyToClipboard && !string.IsNullOrWhiteSpace(finalResult.FullText))
            {
                var copied = ClipboardHelper.TrySetText(finalResult.FullText);
                if (!options.Quiet)
                {
                    ui.MarkupLine(copied
                        ? $"[{ConsoleTheme.Mint}]✓[/] Copied {finalResult.WordCount:N0} words to clipboard."
                        : $"[{ConsoleTheme.Amber}]![/] Could not access Windows clipboard.");
                }
            }

            if (!options.Quiet && !Console.IsOutputRedirected)
            {
                ui.MarkupLine(
                    $"[{ConsoleTheme.Mint}]✓[/] Session finished — [bold white]{finalResult.WordCount:N0}[/] words across " +
                    $"[bold {ConsoleTheme.Cyan}]{finalResult.Segments.Count}[/] segments in [{ConsoleTheme.Slate}]{sessionWatch.Elapsed:mm\\:ss}[/].");
            }

            return 0;
        }
        finally
        {
            capture?.Dispose();
            engine?.Dispose();
        }
    }

    private static TranscriptResult BuildResultSnapshot(
        List<TranscriptSegment> segments,
        object stateLock,
        LiveAudioCapture capture,
        Stopwatch sessionWatch,
        ResolvedModel model,
        WhisperEngine engine,
        double totalInferenceSeconds)
    {
        List<TranscriptSegment> copy;
        lock (stateLock)
            copy = [.. segments];

        var lang = copy.LastOrDefault()?.Language ?? engine.EffectiveLanguage;
        return new TranscriptResult(
            Source: capture.IsLoopback ? $"System Audio ({capture.DeviceName})" : $"Microphone ({capture.DeviceName})",
            AudioDuration: sessionWatch.Elapsed,
            ProcessingDuration: TimeSpan.FromSeconds(totalInferenceSeconds),
            ModelName: model.DisplayName,
            Backend: engine.BackendName,
            DetectedLanguage: lang,
            Segments: copy);
    }

    private static string ResolveLiveSavePath(CliOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.OutputPath))
            return options.OutputPath;

        var ext = options.Format switch
        {
            OutputFormat.Srt => ".srt",
            OutputFormat.Vtt => ".vtt",
            OutputFormat.Json => ".json",
            OutputFormat.Markdown => ".md",
            _ => ".txt"
        };

        return Path.Combine(
            Directory.GetCurrentDirectory(),
            $"transcript-{DateTime.Now:yyyyMMdd-HHmmss}{ext}");
    }

    private static WhisperEngine CreateEngine(ResolvedModel model, CliOptions options) =>
        WhisperEngine.Create(new WhisperOptions(
            ModelPath: model.FilePath,
            ModelDisplayName: model.DisplayName,
            EnglishOnly: model.EnglishOnly,
            Language: options.Language,
            Translate: options.Translate,
            Threads: options.Threads,
            Prompt: options.Prompt,
            UseGpu: options.UseGpu,
            Verbose: options.Verbose));

    private static string Truncate(string value, int maxLen) =>
        value.Length <= maxLen ? value : value[..(maxLen - 1)] + "…";
}
