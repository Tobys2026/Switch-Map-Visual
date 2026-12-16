using System;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Input;
using SwitchVisualMap.Models;
using SwitchVisualMap.Services;

namespace SwitchVisualMap.ViewModels;

/// <summary>Window-level behaviour: pages, the faceplate, connect/disconnect, port actions, export options and dialogs.</summary>
public partial class MainViewModel
{
    private string _currentPage = "Ports";
    private string _faceplateSignature = "";

    public ICommand GoCommand { get; private set; } = null!;
    public ICommand ToggleConnectionCommand { get; private set; } = null!;
    public ICommand DisconnectCommand { get; private set; } = null!;
    public ICommand ShowPlatformCommand { get; private set; } = null!;
    public ICommand ShowInterfaceCommand { get; private set; } = null!;
    public ICommand ShowPortMacCommand { get; private set; } = null!;
    public ICommand ToggleShutdownCommand { get; private set; } = null!;
    public ICommand ConfirmCommand { get; private set; } = null!;
    public ICommand CancelConfirmCommand { get; private set; } = null!;
    public ICommand ShowShortcutsCommand { get; private set; } = null!;
    public ICommand ShowAboutCommand { get; private set; } = null!;
    public ICommand CloseInfoCommand { get; private set; } = null!;
    public ICommand SaveLogCommand { get; private set; } = null!;

    private void InitializeShell()
    {
        GoCommand = new RelayCommand(p => { if (p is string page) CurrentPage = page; });
        ToggleConnectionCommand = new RelayCommand(async () =>
        {
            if (IsConnected) Disconnect();
            else await ConnectAsync();
        });
        DisconnectCommand = new RelayCommand(Disconnect);
        ShowPlatformCommand = new RelayCommand(() => IsProfileSelectionRequired = true);
        ShowInterfaceCommand = new RelayCommand(async () => await ShowForSelectedPortAsync(_selectedSwitchProfile.ShowInterfaceFormat));
        ShowPortMacCommand = new RelayCommand(async () => await ShowForSelectedPortAsync(_selectedSwitchProfile.ShowPortMacFormat));
        ToggleShutdownCommand = new RelayCommand(AskToToggleShutdown);
        ConfirmCommand = new RelayCommand(async () => await ConfirmAsync());
        CancelConfirmCommand = new RelayCommand(() => SetPending(null));
        ShowShortcutsCommand = new RelayCommand(() => ShowInfo("Keyboard shortcuts",
            "F1  Ports\nF2  Terminal\nF3  VLANs\nF4  Events\nF5  Refresh\nCtrl+E  Export\n/  Filter ports\n\n" +
            "In the terminal\nCtrl+C  interrupt\nCtrl+Z  end config mode\nCtrl+Shift+C  copy\nCtrl+Shift+V  paste\nShift+PageUp/Down  scroll"));
        ShowAboutCommand = new RelayCommand(() => ShowInfo("Switch Map Visual", "Serial console manager for Cisco Catalyst and Dell PowerConnect switches."));
        CloseInfoCommand = new RelayCommand(() => ShowInfo("", ""));
        SaveLogCommand = new RelayCommand(async () => await SaveTerminalLogAsync());

        RebuildExportItems();
    }

    // ------------------------------------------------------------------ pages

    public string CurrentPage
    {
        get => _currentPage;
        set
        {
            if (!SetProperty(ref _currentPage, value)) return;
            OnPropertyChanged(nameof(IsPortsPage));
            OnPropertyChanged(nameof(IsTerminalPage));
            OnPropertyChanged(nameof(IsVlansPage));
            OnPropertyChanged(nameof(IsEventsPage));
            OnPropertyChanged(nameof(IsExportPage));
        }
    }

    public bool IsPortsPage => CurrentPage == "Ports";
    public bool IsTerminalPage => CurrentPage == "Terminal";
    public bool IsVlansPage => CurrentPage == "VLANs";
    public bool IsEventsPage => CurrentPage == "Events";
    public bool IsExportPage => CurrentPage == "Export";

