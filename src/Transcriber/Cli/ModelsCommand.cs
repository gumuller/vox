using Spectre.Console;
using Transcriber.Models;

namespace Transcriber.Cli;

public static class ModelsCommand
{
    public static async Task<int> ExecuteAsync(
        CliOptions options,
        IAnsiConsole ui,
        CancellationToken cancellationToken)
    {
        var manager = new ModelManager();
        var action = options.ModelsAction ?? "list";

        switch (action)
        {
            case "dir" or "path":
                if (options.Quiet || Console.IsOutputRedirected)
                    Console.WriteLine(manager.ModelsDirectory);
                else
                    ui.MarkupLine($"[{ConsoleTheme.Cyan}]{Markup.Escape(manager.ModelsDirectory)}[/]");
                return 0;

            case "download" or "get" or "pull":
                if (string.IsNullOrWhiteSpace(options.ModelsTarget))
                {
                    ConsoleTheme.RenderError(ui, "Specify a model name to download, e.g. 'transcribe models download small.en-q5'.");
                    return 1;
                }

                if (!options.Quiet)
                {
                    ConsoleTheme.RenderBanner(ui);
                    ui.WriteLine();
                }

                await ConsoleTheme.EnsureModelWithUiAsync(ui, manager, options.ModelsTarget, options.Quiet, cancellationToken);
                return 0;

            case "remove" or "rm" or "delete":
                if (string.IsNullOrWhiteSpace(options.ModelsTarget))
                {
                    ConsoleTheme.RenderError(ui, "Specify a model name to remove, e.g. 'transcribe models remove tiny.en-q5'.");
                    return 1;
                }

                if (manager.RemoveModel(options.ModelsTarget, out var removed))
                {
                    ui.MarkupLine($"[{ConsoleTheme.Mint}]✓[/] Removed [{ConsoleTheme.Slate}]{Markup.Escape(removed!)}[/]");
                    return 0;
                }

                ConsoleTheme.RenderError(ui, $"Model '{options.ModelsTarget}' is not installed.");
                return 1;

            default:
                if (!options.Quiet)
                {
                    ConsoleTheme.RenderBanner(ui);
                    ui.WriteLine();
                }

                var table = new Table()
                    .Border(TableBorder.Rounded)
                    .BorderStyle(new Style(Color.FromHex("334155")))
                    .Title($"[bold {ConsoleTheme.Cyan}]Whisper GGML Models[/]")
                    .AddColumn(new TableColumn($"[bold {ConsoleTheme.Violet}]Model[/]").NoWrap())
                    .AddColumn(new TableColumn($"[bold {ConsoleTheme.Slate}]Size[/]").RightAligned().NoWrap())
                    .AddColumn(new TableColumn($"[bold {ConsoleTheme.Amber}]Speed[/]").NoWrap())
                    .AddColumn(new TableColumn($"[bold {ConsoleTheme.Mint}]Quality[/]").NoWrap())
                    .AddColumn(new TableColumn($"[bold {ConsoleTheme.Slate}]Scope[/]").NoWrap())
                    .AddColumn(new TableColumn($"[bold white]Status[/]").NoWrap());

                foreach (var model in ModelCatalog.Models)
                {
                    var installed = manager.IsInstalled(model);
                    var isDefault = model.Name.Equals(ModelCatalog.DefaultModelName, StringComparison.OrdinalIgnoreCase);

                    var nameMarkup = isDefault
                        ? $"[bold {ConsoleTheme.Cyan}]{Markup.Escape(model.Name)}[/] [{ConsoleTheme.Amber}]★[/]"
                        : $"[bold white]{Markup.Escape(model.Name)}[/]";

                    var statusMarkup = installed
                        ? $"[bold {ConsoleTheme.Mint}]✓ Installed[/]"
                        : $"[{ConsoleTheme.Dim}]Downloadable[/]";

                    var scope = model.EnglishOnly
                        ? $"[{ConsoleTheme.Slate}]English[/]"
                        : $"[{ConsoleTheme.Violet}]Multilingual[/]";

                    table.AddRow(
                        nameMarkup,
                        $"[{ConsoleTheme.Slate}]{model.HumanSize}[/]",
                        $"[{ConsoleTheme.Amber}]{Markup.Escape(model.SpeedTier)}[/]",
                        $"[{ConsoleTheme.Mint}]{Markup.Escape(model.QualityTier)}[/]",
                        scope,
                        statusMarkup);
                }

                ui.Write(table);
                ui.MarkupLine($"[{ConsoleTheme.Dim}]Cache directory:[/] [{ConsoleTheme.Slate}]{Markup.Escape(manager.ModelsDirectory)}[/]");
                ui.MarkupLine($"[{ConsoleTheme.Dim}]Tip:[/] Run [{ConsoleTheme.Cyan}]transcribe models download small.en-q5[/] or pass any local .bin path with [{ConsoleTheme.Cyan}]-m[/].");
                return 0;
        }
    }
}
