using System.ComponentModel;
using System.Diagnostics;
using Microsoft.UI.Xaml;
using Spanreed.Core.Updates;

namespace Spanreed.App;

public partial class App : Application
{
    private Window? _window;

    public App() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        if (HandOffToNewerVersion())
        {
            Exit();
            return;
        }
        _window = new MainWindow();
        _window.Activate();
    }

    /// <summary>
    /// The updater installs a new version beside this one. The Start Menu shortcut still names the folder the
    /// installer created, so an older version that finds a newer one beside it starts that one and exits.
    /// --no-handoff runs this version anyway.
    /// </summary>
    private static bool HandOffToNewerVersion()
    {
        var arguments = Environment.GetCommandLineArgs().Skip(1).ToList();
        if (arguments.Contains("--no-handoff", StringComparer.OrdinalIgnoreCase)) return false;
        var layout = AppInstallLayout.Detect(AppContext.BaseDirectory);
        if (layout?.NewestInstalled() is not { } newest || newest <= layout.Current) return false;
        var folder = layout.VersionDirectory(newest);
        var start = new ProcessStartInfo(Path.Combine(folder, "Spanreed.exe")) { WorkingDirectory = folder, UseShellExecute = false };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        try
        {
            using var process = Process.Start(start);
            return process is not null;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }
}
