using System.Windows;
using Wpf.Ui.Appearance;

namespace VokalEdit.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Follow the Windows light/dark setting.
        ApplicationThemeManager.ApplySystemTheme();

        var window = new MainWindow();
        MainWindow = window;
        window.Show();

        if (e.Args.Length > 0 && File.Exists(e.Args[0]))
        {
            window.OpenFile(e.Args[0]);
        }
    }
}
