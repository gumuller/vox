using System.Globalization;
using Transcriber.Models;
using Transcriber.Output;

namespace Transcriber.Cli;

public enum CommandKind
{
    Help,
    Version,
    TranscribeFiles,
    LiveMic,
    Models,
    Devices
}

public sealed class CliOptions
{
    public CommandKind Command { get; set; } = CommandKind.Help;
    public List<string> InputFiles { get; } = [];
    public string? ModelsAction { get; set; }
    public string? ModelsTarget { get; set; }

    public string Model { get; set; } = ModelCatalog.DefaultModelName;
    public string Language { get; set; } = "auto";
    public OutputFormat? Format { get; set; }
    public string? OutputPath { get; set; }
    public bool IncludeTimestamps { get; set; }
    public bool Translate { get; set; }
    public bool CopyToClipboard { get; set; }
    public int? Threads { get; set; }
    public string? Prompt { get; set; }
    public bool UseGpu { get; set; }
    public bool Quiet { get; set; }
    public bool Verbose { get; set; }

    // Live mic / loopback options
    public int? DeviceIndex { get; set; }
    public bool Loopback { get; set; }
    public float VadThreshold { get; set; } = 0.015f;
    public int SilenceMs { get; set; } = 700;
    public int MaxChunkSeconds { get; set; } = 12;
}

public static class CliParser
{
    public static CliOptions Parse(string[] args)
    {
        var opts = new CliOptions();
        if (args.Length == 0)
        {
            opts.Command = CommandKind.Help;
            return opts;
        }

        var positionals = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];

            if (arg is "-h" or "--help" or "help")
            {
                opts.Command = CommandKind.Help;
                return opts;
            }

            if (arg is "-v" or "--version" or "version")
            {
                opts.Command = CommandKind.Version;
                return opts;
            }

            switch (arg)
            {
                case "-m" or "--model":
                    opts.Model = RequireValue(args, ref i, arg);
                    break;
                case "-l" or "--lang" or "--language":
                    opts.Language = RequireValue(args, ref i, arg);
                    break;
                case "-f" or "--format":
                    var fmtStr = RequireValue(args, ref i, arg);
                    if (!TranscriptFormatter.TryParseFormat(fmtStr, out var fmt))
                        throw new ArgumentException($"Unsupported format '{fmtStr}'. Valid formats: pretty, txt, srt, vtt, json, md.");
                    opts.Format = fmt;
                    break;
                case "-o" or "--out" or "--output":
                    opts.OutputPath = RequireValue(args, ref i, arg);
                    break;
                case "-T" or "--timestamps":
                    opts.IncludeTimestamps = true;
                    break;
                case "--translate":
                    opts.Translate = true;
                    break;
                case "-c" or "--copy":
                    opts.CopyToClipboard = true;
                    break;
                case "-t" or "--threads":
                    var tVal = RequireValue(args, ref i, arg);
                    if (!int.TryParse(tVal, out var threads) || threads < 1 || threads > 128)
                        throw new ArgumentException($"Invalid thread count '{tVal}'. Expected an integer between 1 and 128.");
                    opts.Threads = threads;
                    break;
                case "--prompt":
                    opts.Prompt = RequireValue(args, ref i, arg);
                    break;
                case "--gpu":
                    opts.UseGpu = true;
                    break;
                case "--cpu":
                    opts.UseGpu = false;
                    break;
                case "-q" or "--quiet":
                    opts.Quiet = true;
                    break;
                case "--verbose":
                    opts.Verbose = true;
                    break;
                case "-d" or "--device":
                    var dVal = RequireValue(args, ref i, arg);
                    if (!int.TryParse(dVal, out var devIdx) || devIdx < 0)
                        throw new ArgumentException($"Invalid device index '{dVal}'. Expected a non-negative integer.");
                    opts.DeviceIndex = devIdx;
                    break;
                case "--loopback":
                    opts.Loopback = true;
                    break;
                case "--vad-threshold":
                    var vadVal = RequireValue(args, ref i, arg);
                    if (!float.TryParse(vadVal, CultureInfo.InvariantCulture, out var vad) || vad <= 0 || vad >= 1)
                        throw new ArgumentException($"Invalid --vad-threshold '{vadVal}'. Expected a decimal between 0.001 and 0.99.");
                    opts.VadThreshold = vad;
                    break;
                case "--silence-ms":
                    var silVal = RequireValue(args, ref i, arg);
                    if (!int.TryParse(silVal, out var silMs) || silMs < 150 || silMs > 10000)
                        throw new ArgumentException($"Invalid --silence-ms '{silVal}'. Expected an integer between 150 and 10000.");
                    opts.SilenceMs = silMs;
                    break;
                case "--max-chunk-sec":
                    var maxVal = RequireValue(args, ref i, arg);
                    if (!int.TryParse(maxVal, out var maxSec) || maxSec < 2 || maxSec > 60)
                        throw new ArgumentException($"Invalid --max-chunk-sec '{maxVal}'. Expected an integer between 2 and 60.");
                    opts.MaxChunkSeconds = maxSec;
                    break;
                case "--":
                    for (var j = i + 1; j < args.Length; j++)
                        positionals.Add(args[j]);
                    i = args.Length;
                    break;
                default:
                    if (arg.StartsWith('-'))
                        throw new ArgumentException($"Unknown option '{arg}'. Run 'transcribe --help' to see available options.");
                    positionals.Add(arg);
                    break;
            }
        }

        if (positionals.Count == 0)
        {
            // Allow `transcribe --loopback` as shorthand for live loopback mode
            opts.Command = opts.Loopback ? CommandKind.LiveMic : CommandKind.Help;
            return opts;
        }

        var first = positionals[0].ToLowerInvariant();
        switch (first)
        {
            case "mic" or "live" or "listen":
                opts.Command = CommandKind.LiveMic;
                break;

            case "models" or "model":
                opts.Command = CommandKind.Models;
                opts.ModelsAction = positionals.Count > 1 ? positionals[1].ToLowerInvariant() : "list";
                opts.ModelsTarget = positionals.Count > 2 ? positionals[2] : null;
                break;

            case "devices" or "mics":
                opts.Command = CommandKind.Devices;
                break;

            case "file" or "files" when positionals.Count > 1 && !File.Exists(positionals[0]):
                opts.Command = CommandKind.TranscribeFiles;
                opts.InputFiles.AddRange(positionals.Skip(1));
                break;

            default:
                opts.Command = CommandKind.TranscribeFiles;
                opts.InputFiles.AddRange(positionals);
                break;
        }

        return opts;
    }

    private static string RequireValue(string[] args, ref int index, string optionName)
    {
        if (index + 1 >= args.Length)
            throw new ArgumentException($"Missing value for option '{optionName}'.");
        return args[++index];
    }
}
