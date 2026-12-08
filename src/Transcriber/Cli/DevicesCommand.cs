using Spectre.Console;
using Transcriber.Audio;

namespace Transcriber.Cli;

public static class DevicesCommand
{
    public static int Execute(CliOptions options, IAnsiConsole ui)
    {
        var mics = AudioDeviceService.ListCaptureDevices();
        var loopbacks = AudioDeviceService.ListLoopbackDevices();

        if (options.Quiet || Console.IsOutputRedirected)
        {
            foreach (var mic in mics)
                Console.WriteLine($"mic\t{mic.Index}\t{(mic.IsDefault ? "*" : "")}\t{mic.Name}");
            foreach (var lb in loopbacks)
                Console.WriteLine($"loopback\t{lb.Index}\t{(lb.IsDefault ? "*" : "")}\t{lb.Name}");
            return 0;
        }

        ConsoleTheme.RenderBanner(ui);
        ui.WriteLine();

        var micTable = new Table()
            .Border(TableBorder.Rounded)
            .BorderStyle(new Style(Color.FromHex("334155")))
            .Title($"[bold {ConsoleTheme.Cyan}]Microphones (transcribe mic -d <index>)[/]")
            .AddColumn(new TableColumn($"[bold {ConsoleTheme.Violet}]#[/]").RightAligned().NoWrap())
            .AddColumn(new TableColumn($"[bold white]Device Name[/]"))
            .AddColumn(new TableColumn($"[bold {ConsoleTheme.Mint}]Role[/]").NoWrap());

        if (mics.Count == 0)
        {
            micTable.AddRow("-", $"[{ConsoleTheme.Dim}]No active microphones detected[/]", "-");
        }
        else
        {
            foreach (var mic in mics)
            {
                micTable.AddRow(
                    $"[bold {ConsoleTheme.Cyan}]{mic.Index}[/]",
                    Markup.Escape(mic.Name),
                    mic.IsDefault ? $"[bold {ConsoleTheme.Mint}]★ Default[/]" : $"[{ConsoleTheme.Dim}]Available[/]");
            }
        }

        ui.Write(micTable);
        ui.WriteLine();

        var lbTable = new Table()
            .Border(TableBorder.Rounded)
            .BorderStyle(new Style(Color.FromHex("334155")))
            .Title($"[bold {ConsoleTheme.Violet}]System Audio Loopback (transcribe mic --loopback -d <index>)[/]")
            .AddColumn(new TableColumn($"[bold {ConsoleTheme.Violet}]#[/]").RightAligned().NoWrap())
            .AddColumn(new TableColumn($"[bold white]Playback Endpoint[/]"))
            .AddColumn(new TableColumn($"[bold {ConsoleTheme.Mint}]Role[/]").NoWrap());

        if (loopbacks.Count == 0)
        {
            lbTable.AddRow("-", $"[{ConsoleTheme.Dim}]No active playback endpoints detected[/]", "-");
        }
        else
        {
            foreach (var lb in loopbacks)
            {
                lbTable.AddRow(
                    $"[bold {ConsoleTheme.Violet}]{lb.Index}[/]",
                    Markup.Escape(lb.Name),
                    lb.IsDefault ? $"[bold {ConsoleTheme.Mint}]★ Default[/]" : $"[{ConsoleTheme.Dim}]Available[/]");
            }
        }

        ui.Write(lbTable);
        return 0;
    }
}
