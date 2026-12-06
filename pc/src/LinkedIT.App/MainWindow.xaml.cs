using System.ComponentModel;
using System.Windows;
using LinkedIT.App.ViewModels;

namespace LinkedIT.App;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContext = new MainViewModel();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Closing the window hides it to the tray; only Exit really quits.
        if (!App.IsExiting)
        {
            e.Cancel = true;
            Hide();
        }

        base.OnClosing(e);
    }
}
