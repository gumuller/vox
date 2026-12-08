using System.Diagnostics;
using System.Text;
using Spectre.Console;
using Spectre.Console.Rendering;
using Transcriber.Audio;
using Transcriber.Engine;
using Transcriber.Models;
using Transcriber.Output;

namespace Transcriber.Cli;

public static class TranscribeFileCommand
{
    public static async Task<int> ExecuteAsync(
        CliOptions options,
        IAnsiConsole ui,
        CancellationToken cancellationToken)
    {
        var files = ExpandInputFiles(options.InputFiles);
        if (files.Count == 0)
        {
            ConsoleTheme.RenderError(ui, "No matching audio or video files were found.");
            return 1;
        }

        if (!options.Quiet)
        {
            ConsoleTheme.RenderBanner(ui);
            ui.WriteLine();
        }

        var modelManager = new ModelManager();
        var resolvedModel = await ConsoleTheme.EnsureModelWithUiAsync(
            ui, modelManager, options.Model, options.Quiet, cancellationToken);

        WhisperEngine? engine = null;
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
                    .StartAsync($"[{ConsoleTheme.Cyan}]Loading neural model {Markup.Escape(resolvedModel.DisplayName)}...[/]", _ =>
                    {
                        engine = CreateEngine(resolvedModel, options);
                        return Task.CompletedTask;
                    });
            }

            var allOutputs = new List<string>();
            var isBatch = files.Count > 1;

            for (var index = 0; index < files.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var filePath = files[index];
                var fileName = Path.GetFileName(filePath);

                DecodedAudio decoded = default!;
                if (options.Quiet)
                {
                    decoded = AudioDecoder.DecodeFile(filePath);
                }
                else
                {
                    await ui.Status()
                        .Spinner(Spinner.Known.Line)
                        .SpinnerStyle(new Style(Color.FromHex("A78BFA")))
                        .StartAsync($"[{ConsoleTheme.Violet}]Decoding {Markup.Escape(fileName)} to 16 kHz mono PCM...[/]", _ =>
                        {
                            decoded = AudioDecoder.DecodeFile(filePath);
                            return Task.CompletedTask;
                        });
                }

                if (decoded.Samples.Length == 0)
                {
                    if (!options.Quiet)
                        ui.MarkupLine($"[{ConsoleTheme.Amber}]![/] Skipping [bold]{Markup.Escape(fileName)}[/] (no audio samples decoded).");
                    continue;
                }

                TranscriptResult result;
                if (options.Quiet || Console.IsOutputRedirected)
                {
                    result = await engine!.TranscribeAsync(fileName, decoded.Samples, null, null, cancellationToken);
                }
                else
                {
                    result = await TranscribeWithLiveDashboardAsync(
                        ui, engine!, fileName, decoded, index + 1, files.Count, cancellationToken);
                }

                var format = ResolveFormat(options);
                var formatted = TranscriptFormatter.Format(result, format, options.IncludeTimestamps);
                allOutputs.Add(formatted);

                if (!string.IsNullOrWhiteSpace(options.OutputPath))
                {
                    var destPath = ResolveOutputFilePath(options.OutputPath, filePath, format, isBatch);
                    var dir = Path.GetDirectoryName(destPath);
                    if (!string.IsNullOrEmpty(dir))
                        Directory.CreateDirectory(dir);
                    await File.WriteAllTextAsync(destPath, formatted, new UTF8Encoding(false), cancellationToken);

                    if (!options.Quiet)
                        ui.MarkupLine($"[{ConsoleTheme.Mint}]✓[/] Saved [{ConsoleTheme.Cyan}]{Markup.Escape(destPath)}[/]");
                }

                if (options.Quiet || Console.IsOutputRedirected)
                {
                    if (isBatch && format is OutputFormat.Txt or OutputFormat.Pretty)
                        Console.WriteLine($"=== {fileName} ===");
                    Console.WriteLine(formatted);
                }
                else if (options.Format is not null && options.Format != OutputFormat.Pretty)
                {
                    var codePanel = new Panel(new Text(formatted))
                        .Header($"[bold {ConsoleTheme.Violet}] {format.ToString().ToUpperInvariant()} Output [/]")
                        .Border(BoxBorder.Rounded)
                        .BorderStyle(new Style(Color.FromHex("334155")))
                        .Padding(1, 0, 1, 0);
                    ui.Write(codePanel);
                }

                if (!options.Quiet && index < files.Count - 1)
                    ui.WriteLine();
            }

