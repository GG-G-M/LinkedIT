using System.Windows.Input;

namespace LinkedIT.App.ViewModels;

/// <summary>Minimal synchronous ICommand for dialog-opening and navigation buttons.</summary>
public sealed class RelayCommand : ICommand
{
    private readonly Action<object?> _execute;

    public RelayCommand(Action execute) : this(_ => execute())
    {
    }

    public RelayCommand(Action<object?> execute)
    {
        _execute = execute;
    }

    public event EventHandler? CanExecuteChanged
    {
        add { }
        remove { }
    }

    public bool CanExecute(object? parameter) => true;

    public void Execute(object? parameter) => _execute(parameter);
}
