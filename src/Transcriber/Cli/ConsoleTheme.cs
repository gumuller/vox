using System.Runtime.InteropServices;
using System.Text;
using Spectre.Console;
using Spectre.Console.Rendering;
using Transcriber.Models;

namespace Transcriber.Cli;

public static class ConsoleTheme
{
    public const string Cyan = "#00E5FF";
    public const string Violet = "#A78BFA";
    public const string Mint = "#34D399";
    public const string Amber = "#FBBF24";
    public const string Coral = "#FB7185";
    public const string Slate = "#94A3B8";
    public const string Dim = "#64748B";

    private static readonly char[] BarGlyphs = ['▁', '▂', '▃', '▄', '▅', '▆', '▇', '█'];

    public static string ArchTag =>
        RuntimeInformation.ProcessArchitecture.ToString().ToUpperInvariant();

    public static string VersionTag => "v1.0.0";

    public static IAnsiConsole CreateUiConsole(bool quiet)
    {
        if (quiet)
        {
            return AnsiConsole.Create(new AnsiConsoleSettings
            {
                Out = new AnsiConsoleOutput(TextWriter.Null)
            });
        }

        // Keep stdout clean when piped/redirected by sending UI chrome to stderr.
        if (Console.IsOutputRedirected)
        {
            return AnsiConsole.Create(new AnsiConsoleSettings
            {
                Out = new AnsiConsoleOutput(Console.Error)
            });
        }

        return AnsiConsole.Console;
    }

    public static void RenderBanner(IAnsiConsole console)
    {
        var grid = new Grid();
        grid.AddColumn(new GridColumn().NoWrap());
        grid.AddColumn(new GridColumn().PadLeft(2));

        var logo = new Markup(
            $"[bold {Cyan}]█░█ █▀█ ▀▄▀[/]\n" +
            $"[bold {Violet}]▀▄▀ █▄█ █░█[/]");

        var subtitle = new Markup(
            $"[bold white]VOX[/] [{Slate}]Local Neural Audio Transcriber[/]\n" +
            $"[{Dim}]whisper.cpp engine • {ArchTag} • {VersionTag} • 100% offline-capable[/]");

        grid.AddRow(logo, subtitle);

        var panel = new Panel(grid)
            .Border(BoxBorder.Rounded)
            .BorderStyle(new Style(Color.FromHex("334155")))
            .Padding(1, 0, 2, 0);

        console.Write(panel);
    }

    public static void RenderHomeAndHelp(IAnsiConsole console)
    {
        RenderBanner(console);
        console.WriteLine();

        var commandsTable = new Table()
            .Border(TableBorder.Rounded)
            .BorderStyle(new Style(Color.FromHex("334155")))
            .Title($"[bold {Cyan}]Commands[/]")
            .AddColumn(new TableColumn($"[bold {Violet}]Command[/]").NoWrap())
            .AddColumn(new TableColumn($"[bold {Slate}]Description[/]"));

        commandsTable.AddRow($"[bold {Cyan}]transcribe <file...>[/]", "Transcribe one or more audio/video files (MP3, WAV, M4A, MP4, FLAC, AAC, WMA...)");
        commandsTable.AddRow($"[bold {Cyan}]transcribe mic[/]", "Launch live microphone studio with real-time VU meter & streaming transcription");
        commandsTable.AddRow($"[bold {Cyan}]transcribe mic --loopback[/]", "Transcribe live system audio (meetings, calls, browser audio)");
        commandsTable.AddRow($"[bold {Cyan}]transcribe models[/]", "List, download, or remove local Whisper GGML models");
        commandsTable.AddRow($"[bold {Cyan}]transcribe devices[/]", "List available microphones and system loopback devices");

        console.Write(commandsTable);
        console.WriteLine();

        var optionsTable = new Table()
            .Border(TableBorder.Rounded)
            .BorderStyle(new Style(Color.FromHex("334155")))
            .Title($"[bold {Violet}]Key Options[/]")
            .AddColumn(new TableColumn($"[bold {Mint}]Flag[/]").NoWrap())
            .AddColumn(new TableColumn($"[bold {Slate}]Details[/]"));

        optionsTable.AddRow($"[{Mint}]-m, --model <name|path>[/]", $"Model name (default: [bold]{ModelCatalog.DefaultModelName}[/]) or local .bin file path");
        optionsTable.AddRow($"[{Mint}]-l, --lang <code>[/]", "Language code (auto, en, es, fr, de, pt, ja, ...); auto-en for .en models");
        optionsTable.AddRow($"[{Mint}]-f, --format <fmt>[/]", "Output format: pretty, txt, srt, vtt, json, md");
        optionsTable.AddRow($"[{Mint}]-o, --out <path>[/]", "Write transcript to file (or folder for batch); format inferred from extension");
        optionsTable.AddRow($"[{Mint}]-T, --timestamps[/]", "Include timestamps in plain text output");
        optionsTable.AddRow($"[{Mint}]-c, --copy[/]", "Copy final transcript to the Windows clipboard");
        optionsTable.AddRow($"[{Mint}]--translate[/]", "Translate non-English speech to English");
        optionsTable.AddRow($"[{Mint}]-t, --threads <n>[/]", "Number of CPU inference threads");
        optionsTable.AddRow($"[{Mint}]--prompt <text>[/]", "Optional vocabulary / context hint for technical terms");
        optionsTable.AddRow($"[{Mint}]--gpu[/]", "Enable Vulkan GPU acceleration (win-x64, experimental on iGPUs)");
        optionsTable.AddRow($"[{Mint}]-d, --device <idx>[/]", "Microphone or loopback device index (mic mode)");
        optionsTable.AddRow($"[{Mint}]--vad-threshold <0..1>[/]", "Voice activity sensitivity threshold (default: 0.015)");
        optionsTable.AddRow($"[{Mint}]--silence-ms <ms>[/]", "Pause duration before finalizing a spoken phrase (default: 700)");
        optionsTable.AddRow($"[{Mint}]-q, --quiet[/]", "Print only raw transcript to stdout (ideal for piping)");

        console.Write(optionsTable);
        console.WriteLine();

        var examples = new Panel(new Markup(
            $"[{Dim}]# Quick file transcription (auto-downloads fast ~60 MB model on first run)[/]\n" +
            $"[{Cyan}]transcribe[/] meeting.mp3\n\n" +
            $"[{Dim}]# Export subtitles & copy transcript to clipboard[/]\n" +
            $"[{Cyan}]transcribe[/] demo.mp4 -o demo.srt -c\n\n" +
            $"[{Dim}]# Live microphone studio with higher-accuracy model[/]\n" +
            $"[{Cyan}]transcribe mic[/] -m small.en-q5 -o notes.md\n\n" +
            $"[{Dim}]# Pipe clean text directly into another tool[/]\n" +
            $"[{Cyan}]transcribe[/] voice_memo.m4a -q > transcript.txt"))
            .Header($"[bold {Mint}] Quick Examples [/]")
            .Border(BoxBorder.Rounded)
            .BorderStyle(new Style(Color.FromHex("334155")))
            .Padding(1, 0, 1, 0);

        console.Write(examples);
    }

