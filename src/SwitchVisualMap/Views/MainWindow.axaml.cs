using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using System;
using System.ComponentModel;
using System.Linq;
using SwitchVisualMap.ViewModels;

namespace SwitchVisualMap.Views;

public partial class MainWindow : Window
{
    private MainViewModel? _viewModel;

    public MainWindow()
    {
        InitializeComponent();
        InitializeLayout();

        // Window shortcuts are handled here rather than as KeyBindings: bindings run before the focused control
        // sees the key, which would steal Ctrl+E and friends from the terminal.
        KeyDown += MainWindow_KeyDown;

        var terminal = this.FindControl<TerminalControl>("Terminal");
        if (terminal != null)
            terminal.DataEntered += data => _viewModel?.SendTerminalInput(data);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (_viewModel != null) _viewModel.PropertyChanged -= ViewModel_PropertyChanged;
        _viewModel = DataContext as MainViewModel;
        if (_viewModel != null) _viewModel.PropertyChanged += ViewModel_PropertyChanged;
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Opening the terminal page puts the keyboard straight into it
        if (e.PropertyName == nameof(MainViewModel.CurrentPage) && _viewModel?.IsTerminalPage == true)
            Dispatcher.UIThread.Post(() => this.FindControl<TerminalControl>("Terminal")?.Focus(), DispatcherPriority.Background);

        if (e.PropertyName == nameof(MainViewModel.ModelName))       // raised when the front panel is rebuilt
            Dispatcher.UIThread.Post(ApplyLayout, DispatcherPriority.Background);

        // A port picked on the faceplate is scrolled into view in the table
        if (e.PropertyName == nameof(MainViewModel.SelectedPort) && _viewModel?.SelectedPort is { } port)
            Dispatcher.UIThread.Post(() => this.FindControl<ListBox>("PortList")?.ScrollIntoView(port), DispatcherPriority.Background);
    }

    private void FocusFilter()
    {
        if (_viewModel == null) return;
        _viewModel.CurrentPage = "Ports";
        Dispatcher.UIThread.Post(() =>
        {
            var box = this.FindControl<TextBox>("PortFilterBox");
            box?.Focus();
            box?.SelectAll();
        }, DispatcherPriority.Background);
    }

    private void MainWindow_KeyDown(object? sender, KeyEventArgs e)
    {
        if (_viewModel == null) return;

        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        bool none = e.KeyModifiers == KeyModifiers.None;
        bool ctrl = e.KeyModifiers == KeyModifiers.Control;

        if ((ctrl && e.Key == Key.F) || (none && e.Key == Key.OemQuestion && focused is not (TextBox or TerminalControl)))
            FocusFilter();
        else if (none && e.Key == Key.F1) _viewModel.CurrentPage = "Ports";
        else if (none && e.Key == Key.F2) _viewModel.CurrentPage = "Terminal";
        else if (none && e.Key == Key.F3) _viewModel.CurrentPage = "VLANs";
        else if (none && e.Key == Key.F4) _viewModel.CurrentPage = "Events";
        else if (none && e.Key == Key.F5) _viewModel.RefreshCommand.Execute(null);
        else if (ctrl && e.Key == Key.E) _viewModel.ExportCommand.Execute(null);
        else if (ctrl && e.Key is Key.OemPlus or Key.Add) StepZoom(1);
        else if (ctrl && e.Key is Key.OemMinus or Key.Subtract) StepZoom(-1);
        else if (ctrl && e.Key is Key.D0 or Key.NumPad0) SetZoom(1.0, save: true);
        else return;

        e.Handled = true;
    }

    private void Exit_Click(object? sender, RoutedEventArgs e) => Close();

    private void FilterPorts_Click(object? sender, RoutedEventArgs e) => FocusFilter();

    private async void CopyText(string text)
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard != null)
            await clipboard.SetTextAsync(text);
    }

    private void CopyMacs_Click(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is { SelectedPort: { HasMacAddress: true } port })
            CopyText(string.Join("\n", port.MacAddresses));
    }

    private void CopyPortSummary_Click(object? sender, RoutedEventArgs e)
    {
        if (_viewModel is { SelectedPort: { } port })
            CopyText(port.ToSummaryLine());
    }

    private void CopyTable_Click(object? sender, RoutedEventArgs e)
    {
        if (_viewModel == null) return;
        string header = string.Join("\t", "Port", "Description", "State", "VLAN", "VLAN name", "Speed", "Duplex", "MACs");
        CopyText(header + "\n" + string.Join("\n", _viewModel.FilteredPorts.Select(p => p.ToSummaryLine())));
    }

    private void CopyConsole_Click(object? sender, RoutedEventArgs e)
    {
        if (_viewModel != null)
            CopyText(_viewModel.Terminal.GetAllText());
    }
}
