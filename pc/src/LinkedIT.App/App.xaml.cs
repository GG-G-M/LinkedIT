using System.Windows;

namespace LinkedIT.App;

public partial class App : System.Windows.Application
{
    private System.Windows.Forms.NotifyIcon? _tray;

    /// <summary>True only when the user chose Exit from the tray menu.</summary>
    public static bool IsExiting { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var window = new MainWindow();
        MainWindow = window;
        window.Show();

        CreateTrayIcon();
    }

    private void CreateTrayIcon()
    {
        _tray = new System.Windows.Forms.NotifyIcon
        {
            Icon = LoadAppIcon() ?? System.Drawing.SystemIcons.Application,
            Text = "LinkedIT",
            Visible = true
        };

        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Open LinkedIT", null, (_, _) => ShowMainWindow());
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitApplication());

        _tray.ContextMenuStrip = menu;
        _tray.DoubleClick += (_, _) => ShowMainWindow();
    }

    private static System.Drawing.Icon? LoadAppIcon()
    {
        try
        {
            var exePath = Environment.ProcessPath;
            return exePath is null ? null : System.Drawing.Icon.ExtractAssociatedIcon(exePath);
        }
        catch
        {
            return null;
        }
    }

    private void ShowMainWindow()
    {
        if (MainWindow is null)
        {
            return;
        }

        MainWindow.Show();

        if (MainWindow.WindowState == WindowState.Minimized)
        {
            MainWindow.WindowState = WindowState.Normal;
        }

        MainWindow.Activate();
    }

    private void ExitApplication()
    {
        IsExiting = true;
        DisposeTray();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (MainWindow?.DataContext is IDisposable disposable)
        {
            disposable.Dispose();
        }

        DisposeTray();
        base.OnExit(e);
    }

    private void DisposeTray()
    {
        _tray?.Dispose();
        _tray = null;
    }
}