    public static string RenderWaveformMarkup(float[] levels, bool isSpeech, bool isPaused)
    {
        var sb = new StringBuilder(levels.Length * 18);
        for (var i = 0; i < levels.Length; i++)
        {
            var level = isPaused ? 0f : Math.Clamp(levels[i], 0f, 1f);
            var glyphIndex = (int)Math.Round(level * (BarGlyphs.Length - 1));
            var glyph = BarGlyphs[glyphIndex];

            var color = isPaused
                ? Dim
                : level switch
                {
                    >= 0.80f => Coral,
                    >= 0.52f => Amber,
                    >= 0.22f => isSpeech ? Mint : Cyan,
                    _ => "#334155"
                };

            sb.Append('[').Append(color).Append(']').Append(glyph).Append("[/]");
        }
        return sb.ToString();
    }

    public static string RenderProgressBarMarkup(int percent, int width = 28)
    {
        var clamped = Math.Clamp(percent, 0, 100);
        var filled = (int)Math.Round(clamped / 100.0 * width);
        var empty = width - filled;
        return $"[{Cyan}]{new string('█', filled)}[/][#334155]{new string('░', empty)}[/] [bold white]{clamped,3}%[/]";
    }

    public static async Task<ResolvedModel> EnsureModelWithUiAsync(
        IAnsiConsole ui,
        ModelManager manager,
        string modelSpec,
        bool quiet,
        CancellationToken cancellationToken)
    {
        // Fast path: local file or already installed
        if (File.Exists(modelSpec))
            return await manager.EnsureModelAsync(modelSpec, null, cancellationToken);

        var catalogModel = ModelCatalog.Find(modelSpec)
            ?? throw new ArgumentException(
                $"Unknown model '{modelSpec}'. Run 'transcribe models' to see available models or pass a path to a local .bin file.");

        if (manager.IsInstalled(catalogModel))
            return await manager.EnsureModelAsync(modelSpec, null, cancellationToken);

        if (quiet)
            return await manager.EnsureModelAsync(modelSpec, null, cancellationToken);

        ui.MarkupLine(
            $"[{Amber}]⬇[/] Model [bold {Cyan}]{Markup.Escape(catalogModel.Name)}[/] " +
            $"([{Slate}]{catalogModel.HumanSize}[/]) not cached locally — downloading from HuggingFace...");

        ResolvedModel? resolved = null;
        await ui.Progress()
            .AutoClear(false)
            .Columns(
                new TaskDescriptionColumn(),
                new ProgressBarColumn { CompletedStyle = new Style(Color.FromHex("00E5FF")), RemainingStyle = new Style(Color.FromHex("334155")) },
                new PercentageColumn(),
                new DownloadedColumn(),
                new TransferSpeedColumn(),
                new RemainingTimeColumn())
            .StartAsync(async ctx =>
            {
                var task = ctx.AddTask($"[{Cyan}]{Markup.Escape(catalogModel.FileName)}[/]", maxValue: catalogModel.ApproximateBytes);
                resolved = await manager.EnsureModelAsync(
                    modelSpec,
                    (downloaded, total) =>
                    {
                        if (total is > 0 && Math.Abs(task.MaxValue - total.Value) > 1)
                            task.MaxValue = total.Value;
                        task.Value = downloaded;
                    },
                    cancellationToken);
                task.Value = task.MaxValue;
            });

        ui.MarkupLine($"[{Mint}]✓[/] Cached model at [{Dim}]{Markup.Escape(resolved!.FilePath)}[/]");
        return resolved!;
    }

    public static void RenderError(IAnsiConsole ui, string message)
    {
        var panel = new Panel(new Markup($"[bold {Coral}]{Markup.Escape(message)}[/]"))
            .Header($"[bold {Coral}] Error [/]")
            .Border(BoxBorder.Rounded)
            .BorderStyle(new Style(Color.FromHex("FB7185")))
            .Padding(1, 0, 1, 0);
        ui.Write(panel);
    }

    public static IRenderable BuildKeyValueRow(params (string Label, string Value, string Color)[] pills)
    {
        var parts = pills.Select(p => $"[{Dim}]{Markup.Escape(p.Label)}[/] [bold {p.Color}]{Markup.Escape(p.Value)}[/]");
        return new Markup(string.Join($"  [{Dim}]•[/]  ", parts));
    }
}
