using System.Runtime.InteropServices;
using System.Text;
using Spectre.Console;
using Transcriber.Cli;

namespace Transcriber;

internal static partial class Program
{
    private const int StdOutputHandle = -11;
    private const uint EnableVirtualTerminalProcessing = 0x0004;

    public static async Task<int> Main(string[] args)
    {
        ConfigureConsole();

        CliOptions options;
        try
        {
            options = CliParser.Parse(args);
        }
        catch (Exception ex)
        {
            var errConsole = ConsoleTheme.CreateUiConsole(quiet: false);
            ConsoleTheme.RenderError(errConsole, ex.Message);
            return 2;
        }

        var ui = ConsoleTheme.CreateUiConsole(options.Quiet);

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        try
        {
            return options.Command switch
            {
                CommandKind.Help => ShowHelp(ui),
                CommandKind.Version => ShowVersion(ui, options.Quiet),
                CommandKind.Devices => DevicesCommand.Execute(options, ui),
                CommandKind.Models => await ModelsCommand.ExecuteAsync(options, ui, cts.Token),
                CommandKind.LiveMic => await TranscribeMicCommand.ExecuteAsync(options, ui, cts.Token),
                CommandKind.TranscribeFiles => await TranscribeFileCommand.ExecuteAsync(options, ui, cts.Token),
                _ => ShowHelp(ui)
            };
        }
        catch (OperationCanceledException)
        {
            if (!options.Quiet)
                ui.MarkupLine($"[{ConsoleTheme.Amber}]Cancelled by user.[/]");
            return 130;
        }
        catch (Exception ex)
        {
            ConsoleTheme.RenderError(ui, ex.Message);
            if (options.Verbose)
                ui.WriteException(ex, ExceptionFormats.ShortenEverything);
            return 1;
        }
    }

    private static int ShowHelp(IAnsiConsole ui)
    {
        ConsoleTheme.RenderHomeAndHelp(ui);
        return 0;
    }

    private static int ShowVersion(IAnsiConsole ui, bool quiet)
    {
        if (quiet || Console.IsOutputRedirected)
        {
            Console.WriteLine($"vox {ConsoleTheme.VersionTag} ({ConsoleTheme.ArchTag})");
        }
        else
        {
            ui.MarkupLine($"[bold {ConsoleTheme.Cyan}]VOX[/] [{ConsoleTheme.Slate}]{ConsoleTheme.VersionTag} • {ConsoleTheme.ArchTag} • whisper.cpp[/]");
        }
        return 0;
    }

    private static void ConfigureConsole()
    {
        Console.OutputEncoding = Encoding.UTF8;
        Console.InputEncoding = Encoding.UTF8;

        try
        {
            var handle = GetStdHandle(StdOutputHandle);
            if (handle != IntPtr.Zero && GetConsoleMode(handle, out var mode))
                SetConsoleMode(handle, mode | EnableVirtualTerminalProcessing);
        }
        catch
        {
            // Ignore when stdout is redirected or not a console host
        }
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    private static partial IntPtr GetStdHandle(int nStdHandle);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetConsoleMode(IntPtr hConsoleHandle, out uint lpMode);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetConsoleMode(IntPtr hConsoleHandle, uint dwMode);
}
