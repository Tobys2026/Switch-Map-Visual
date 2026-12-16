using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace SwitchVisualMap.ViewModels;

public abstract class ViewModelBase : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected virtual void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        var handler = PropertyChanged;
        if (handler == null) return;

        var args = new PropertyChangedEventArgs(propertyName);
        // Avalonia bindings must be updated on the UI thread; view models are mutated from serial/poll threads.
        if (UiDispatcher.CheckAccess())
            handler(this, args);
        else
            UiDispatcher.Post(() => handler(this, args));
    }

    protected bool SetProperty<T>(ref T storage, T value, [CallerMemberName] string? propertyName = null)
    {
        if (Equals(storage, value))
            return false;

        storage = value;
        OnPropertyChanged(propertyName);
        return true;
    }
}
