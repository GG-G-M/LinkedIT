using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using LinkedIT.App.ViewModels;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace LinkedIT.App;

/// <summary>Settings window: QR pairing, 6-digit confirmation, trusted devices and sessions.</summary>
public partial class SettingsWindow : Window
{
    private INotifyPropertyChanged? _watched;

    public SettingsWindow()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Escape)
        {
            Close();
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_watched is not null)
        {
            _watched.PropertyChanged -= OnViewModelPropertyChanged;
            _watched = null;
        }

        base.OnClosed(e);
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_watched is not null)
        {
            _watched.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _watched = e.NewValue as INotifyPropertyChanged;
        if (_watched is not null)
        {
            _watched.PropertyChanged += OnViewModelPropertyChanged;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // A phone just asked to pair: scroll the code and APPROVE button into view
        // so the user does not have to hunt for it below the QR card.
        if (e.PropertyName == nameof(SettingsViewModel.HasPending) &&
            DataContext is SettingsViewModel vm &&
            vm.HasPending)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (vm.HasPending)
                {
                    ConfirmCard.BringIntoView();
                }
            }));
        }
    }
}
