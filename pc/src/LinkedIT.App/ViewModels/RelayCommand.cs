using System.Windows.Input;

namespace LinkedIT.App.ViewModels;

/// <summary>Minimal synchronous ICommand for dialog-opening buttons.</summary>
public sealed class RelayCommand(Action execute) : ICommand
{
    public event EventHandler? CanExecuteChanged
    {
        add { }
        remove { }
    }

    public bool CanExecute(object? parameter) => true;

    public void Execute(object? parameter) => execute();
}