            if (options.CopyToClipboard && allOutputs.Count > 0)
            {
                var combined = string.Join(Environment.NewLine + Environment.NewLine, allOutputs);
                var copied = ClipboardHelper.TrySetText(combined);
                if (!options.Quiet)
                {
                    ui.MarkupLine(copied
                        ? $"[{ConsoleTheme.Mint}]✓[/] Copied transcript to clipboard."
                        : $"[{ConsoleTheme.Amber}]![/] Could not access Windows clipboard.");
                }
            }

            return 0;
        }
        finally
        {
            engine?.Dispose();
        }
    }

    private static async Task<TranscriptResult> TranscribeWithLiveDashboardAsync(
        IAnsiConsole ui,
        WhisperEngine engine,
        string fileName,
        DecodedAudio decoded,
        int fileNumber,
        int totalFiles,
        CancellationToken cancellationToken)
    {
        var liveSegments = new List<TranscriptSegment>();
        var progress = 0;
        var sw = Stopwatch.StartNew();
        TranscriptResult? finalResult = null;

        IRenderable BuildView(bool completed)
        {
            var rows = new List<IRenderable>();

            var titleBadge = totalFiles > 1
                ? $"[bold {ConsoleTheme.Cyan}]{Markup.Escape(fileName)}[/] [{ConsoleTheme.Dim}]({fileNumber}/{totalFiles})[/]"
                : $"[bold {ConsoleTheme.Cyan}]{Markup.Escape(fileName)}[/]";

            var meta = ConsoleTheme.BuildKeyValueRow(
                ("Format", $"{decoded.SourceFormat} {decoded.SourceSampleRate / 1000.0:0.#}kHz {decoded.SourceChannels}ch", ConsoleTheme.Slate),
                ("Audio", TranscriptFormatter.FormatShortTimestamp(decoded.Duration), "white"),
                ("Model", engine.EffectiveLanguage == "auto" ? "auto-lang" : engine.EffectiveLanguage, ConsoleTheme.Violet),
                ("Engine", $"{engine.BackendName} • {engine.Threads}T", ConsoleTheme.Mint));

            var elapsed = sw.Elapsed;
            var rtf = elapsed.TotalSeconds > 0.05 && completed
                ? decoded.Duration.TotalSeconds / elapsed.TotalSeconds
                : (elapsed.TotalSeconds > 0.2 && progress > 0
                    ? (decoded.Duration.TotalSeconds * (progress / 100.0)) / elapsed.TotalSeconds
                    : 0.0);

            var statusLine = completed
                ? $"[{ConsoleTheme.Mint}]✓ COMPLETE[/]  {ConsoleTheme.RenderProgressBarMarkup(100)}  " +
                  $"[{ConsoleTheme.Slate}]{elapsed.TotalSeconds:0.00}s[/]  [bold {ConsoleTheme.Amber}]⚡ {rtf:0.1}x realtime[/]"
                : $"[{ConsoleTheme.Cyan}]⚡ TRANSCRIBING[/]  {ConsoleTheme.RenderProgressBarMarkup(progress)}  " +
                  $"[{ConsoleTheme.Slate}]{elapsed.TotalSeconds:0.0}s[/]" +
                  (rtf > 0.05 ? $"  [{ConsoleTheme.Amber}]~{rtf:0.1}x[/]" : string.Empty);

            rows.Add(new Markup(titleBadge));
            rows.Add(meta);
            rows.Add(new Markup(statusLine));
            rows.Add(new Rule().RuleStyle(new Style(Color.FromHex("334155"))));

            if (liveSegments.Count == 0)
            {
                rows.Add(new Markup(completed
                    ? $"[{ConsoleTheme.Dim}](No speech detected in audio)[/]"
                    : $"[{ConsoleTheme.Dim}]Listening to waveform and decoding tokens...[/]"));
            }
            else
            {
                var visible = completed ? liveSegments : liveSegments.TakeLast(12).ToList();
                var omitted = liveSegments.Count - visible.Count;
                if (omitted > 0)
                    rows.Add(new Markup($"[{ConsoleTheme.Dim}]... {omitted} earlier segment(s) ...[/]"));

                var sb = new StringBuilder();
                foreach (var seg in visible)
                {
                    sb.Append('[')
                      .Append(ConsoleTheme.Cyan)
                      .Append(']')
                      .Append(TranscriptFormatter.FormatShortTimestamp(seg.Start))
                      .Append("[/] ")
                      .AppendLine(Markup.Escape(seg.Text));
                }
                rows.Add(new Markup(sb.ToString().TrimEnd()));
            }

            if (completed && finalResult is not null)
            {
                rows.Add(new Rule().RuleStyle(new Style(Color.FromHex("334155"))));
                rows.Add(ConsoleTheme.BuildKeyValueRow(
                    ("Words", finalResult.WordCount.ToString("N0"), ConsoleTheme.Mint),
                    ("Segments", finalResult.Segments.Count.ToString("N0"), ConsoleTheme.Cyan),
                    ("Language", finalResult.DetectedLanguage, ConsoleTheme.Violet),
                    ("Speed", $"{finalResult.RealtimeFactor:0.1}x realtime", ConsoleTheme.Amber)));
            }

            return new Panel(new Rows(rows))
                .Border(BoxBorder.Rounded)
                .BorderStyle(new Style(completed ? Color.FromHex("34D399") : Color.FromHex("00E5FF")))
                .Padding(1, 0, 1, 0);
        }

        await ui.Live(BuildView(false))
            .AutoClear(false)
            .Overflow(VerticalOverflow.Ellipsis)
            .StartAsync(async ctx =>
            {
                finalResult = await engine.TranscribeAsync(
                    fileName,
                    decoded.Samples,
                    onProgress: p =>
                    {
                        progress = p;
                        ctx.UpdateTarget(BuildView(false));
                    },
                    onSegment: seg =>
                    {
                        liveSegments.Add(seg);
                        ctx.UpdateTarget(BuildView(false));
                    },
                    cancellationToken: cancellationToken);

                sw.Stop();
                ctx.UpdateTarget(BuildView(true));
            });

        return finalResult!;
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

    private static OutputFormat ResolveFormat(CliOptions options)
    {
        if (options.Format is not null)
            return options.Format.Value;

        if (!string.IsNullOrWhiteSpace(options.OutputPath))
            return TranscriptFormatter.InferFromPath(options.OutputPath, OutputFormat.Txt);

        return OutputFormat.Txt;
    }

    private static string ResolveOutputFilePath(
        string outputPath,
        string inputFile,
        OutputFormat format,
        bool isBatch)
    {
        var ext = format switch
        {
            OutputFormat.Srt => ".srt",
            OutputFormat.Vtt => ".vtt",
            OutputFormat.Json => ".json",
            OutputFormat.Markdown => ".md",
            _ => ".txt"
        };

        if (Directory.Exists(outputPath) || (isBatch && !Path.HasExtension(outputPath)))
        {
            var stem = Path.GetFileNameWithoutExtension(inputFile);
            return Path.Combine(outputPath, stem + ext);
        }

        if (isBatch)
        {
            var dir = Path.GetDirectoryName(outputPath) ?? ".";
            var stem = Path.GetFileNameWithoutExtension(inputFile);
            var targetExt = Path.GetExtension(outputPath);
            return Path.Combine(dir, stem + (string.IsNullOrEmpty(targetExt) ? ext : targetExt));
        }

        return outputPath;
    }

    internal static List<string> ExpandInputFiles(IEnumerable<string> patterns)
    {
        var results = new List<string>();
        foreach (var raw in patterns)
        {
            if (raw.Contains('*') || raw.Contains('?'))
            {
                var dir = Path.GetDirectoryName(raw);
                if (string.IsNullOrEmpty(dir))
                    dir = Directory.GetCurrentDirectory();
                var filePattern = Path.GetFileName(raw);
                if (Directory.Exists(dir))
                {
                    results.AddRange(Directory.GetFiles(dir, filePattern, SearchOption.TopDirectoryOnly)
                        .OrderBy(f => f, StringComparer.OrdinalIgnoreCase));
                }
            }
            else if (File.Exists(raw))
            {
                results.Add(Path.GetFullPath(raw));
            }
            else
            {
                throw new FileNotFoundException($"File not found: {raw}", raw);
            }
        }
        return results;
    }
}
