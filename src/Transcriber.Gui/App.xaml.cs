using System.Windows;

namespace Transcriber.Gui;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        string? startupFile = null;
        var smokeTest = false;
        string? smokeOut = null;

        for (var i = 0; i < e.Args.Length; i++)
        {
            var arg = e.Args[i];
            if (arg.Equals("--smoke-test", StringComparison.OrdinalIgnoreCase) && i + 1 < e.Args.Length)
            {
                smokeTest = true;
                startupFile = e.Args[++i];
            }
            else if (arg.Equals("--smoke-out", StringComparison.OrdinalIgnoreCase) && i + 1 < e.Args.Length)
            {
                smokeOut = e.Args[++i];
            }
            else if (!arg.StartsWith('-') && System.IO.File.Exists(arg))
            {
                startupFile = arg;
            }
        }

        var window = new MainWindow(startupFile, smokeTest, smokeOut);
        MainWindow = window;
        window.Show();
    }
}