    // ------------------------------------------------------------------ connection

    public static int[] BaudRates { get; } = { 9600, 19200, 38400, 57600, 115200 };

    public string ConnectButtonText => IsConnected ? "Disconnect" : "Connect";

    public void Disconnect()
    {
        if (!IsConnected && !_consoleService.IsConnected) return;

        StopPolling();
        _idleRefreshCts?.Cancel();
        _consoleService.Disconnect();
        IsConnected = false;
        AnyPortConnected = false;
        PollingNote = "";
        StatusMessage = "";
        AddEvent("Console disconnected");
    }

    // ------------------------------------------------------------------ faceplate

    public ObservableCollection<FaceplateUnit> Faceplate { get; } = new();

    /// <summary>Switch model read from "show version", otherwise the platform name.</summary>
    public string ModelName
    {
        get
        {
            var match = Regex.Match(_cachedVersionOutput, @"\b(WS-C[0-9A-Z][\w\-+]*|C9[0-9]{3}[A-Z]*-[\w\-+]+)\b");
            return match.Success ? match.Value : _selectedSwitchProfile.DisplayName;
        }
    }

    private void RebuildFaceplate()
    {
        OnPropertyChanged(nameof(ModelName));

        // Ports are updated in place on each poll; only rebuild the panel when the set of ports changes
        string signature = string.Join("|", Ports.Select(p => $"{p.PortName}:{p.Type}:{p.GetHashCode()}"));
        if (signature == _faceplateSignature) return;
        _faceplateSignature = signature;

        Faceplate.Clear();
        foreach (var unit in FaceplateBuilder.Build(Ports.ToList()))
            Faceplate.Add(unit);
    }

    // ------------------------------------------------------------------ selected port actions

    private void OnSelectedPortChanged(PortInfo? previous, PortInfo? current)
    {
        if (previous != null)
        {
            previous.IsSelected = false;
            previous.PropertyChanged -= SelectedPort_PropertyChanged;
        }
        if (current != null)
        {
            current.IsSelected = true;
            current.PropertyChanged += SelectedPort_PropertyChanged;
        }
        NotifyPortActions();
    }

    private void SelectedPort_PropertyChanged(object? sender, PropertyChangedEventArgs e) => NotifyPortActions();

    private void NotifyPortActions()
    {
        OnPropertyChanged(nameof(CanShowPort));
        OnPropertyChanged(nameof(CanShutdownPort));
        OnPropertyChanged(nameof(ShutdownButtonText));
    }

    public bool CanShowPort => IsConnected && SelectedPort != null && _selectedSwitchProfile.ShowInterfaceFormat.Length > 0;
    public bool CanShutdownPort => IsConnected && SelectedPort != null && _selectedSwitchProfile.ShutdownCommands.Length > 0;
    public string ShutdownButtonText => SelectedPort?.IsAdminDown == true ? "No shutdown" : "Shutdown";

    private async Task ShowForSelectedPortAsync(string format)
    {
        if (SelectedPort is not { } port || format.Length == 0) return;
        CurrentPage = "Terminal";
        await RunInTerminalAsync(new[] { string.Format(format, port.PortName) });
    }

    /// <summary>
    /// Runs commands the user asked for, visibly in the terminal, one at a time and only from a clean exec prompt.
    /// Stops and leaves config mode if the switch rejects one.
    /// </summary>
    public async Task<bool> RunInTerminalAsync(string[] commands)
    {
        if (!IsConnected) return false;
        if (!IsAtCleanPrompt)
        {
            StatusMessage = "Terminal is not at a # prompt; nothing sent";
            return false;
        }

        await _fetchGate.WaitAsync();
        SetConsoleBusy(true);
        try
        {
            foreach (string command in commands)
            {
                string output = await _consoleService.ExecuteCommandAsync(command);
                if (CliOutput.IsErrorResponse(output))
                {
                    if (Terminal.CurrentLineText().Contains("(config"))
                        await _consoleService.ExecuteCommandAsync("end");
                    StatusMessage = $"Switch rejected: {command}";
                    return false;
                }
            }
            StatusMessage = "";
            return true;
        }
        catch (Exception ex)
        {
            StatusMessage = $"Command failed: {ex.Message}";
            return false;
        }
        finally
        {
            SetConsoleBusy(false);
            _fetchGate.Release();
        }
    }

    // ------------------------------------------------------------------ confirmation before changing the switch

    private sealed record PendingChange(string Title, string[] Commands);
    private PendingChange? _pending;

    public bool IsConfirmVisible => _pending != null;
    public string ConfirmTitle => _pending?.Title ?? "";
    public string ConfirmCommands => _pending == null ? "" : string.Join("\n", _pending.Commands);

    private void SetPending(PendingChange? change)
    {
        _pending = change;
        OnPropertyChanged(nameof(IsConfirmVisible));
        OnPropertyChanged(nameof(ConfirmTitle));
        OnPropertyChanged(nameof(ConfirmCommands));
    }

    private void AskToToggleShutdown()
    {
        if (!CanShutdownPort || SelectedPort is not { } port) return;

        var template = port.IsAdminDown ? _selectedSwitchProfile.NoShutdownCommands : _selectedSwitchProfile.ShutdownCommands;
        string label = string.IsNullOrWhiteSpace(port.Description) ? port.PortName : $"{port.PortName} ({port.Description})";

        SetPending(new PendingChange(
            port.IsAdminDown ? $"Enable {label}?" : $"Shut down {label}?",
            template.Select(c => string.Format(c, port.PortName)).ToArray()));
    }

    private async Task ConfirmAsync()
    {
        var change = _pending;
        SetPending(null);
        if (change == null) return;

        if (await RunInTerminalAsync(change.Commands))
            RefreshWhenConsoleIdle(500);
    }

    // ------------------------------------------------------------------ export options

    public ObservableCollection<ExportItem> ExportItems { get; } = new();

    private bool _exportAsJson;
    public bool ExportAsJson
    {
        get => _exportAsJson;
        set
        {
            if (SetProperty(ref _exportAsJson, value)) OnPropertyChanged(nameof(ExportAsText));
        }
    }

    public bool ExportAsText
    {
        get => !ExportAsJson;
        set => ExportAsJson = !value;
    }

    private bool _includePortTable = true;
    public bool IncludePortTable
    {
        get => _includePortTable;
        set => SetProperty(ref _includePortTable, value);
    }

    private void RebuildExportItems()
    {
        ExportItems.Clear();
        foreach (var (title, command) in _selectedSwitchProfile.ExportCommands)
            ExportItems.Add(new ExportItem(title, command));
    }

    private async Task SaveTerminalLogAsync()
    {
        if (_fileDialogs == null) return;

        string? path = await _fileDialogs.PickSaveFileAsync("Save terminal log", $"console_{DateTime.Now:yyyyMMdd_HHmmss}.txt");
        if (string.IsNullOrEmpty(path)) return;

        try
        {
            await System.IO.File.WriteAllTextAsync(path, Terminal.GetAllText());
            StatusMessage = $"Saved {System.IO.Path.GetFileName(path)}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not save the log: {ex.Message}";
        }
    }

    // ------------------------------------------------------------------ small information dialog

    private string _infoTitle = "";
    private string _infoText = "";

    public bool IsInfoVisible => _infoTitle.Length > 0;
    public string InfoTitle => _infoTitle;
    public string InfoText => _infoText;

    private void ShowInfo(string title, string text)
    {
        _infoTitle = title;
        _infoText = text;
        OnPropertyChanged(nameof(InfoTitle));
        OnPropertyChanged(nameof(InfoText));
        OnPropertyChanged(nameof(IsInfoVisible));
    }
}
