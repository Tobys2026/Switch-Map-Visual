using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using System.Windows.Input;
using SwitchVisualMap.Models;
using SwitchVisualMap.Services;
using SwitchVisualMap.Terminal;

namespace SwitchVisualMap.ViewModels;

public partial class MainViewModel : ViewModelBase, IDisposable
{
    private readonly ISwitchConnectionService _consoleService;
    private readonly IFileDialogService? _fileDialogs;
    private IPortParser _portParser;

    // Connection Properties
    private string _selectedComPort = "";
    private int _baudRate = 9600;
    private bool _isLoading;
    private bool _autoConnect = true;
    private string _statusMessage = "";
    private PortInfo? _selectedPort;

    // State Machine
    private bool _isProfileSelectionRequired = true;
    private bool _isConnected;
    private bool _isLoginRequired;
    private bool _isPasswordRequired;
    private string _credentialInput = "";
    private bool _anyPortConnected;
    private int _promptRetries;
    private const int MaxPromptRetries = 5;
    private CancellationTokenSource? _pollingCancellation;

    private readonly SyslogEventParser _syslog = new();

    // Port table filter / sort, events log, poll freshness
    private string _portFilterText = "";
    private string _portFilterMode = "All";
    private string _sortKey = "port";
    private bool _sortDescending;
    private DateTime? _lastUpdatedUtc;
    private Timer? _ageTimer;
    private const int MaxEvents = 300;
    public static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(45);
    public static IReadOnlyList<string> FilterModes { get; } = new[] { "All", "Up", "Down", "Faults", "Admin down" };

    private static readonly Regex SwitchMacRegex = new Regex(
        @"(?:Base\s+ethernet\s+MAC\s+Address|Switch/Stack\s+Mac\s+Address|System\s+MAC\s+Address)\s*:?\s*(?<mac>[0-9a-fA-F]{2}[:\-][0-9a-fA-F]{2}[:\-][0-9a-fA-F]{2}[:\-][0-9a-fA-F]{2}[:\-][0-9a-fA-F]{2}[:\-][0-9a-fA-F]{2}|[0-9a-fA-F]{4}\.[0-9a-fA-F]{4}\.[0-9a-fA-F]{4}|[0-9a-fA-F]{12}|[0-9a-fA-F.:-]+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private string _switchBaseMac = "";
    private string _switchHostname = "";
    private string _cachedVersionOutput = "";
    private readonly HashSet<string> _unsupportedCommands = new();

    // Only one fetch/export may talk to the console at a time; extra requests are coalesced.
    private readonly SemaphoreSlim _fetchGate = new(1, 1);
    private volatile bool _refetchPending;
    private bool _pagingDisabled;
    private string? _workingNeighborCommand;
    private DateTime _lastTerminalInputUtc = DateTime.MinValue;
    private static readonly TimeSpan PollPauseAfterTyping = TimeSpan.FromSeconds(3);

    /// <summary>The screen the terminal tab draws. Fed with everything the switch sends, except the app's own hidden polls.</summary>
    public TerminalEmulator Terminal { get; } = new();

    // Terminal input is held back while the app itself is talking to the switch, so keystrokes never land in a poll
    private readonly object _inputLock = new();
    private readonly StringBuilder _queuedInput = new();
    private bool _consoleBusy;
    private CancellationTokenSource? _idleRefreshCts;
    private DateTime _lastTerminalDataUtc = DateTime.MinValue;
    private static readonly Regex CleanPromptRegex = new(@"^[^\s()]+[#>]$", RegexOptions.Compiled);
    private string _pollingNote = "";
    private bool _showPollsInTerminal;

    private SwitchProfile _selectedSwitchProfile = SwitchProfiles.Cisco;
    public SwitchProfile SelectedSwitchProfile
    {
        get => _selectedSwitchProfile;
        set
        {
            if (SetProperty(ref _selectedSwitchProfile, value))
            {
                RebuildExportItems();
                NotifyPortActions();
                // Swap parser when profile changes
                _portParser = value?.VendorName switch
                {
                    "Dell" => new DellPortParser(),
                    _      => new PortParser()   // default Cisco
                };
            }
        }
    }

    public List<SwitchProfile> AvailableSwitchProfiles { get; }

    public MainViewModel(IFileDialogService? fileDialogs = null, ISwitchConnectionService? consoleService = null)
    {
        _fileDialogs = fileDialogs;
        _consoleService = consoleService ?? new SerialConsoleService();
        _portParser = new PortParser();
        AvailableSwitchProfiles = SwitchProfiles.All;
        SelectedSwitchProfile = SwitchProfiles.Cisco;

        Ports = new ObservableCollection<PortInfo>();
        AvailableComPorts = new ObservableCollection<string>();

        DetectPortsCommand = new RelayCommand(DetectPorts);
        ConnectCommand = new RelayCommand(async () => await ConnectAsync());
        SubmitCredentialCommand = new RelayCommand(async () => await SubmitCredentialAsync());
        RefreshCommand = new RelayCommand(async () => await FetchSwitchDataAsync());
        SelectPortCommand = new RelayCommand(param => SelectedPort = param as PortInfo);
        ClearVlanFilterCommand = new RelayCommand(() => { ActiveVlanFilter = null; SelectedVlan = null; });
        SortCommand = new RelayCommand(param => { if (param is string k) SortBy(k); });
        ClearConsoleCommand = new RelayCommand(ClearConsole);
        ClearEventsCommand = new RelayCommand(() => Events.Clear());
        ExportCommand = new RelayCommand(async () => await ExportConfigAsync());
        SelectProfileCommand = new RelayCommand(param =>
        {
            if (param is SwitchProfile profile)
            {
                SelectedSwitchProfile = profile;
                IsProfileSelectionRequired = false;
                DetectPorts();
            }
        });

        _consoleService.DataReceived += OnDataReceived;

        InitializeShell();

        // DetectPorts is deferred until profile selection
    }

    public ObservableCollection<string> AvailableComPorts { get; }

    public bool AutoConnect
    {
        get => _autoConnect;
        set => SetProperty(ref _autoConnect, value);
    }

    public string SelectedComPort
    {
        get => _selectedComPort;
        set
        {
            if (SetProperty(ref _selectedComPort, value))
            {
                if (!IsProfileSelectionRequired && AutoConnect && !string.IsNullOrEmpty(value) && !IsConnected)
                {
                    Task.Run(async () => await ConnectAsync());
                }
            }
        }
    }

    public int BaudRate
    {
        get => _baudRate;
        set => SetProperty(ref _baudRate, value);
    }

    public bool IsLoading
    {
        get => _isLoading;
        set => SetProperty(ref _isLoading, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        set => SetProperty(ref _statusMessage, value);
    }

    public PortInfo? SelectedPort
    {
        get => _selectedPort;
        set
        {
            var previous = _selectedPort;
            if (SetProperty(ref _selectedPort, value))
                OnSelectedPortChanged(previous, value);
        }
    }

    // UI States
    public bool IsConnected
    {
        get => _isConnected;
        set
        {
            if (SetProperty(ref _isConnected, value))
            {
                OnPropertyChanged(nameof(ConnectionSummary));
                OnPropertyChanged(nameof(ConnectionState));
                OnPropertyChanged(nameof(LastUpdatedText));
                OnPropertyChanged(nameof(IsStale));
                OnPropertyChanged(nameof(ConnectButtonText));
                NotifyPortActions();
            }
        }
    }

    public bool AnyPortConnected
    {
        get => _anyPortConnected;
        set => SetProperty(ref _anyPortConnected, value);
    }

    public bool IsProfileSelectionRequired
    {
        get => _isProfileSelectionRequired;
        set => SetProperty(ref _isProfileSelectionRequired, value);
    }

    public bool IsLoginRequired
    {
        get => _isLoginRequired;
        set
        {
            if (SetProperty(ref _isLoginRequired, value))
            {
                OnPropertyChanged(nameof(IsCredentialPromptVisible));
                OnPropertyChanged(nameof(CredentialPromptLabel));
            }
        }
    }

    public bool IsPasswordRequired
    {
        get => _isPasswordRequired;
        set
        {
            if (SetProperty(ref _isPasswordRequired, value))
            {
                OnPropertyChanged(nameof(IsCredentialPromptVisible));
                OnPropertyChanged(nameof(CredentialPromptLabel));
            }
        }
    }

    public bool IsCredentialPromptVisible => IsLoginRequired || IsPasswordRequired;

    public string CredentialPromptLabel => IsPasswordRequired ? "Password:" : IsLoginRequired ? "Username:" : "Enter Input:";

    public string CredentialInput
    {
        get => _credentialInput;
        set => SetProperty(ref _credentialInput, value);
    }

    public ObservableCollection<PortInfo> Ports { get; }

    /// <summary>What the port table shows: <see cref="Ports"/> after filter and sort.</summary>
    public ObservableCollection<PortInfo> FilteredPorts { get; } = new();

    public ObservableCollection<EventEntry> Events { get; } = new();

    /// <summary>VLANs known from the switch (names) plus any id seen on a port, for the VLANs tab.</summary>
    public ObservableCollection<VlanInfo> Vlans { get; } = new();

    private VlanInfo? _selectedVlan;
    public VlanInfo? SelectedVlan
    {
        get => _selectedVlan;
        set
        {
            if (SetProperty(ref _selectedVlan, value) && value != null)
            {
                ActiveVlanFilter = value;       // pick a VLAN to see its ports in the table
                CurrentPage = "Ports";
            }
        }
    }

    private VlanInfo? _activeVlanFilter;

    /// <summary>VLAN the table is currently limited to (exact id match), or null.</summary>
    public VlanInfo? ActiveVlanFilter
    {
        get => _activeVlanFilter;
        set { if (SetProperty(ref _activeVlanFilter, value)) RefreshFilteredPorts(); }
    }

    public ICommand ClearVlanFilterCommand { get; private set; } = null!;

    private Dictionary<string, string> _vlanNames = new();
    private bool _vlanFetched;
    private int _pollsSinceVlan;
    private const int VlanRefreshEveryPolls = 8;

    public string PortFilterText
    {
        get => _portFilterText;
        set { if (SetProperty(ref _portFilterText, value ?? "")) RefreshFilteredPorts(); }
    }

    public string PortFilterMode
    {
        get => _portFilterMode;
        set { if (SetProperty(ref _portFilterMode, value ?? "All")) RefreshFilteredPorts(); }
    }

    public ICommand SortCommand { get; private set; } = null!;
    public ICommand ClearConsoleCommand { get; private set; } = null!;
    public ICommand ClearEventsCommand { get; private set; } = null!;

    public string PortHeader => Header("port", "Port");
    public string NameHeader => Header("name", "Description");
    public string VlanHeader => Header("vlan", "VLAN");
    public string SpeedHeader => Header("speed", "Speed");
    public string StatusHeader => Header("status", "State");

    private string Header(string key, string label) =>
        _sortKey != key ? label : label + (_sortDescending ? " ▼" : " ▲");

    public string PortCountsText
    {
        get
        {
            if (Ports.Count == 0) return "";
            int up = Ports.Count(p => p.IsUp);
            int down = Ports.Count(p => p.IsDown);
            int disabled = Ports.Count(p => p.VisualState == "disabled");
            int fault = Ports.Count(p => p.IsFault);
            string text = $"{Ports.Count} ports   {up} up   {down} down";
            if (disabled > 0) text += $"   {disabled} admin down";
            if (fault > 0) text += $"   {fault} fault";
            return text;
        }
    }

    public bool HasFaults => Ports.Any(p => p.IsFault);

    public string ShownCountText => FilteredPorts.Count == Ports.Count
        ? ""
        : $"{FilteredPorts.Count}/{Ports.Count}";

    public string ConnectionSummary => IsConnected
        ? $"{SelectedComPort.Replace("/dev/", "")} {BaudRate} 8N1"
        : "";

    public string ConnectionState => IsConnected ? "Connected" : "Not connected";

    public string HostnameDisplay => string.IsNullOrEmpty(_switchHostname) ? "" : _switchHostname;

    public string LastUpdatedText
    {
        get
        {
            if (_lastUpdatedUtc is not { } t) return "";
            return "Polled " + t.ToLocalTime().ToString("HH:mm:ss");
        }
    }

    public bool IsStale => IsConnected && _lastUpdatedUtc is { } t && DateTime.UtcNow - t > StaleAfter;

    private void AddEvent(string text, EventSeverity severity = EventSeverity.Info)
    {
        var entry = new EventEntry(DateTime.Now, text, severity);
        UiDispatcher.Post(() =>
        {
            Events.Insert(0, entry);
            while (Events.Count > MaxEvents) Events.RemoveAt(Events.Count - 1);
        });
    }

    /// <summary>Rebuilds the table rows from <see cref="Ports"/>; call after any change to ports, filter or sort.</summary>
    public void RefreshFilteredPorts()
    {
        IEnumerable<PortInfo> q = Ports;

        q = _portFilterMode switch
        {
            "Up" => q.Where(p => p.IsUp),
            "Down" => q.Where(p => p.IsDown),
            "Faults" => q.Where(p => p.IsFault),
            "Admin down" => q.Where(p => p.VisualState == "disabled"),
            _ => q
        };

        if (_activeVlanFilter != null)
            q = q.Where(p => p.Vlan == _activeVlanFilter.Id && !p.IsTrunk);

        string text = _portFilterText.Trim();
        if (text.Length > 0)
        {
            q = q.Where(p =>
                p.PortName.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                p.Description.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                p.Vlan.Equals(text, StringComparison.OrdinalIgnoreCase) ||
                p.VlanName.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                p.MacAddresses.Any(m => MacMatches(m, text)));
        }

        if (_sortKey != "port")
        {
            Func<PortInfo, object> key = _sortKey switch
            {
                "name" => p => p.Description.ToLowerInvariant(),
                "vlan" => p => int.TryParse(p.Vlan, out int v) ? v : int.MaxValue,
                "speed" => p => p.IsUp ? SpeedMbps(p.Speed) : -1,
                "status" => p => p.StateText,
                _ => p => 0
            };
            q = _sortDescending ? q.OrderByDescending(key) : q.OrderBy(key);
        }
        else
        {
            // Table default is natural port order (Gi1/0/2 before Gi1/0/10); the faceplate keeps its odd/even layout.
            q = _sortDescending
                ? q.OrderByDescending(p => p.PortName, NaturalComparer.Instance)
                : q.OrderBy(p => p.PortName, NaturalComparer.Instance);
        }

        var rows = q.ToList();
        var selected = SelectedPort;

        if (!FilteredPorts.SequenceEqual(rows))
        {
            FilteredPorts.Clear();
            foreach (var r in rows) FilteredPorts.Add(r);
        }

        if (selected != null && SelectedPort != selected)
            SelectedPort = selected;

        OnPropertyChanged(nameof(PortCountsText));
        OnPropertyChanged(nameof(HasFaults));
        OnPropertyChanged(nameof(ShownCountText));
    }

    private static int SpeedMbps(string speed)
    {
        string f = PortInfo.FormatSpeed(speed);
        if (f.EndsWith("G") && double.TryParse(f.TrimEnd('G'), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double g)) return (int)(g * 1000);
        if (f.EndsWith("M") && int.TryParse(f.TrimEnd('M'), out int m)) return m;
        return 0;
    }

    /// <summary>Matches a typed fragment against a MAC regardless of separator style (aa:bb, aabb., aa-bb).</summary>
    private static bool MacMatches(string mac, string text)
    {
        static string Strip(string s) => new string(s.Where(Uri.IsHexDigit).ToArray());
        string needle = Strip(text);
        return needle.Length >= 2 && Strip(mac).Contains(needle, StringComparison.OrdinalIgnoreCase);
    }

    private void SortBy(string key)
    {
        if (_sortKey == key) _sortDescending = !_sortDescending;
        else { _sortKey = key; _sortDescending = false; }
        OnPropertyChanged(nameof(PortHeader));
        OnPropertyChanged(nameof(NameHeader));
        OnPropertyChanged(nameof(VlanHeader));
        OnPropertyChanged(nameof(SpeedHeader));
        OnPropertyChanged(nameof(StatusHeader));
        RefreshFilteredPorts();
    }

    private void ClearConsole()
    {
        // Keep the prompt line, so the app still knows the console is idle and can keep refreshing
        string prompt = Terminal.CurrentLineText();
        Terminal.Clear();
        Terminal.Feed(prompt);
    }

    private void StartAgeTimer()
    {
        _ageTimer ??= new Timer(_ => UiDispatcher.Post(() =>
        {
            OnPropertyChanged(nameof(LastUpdatedText));
            OnPropertyChanged(nameof(IsStale));
        }), null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
    }

    public ICommand DetectPortsCommand { get; }
    public ICommand ConnectCommand { get; }
    public ICommand SubmitCredentialCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand SelectPortCommand { get; }
    public ICommand ExportCommand { get; }
    public ICommand SelectProfileCommand { get; }

    private void DetectPorts()
    {
        AvailableComPorts.Clear();
        var ports = _consoleService.GetAvailablePorts();
        foreach (var port in ports)
        {
            AvailableComPorts.Add(port);
        }

        if (AvailableComPorts.Count > 0)
        {
            if (!AvailableComPorts.Contains(SelectedComPort))
            {
                SelectedComPort = AvailableComPorts[0];
            }
            else
            {
                if (AutoConnect && !IsConnected)
                {
                    Task.Run(async () => await ConnectAsync());
                }
            }

            if (AutoConnect)
            {
                StatusMessage = $"Detected {AvailableComPorts.Count} COM ports. Auto-connecting...";
            }
            else
            {
                StatusMessage = $"Detected {AvailableComPorts.Count} COM ports.";
            }
        }
        else
        {
            SelectedComPort = "";
            StatusMessage = "No COM ports detected. Please connect the console cable.";
        }
    }

    private async Task ConnectAsync()
    {
        if (string.IsNullOrEmpty(SelectedComPort)) return;

        StopPolling();
        _promptRetries = 0;
        IsConnected = false;
        AnyPortConnected = false;
        _switchBaseMac = "";
        _switchHostname = "";
        _cachedVersionOutput = "";
        _unsupportedCommands.Clear();
        _vlanNames = new();
        _vlanFetched = false;
        _pagingDisabled = false;
        _workingNeighborCommand = null;

        Terminal.Clear();

        IsLoading = true;
        StatusMessage = $"Connecting to {SelectedComPort}…";

        try
        {
            string output = await _consoleService.ConnectAsync(SelectedComPort, BaudRate);
            AnalyzePrompt(output);
        }
        catch (UnauthorizedAccessException)
        {
            StatusMessage = $"Connection failed: {SelectedComPort} is currently in use by another program (e.g. PuTTY, TeraTerm). Please close it and retry.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Connection failed: {ex.Message}";
        }
        finally
        {
            IsLoading = false;
        }
    }

    private async Task SubmitCredentialAsync()
    {
        if (string.IsNullOrEmpty(CredentialInput)) return;

        IsLoading = true;
        string cred = CredentialInput;
        CredentialInput = ""; // Clear immediately for security

        try
        {
            string output = await _consoleService.SendCredentialsAsync(cred);
            AnalyzePrompt(output);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error sending credentials: {ex.Message}";
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void AnalyzePrompt(string output)
    {
        string trimmed = output.TrimEnd();

        IsLoginRequired = false;
        IsPasswordRequired = false;

        if (trimmed.EndsWith("username:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.EndsWith("user name:", StringComparison.OrdinalIgnoreCase) ||
            trimmed.EndsWith("login:", StringComparison.OrdinalIgnoreCase))
        {
            IsLoginRequired = true;
            StatusMessage = "Login required: Enter Username.";
        }
        else if (trimmed.EndsWith("password:", StringComparison.OrdinalIgnoreCase))
        {
            IsPasswordRequired = true;
            StatusMessage = "Login required: Enter Password.";
        }
        else if (_selectedSwitchProfile.PromptTerminators.Any(t => trimmed.EndsWith(t))
                 && !trimmed.EndsWith(">"))  // '#' matched — privileged mode
        {
            string lastLine = trimmed.Split('\n').Last().Trim();
            string terminator = _selectedSwitchProfile.PromptTerminators
                .FirstOrDefault(t => lastLine.EndsWith(t)) ?? "#";
            string rawHostname = lastLine.Substring(0, lastLine.Length - terminator.Length).Trim();
            _switchHostname = Regex.Replace(rawHostname, @"\([^)]*\)", "").Trim();

            _promptRetries = 0;
            IsConnected = true;
            OnPropertyChanged(nameof(HostnameDisplay));
            AddEvent($"Console connected: {SelectedComPort} @ {BaudRate}" +
                     (string.IsNullOrEmpty(_switchHostname) ? "" : $", host {_switchHostname}"));
            StatusMessage = "Reading switch…";
            Task.Run(async () => await FetchSwitchDataAsync());
            StartPolling();
        }
        else if (trimmed.EndsWith(">"))
        {
            StatusMessage = "Entering privileged mode (enable)...";
            Task.Run(async () =>
            {
                try
                {
                    string enableOutput = await _consoleService.ExecuteCommandAsync(
                        _selectedSwitchProfile.EnableCommand);
                    UiDispatcher.Invoke(() => AnalyzePrompt(enableOutput));
                }
                catch (Exception ex)
                {
                    UiDispatcher.Invoke(() => StatusMessage = $"Connection lost: {ex.Message}");
                }
            });
        }
        else
        {
            // Try sending another enter to force a prompt, but give up after a few attempts
            if (++_promptRetries > MaxPromptRetries)
            {
                _promptRetries = 0;
                StatusMessage = "No switch prompt received. Check the COM port, cable and baud rate, then reconnect.";
                return;
            }

            StatusMessage = $"Waiting for switch prompt... (attempt {_promptRetries}/{MaxPromptRetries})";
            Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(1000);
                    string newOutput = await _consoleService.ExecuteCommandAsync("");
                    UiDispatcher.Invoke(() => AnalyzePrompt(newOutput));
                }
                catch (Exception ex)
                {
                    UiDispatcher.Invoke(() => StatusMessage = $"Connection lost: {ex.Message}");
                }
            });
        }
    }

    private void OnDataReceived(string data, bool isSilent)
    {
        if (!isSilent)
        {
            _lastTerminalDataUtc = DateTime.UtcNow;
            Terminal.Feed(data);
        }

        // Real-time local state updates from syslog messages (instant visual feedback)
        var events = _syslog.Feed(data, out bool linkActivity);
        foreach (var syslogEvent in events)
        {
            var captured = syslogEvent;
            UiDispatcher.Post(() => ApplySyslogEvent(captured));
        }

        // A link change also triggers a full re-sync once the switch console output has settled
        if (linkActivity && IsConnected && !IsLoading)
            RefreshWhenConsoleIdle(1500);
    }

    private PortInfo? FindPort(string rawPortName)
    {
        string normalized = _portParser.NormalizePortName(rawPortName);
        return Ports.FirstOrDefault(p =>
            _portParser.NormalizePortName(p.PortName).Equals(normalized, StringComparison.OrdinalIgnoreCase));
    }

    private void ApplySyslogEvent(SyslogEvent syslogEvent)
    {
        var port = FindPort(syslogEvent.Port);
        if (port == null)
            return;

        switch (syslogEvent.Kind)
        {
            case SyslogEventKind.LinkDown:
                AddEvent($"{port.PortName} link down", EventSeverity.Warning);
                port.Status = "notconnect";
                port.MacAddresses = new List<string>();
                port.IsLoopback = false;
                break;
            case SyslogEventKind.LinkUp:
                AddEvent($"{port.PortName} link up");
                port.Status = "connected";
                break;
            case SyslogEventKind.LoopbackDetected:
                AddEvent($"{port.PortName} loopback detected", EventSeverity.Fault);
                port.IsLoopback = true;
                break;
            case SyslogEventKind.LoopbackCleared:
                AddEvent($"{port.PortName} loopback cleared");
                port.IsLoopback = false;
                break;
        }

        RefreshFilteredPorts();

        AnyPortConnected = Ports.Any(p =>
            p.Status.Equals("connected", StringComparison.OrdinalIgnoreCase) || p.HasMacAddress);
    }

    /// <summary>True when the cursor sits on an empty exec prompt, e.g. "Switch#". Not true mid-command, in config mode or inside a pager.</summary>
    public bool IsAtCleanPrompt => CleanPromptRegex.IsMatch(Terminal.CurrentLineText().Trim());

    /// <summary>Sends what the user typed or pasted in the terminal to the switch.</summary>
    public void SendTerminalInput(string text)
    {
        if (string.IsNullOrEmpty(text) || !_consoleService.IsConnected)
            return;

        _lastTerminalInputUtc = DateTime.UtcNow;

        lock (_inputLock)
        {
            if (_consoleBusy)
                _queuedInput.Append(text);
            else
                _consoleService.SendRaw(text);
        }

        // After a command has run, bring the port map back in line with what the switch now says
        if (text.Contains('\r') || text.Contains('\n'))
            RefreshWhenConsoleIdle(2000);
    }

    private void SetConsoleBusy(bool busy)
    {
        lock (_inputLock)
        {
            _consoleBusy = busy;
            if (!busy && _queuedInput.Length > 0)
            {
                string queued = _queuedInput.ToString();
                _queuedInput.Clear();
                if (_consoleService.IsConnected)
                    _consoleService.SendRaw(queued);
            }
        }
    }

    /// <summary>Waits until the console is idle at a clean prompt, then re-reads the switch. The latest request wins.</summary>
    private void RefreshWhenConsoleIdle(int initialDelayMs)
    {
        _idleRefreshCts?.Cancel();
        var cts = new CancellationTokenSource();
        _idleRefreshCts = cts;

        Task.Run(async () =>
        {
            try
            {
                await Task.Delay(initialDelayMs, cts.Token);
                for (int i = 0; i < 60 && !cts.IsCancellationRequested; i++)
                {
                    bool quiet = DateTime.UtcNow - _lastTerminalInputUtc > TimeSpan.FromSeconds(2) &&
                                 DateTime.UtcNow - _lastTerminalDataUtc > TimeSpan.FromMilliseconds(800);
                    if (quiet && IsAtCleanPrompt && IsConnected)
                    {
                        await FetchSwitchDataAsync();
                        return;
                    }
                    await Task.Delay(500, cts.Token);
                }
            }
            catch (OperationCanceledException) { }
        });
    }

    public string PollingNote
    {
        get => _pollingNote;
        private set => SetProperty(ref _pollingNote, value);
    }

    /// <summary>Debug aid: show the app's own show-commands in the terminal instead of running them hidden.</summary>
    public bool ShowPollsInTerminal
    {
        get => _showPollsInTerminal;
        set => SetProperty(ref _showPollsInTerminal, value);
    }

    private bool PollSilent => !_showPollsInTerminal;

    private void HandleConsoleLost()
    {
        UiDispatcher.Invoke(() =>
        {
            IsConnected = false;
            AnyPortConnected = false;
            StopPolling();
            AddEvent("Console disconnected", EventSeverity.Warning);
            StatusMessage = "Console disconnected";
        });
    }

    /// <summary>
    /// Runs a fetch unless one is already in flight. A manual refresh or link event that arrives mid-fetch
    /// is remembered and re-run once afterwards, so the map never ends up stale; background polls are just skipped.
    /// </summary>
    private async Task FetchSwitchDataAsync(bool isBackgroundPoll = false)
    {
        if (!await _fetchGate.WaitAsync(0))
        {
            if (!isBackgroundPoll)
                _refetchPending = true;
            return;
        }

        SetConsoleBusy(true);
        try
        {
            do
            {
                _refetchPending = false;
                await FetchSwitchDataCoreAsync(isBackgroundPoll);
            }
            while (_refetchPending && _consoleService.IsConnected);
        }
        finally
        {
            SetConsoleBusy(false);
            _fetchGate.Release();
        }
    }

    private async Task FetchSwitchDataCoreAsync(bool isBackgroundPoll)
    {
        if (!_consoleService.IsConnected)
        {
            HandleConsoleLost();
            return;
        }

        IsLoading = true;
        StatusMessage = "Fetching interface status...";

        try
        {
            // Paging only needs turning off once per console session
            if (!_pagingDisabled)
            {
                await _consoleService.ExecuteCommandAsync(_selectedSwitchProfile.DisablePagingCommand, silent: PollSilent);
                _pagingDisabled = true;
            }

            // Retrieve base MAC address of the switch if not already cached
            if (string.IsNullOrEmpty(_switchBaseMac))
            {
                StatusMessage = "Retrieving base MAC address...";
                string macCmd = _selectedSwitchProfile.VendorName == "Dell" ? "show system" : _selectedSwitchProfile.ShowVersionCommand;
                string output = await _consoleService.ExecuteCommandAsync(macCmd, silent: PollSilent);
                if (_selectedSwitchProfile.VendorName != "Dell")
                {
                    _cachedVersionOutput = output;
                }

                var macMatch = SwitchMacRegex.Match(output);
                if (macMatch.Success)
                {
                    _switchBaseMac = PortParser.FormatMacAddress(macMatch.Groups["mac"].Value);
                }

                // Spanning Tree fallback to extract the switch MAC address if version/system commands didn't return it
                if (string.IsNullOrEmpty(_switchBaseMac))
                {
                    StatusMessage = "Retrieving MAC from Spanning Tree...";
                    string stpOutput = await _consoleService.ExecuteCommandAsync("show spanning-tree", silent: PollSilent);

                    // Match "Address <MAC>" or "Bridge Address <MAC>" or similar
                    var stpMatch = Regex.Match(stpOutput, @"(?:Address|Bridge\s+Address)\s*:?\s*(?<mac>[0-9a-fA-F]{2}[:\-][0-9a-fA-F]{2}[:\-][0-9a-fA-F]{2}[:\-][0-9a-fA-F]{2}[:\-][0-9a-fA-F]{2}[:\-][0-9a-fA-F]{2}|[0-9a-fA-F]{4}\.[0-9a-fA-F]{4}\.[0-9a-fA-F]{4}|[0-9a-fA-F.:-]+)", RegexOptions.IgnoreCase);
                    if (stpMatch.Success)
                    {
                        _switchBaseMac = PortParser.FormatMacAddress(stpMatch.Groups["mac"].Value);
                    }
                }
            }

            StatusMessage = "Fetching interface status...";
            string statusOutput = await _consoleService.ExecuteCommandAsync(_selectedSwitchProfile.ShowStatusCommand, silent: PollSilent);

            StatusMessage = "Fetching MAC address table...";
            string macOutput = await _consoleService.ExecuteCommandAsync(_selectedSwitchProfile.ShowMacTableCommand, silent: PollSilent);

            if (macOutput.Contains("Invalid input") || string.IsNullOrWhiteSpace(macOutput))
            {
                StatusMessage = "Retrying MAC Address Table fallback command...";
                macOutput = await _consoleService.ExecuteCommandAsync(_selectedSwitchProfile.ShowMacTableFallbackCommand, silent: PollSilent);
            }



            await RefreshVlanNamesAsync(isBackgroundPoll);

            var parsedPorts = _portParser.ParseStatus(statusOutput);
            var parsedMacs = _portParser.ParseMacAddresses(macOutput);

            if (parsedPorts.Count == 0)
            {
                UiDispatcher.Invoke(() =>
                {
                    StatusMessage = "No interfaces found. Check connection or user privileges.";
                    if (!isBackgroundPoll)
                    {
                        Ports.Clear();
                        RebuildFaceplate();
                    }
                });
                return;
            }

            if (isBackgroundPoll && Ports.Count > 0 && parsedPorts.Count < Ports.Count)
            {
                UiDispatcher.Invoke(() =>
                {
                    StatusMessage = "Received incomplete port list. Preserving current visual map.";
                });
                return;
            }

            StatusMessage = "Checking for loopback ports...";
            string cdpOutput = await GetNeighborOutputAsync();
            var loopbackPorts = _portParser.ParseCdpLoopbackPorts(cdpOutput, _switchHostname, _switchBaseMac);

            // Merge MACs
            foreach (var port in parsedPorts)
            {
                port.VlanName = _vlanNames.TryGetValue(port.Vlan, out var vlanName) ? vlanName : "";

                string normalizedPortName = _portParser.NormalizePortName(port.PortName);
                var matchedMacs = parsedMacs
                    .Where(m => _portParser.NormalizePortName(m.PortName).Equals(normalizedPortName, StringComparison.OrdinalIgnoreCase))
                    .Select(m => m.MacAddress)
                    .ToList();

                port.MacAddresses = matchedMacs;

                // CDP-based loopback detection
                if (loopbackPorts.Contains(_portParser.NormalizePortName(port.PortName), StringComparer.OrdinalIgnoreCase))
                {
                    port.IsLoopback = true;
                }

                // Preserve existing loopback state
                var existingPort = Ports.FirstOrDefault(p => _portParser.NormalizePortName(p.PortName).Equals(normalizedPortName, StringComparison.OrdinalIgnoreCase));
                if (existingPort != null && !port.IsLoopback)
                {
                    port.IsLoopback = existingPort.IsLoopback;
                }
            }

            // Dynamic layout calculation based on parsed ports
            var orderedPorts = CalculatePhysicalLayout(parsedPorts);

            bool anyConnected = parsedPorts.Any(p =>
                p.Status.Equals("connected", StringComparison.OrdinalIgnoreCase) ||
                p.HasMacAddress);

            UiDispatcher.Invoke(() =>
            {
                AnyPortConnected = anyConnected;

                if (Ports.Count != orderedPorts.Count)
                {
                    Ports.Clear();
                    foreach (var port in orderedPorts)
                    {
                        Ports.Add(port);
                    }
                }
                else
                {
                    for (int i = 0; i < orderedPorts.Count; i++)
                    {
                        var newPort = orderedPorts[i];
                        var existingPort = Ports[i];

                        if (existingPort.PortName.Equals(newPort.PortName, StringComparison.OrdinalIgnoreCase))
                        {
                            if (existingPort.StateText != newPort.StateText)
                            {
                                var severity = newPort.IsFault ? EventSeverity.Fault
                                    : existingPort.IsUp && !newPort.IsUp ? EventSeverity.Warning
                                    : EventSeverity.Info;
                                AddEvent($"{newPort.PortName} {existingPort.StateText} → {newPort.StateText}", severity);
                            }

                            existingPort.Status = newPort.Status;
                            existingPort.Description = newPort.Description;
                            existingPort.Vlan = newPort.Vlan;
                            existingPort.VlanName = newPort.VlanName;
                            existingPort.Duplex = newPort.Duplex;
                            existingPort.Speed = newPort.Speed;
                            existingPort.Type = newPort.Type;
                            existingPort.IsUplink = newPort.IsUplink;
                            existingPort.IsLoopback = newPort.IsLoopback;

                            if (!existingPort.MacAddresses.SequenceEqual(newPort.MacAddresses))
                            {
                                existingPort.MacAddresses = newPort.MacAddresses;
                            }
                        }
                        else
                        {
                            // Fallback if port names or order mismatch
                            Ports.Clear();
                            foreach (var p in orderedPorts)
                            {
                                Ports.Add(p);
                            }
                            break;
                        }
                    }
                }

                if (SelectedPort == null && Ports.Count > 0)
                {
                    SelectedPort = Ports[0];
                }

                _lastUpdatedUtc = DateTime.UtcNow;
                RebuildFaceplate();
                RebuildVlanList();
                RefreshFilteredPorts();
                OnPropertyChanged(nameof(LastUpdatedText));
                OnPropertyChanged(nameof(IsStale));
                OnPropertyChanged(nameof(HostnameDisplay));
                StartAgeTimer();
            });

            StatusMessage = "";
        }
        catch (Exception ex)
        {
            if (_consoleService.IsConnected)
                StatusMessage = $"Error fetching data: {ex.Message}";
            else
                HandleConsoleLost();
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>
    /// VLAN names rarely change, so they are read on the first fetch, on a manual refresh, and every few polls.
    /// A switch that rejects the command just leaves the ids unnamed.
    /// </summary>
    private async Task RefreshVlanNamesAsync(bool isBackgroundPoll)
    {
        string command = _selectedSwitchProfile.ShowVlanCommand;
        if (string.IsNullOrEmpty(command)) return;

        bool due = !_vlanFetched || !isBackgroundPoll || ++_pollsSinceVlan >= VlanRefreshEveryPolls;
        if (!due) return;

        StatusMessage = "Reading VLAN names...";
        string output = await _consoleService.ExecuteCommandAsync(command, silent: PollSilent);
        _vlanFetched = true;
        _pollsSinceVlan = 0;

        if (CliOutput.IsErrorResponse(output)) return;

        var names = _portParser.ParseVlanNames(output);
        if (names.Count > 0)
            _vlanNames = names;
    }

    private void RebuildVlanList()
    {
        var counts = Ports
            .Where(p => !p.IsTrunk && !string.IsNullOrWhiteSpace(p.Vlan) && int.TryParse(p.Vlan, out _))
            .GroupBy(p => p.Vlan)
            .ToDictionary(g => g.Key, g => g.Count());

        var ids = new HashSet<string>(_vlanNames.Keys);
        ids.UnionWith(counts.Keys);

        var rows = ids
            .OrderBy(id => int.Parse(id))
            .Select(id => new VlanInfo(id, _vlanNames.GetValueOrDefault(id, ""), counts.GetValueOrDefault(id),
                string.Join(", ", Ports.Where(p => !p.IsTrunk && p.Vlan == id)
                    .OrderBy(p => p.PortName, NaturalComparer.Instance)
                    .Select(p => Faceplate.Count > 1 ? p.ShortPortName : p.FaceLabel))))
            .ToList();

        if (Vlans.SequenceEqual(rows)) return;

        string? keep = SelectedVlan?.Id;
        Vlans.Clear();
        foreach (var r in rows) Vlans.Add(r);
        if (keep != null)
            _selectedVlan = rows.FirstOrDefault(r => r.Id == keep);
        OnPropertyChanged(nameof(SelectedVlan));
    }

    /// <summary>
    /// Runs the profile's neighbor command, falling back to the LLDP/CDP variants if the switch rejects it.
    /// The first command that works is remembered so later polls don't retry the failing ones.
    /// </summary>
    private async Task<string> GetNeighborOutputAsync()
    {
        string primary = _selectedSwitchProfile.ShowNeighborCommand;
        if (string.IsNullOrEmpty(primary))
            return "";

        var candidates = new List<string>();
        if (_workingNeighborCommand != null)
            candidates.Add(_workingNeighborCommand);
        candidates.Add(primary);
        if (primary.Contains("lldp", StringComparison.OrdinalIgnoreCase))
            candidates.AddRange(new[] { "show lldp neighbors", "show cdp neighbors detail", "show cdp neighbors" });
        else if (primary.Contains("cdp", StringComparison.OrdinalIgnoreCase))
            candidates.AddRange(new[] { "show cdp neighbors", "show lldp neighbors detail", "show lldp neighbors" });

        bool first = true;
        foreach (var cmd in candidates.Distinct())
        {
            try
            {
                if (!first)
                    StatusMessage = $"Neighbor command failed. Trying fallback: {cmd}...";
                first = false;

                string output = await _consoleService.ExecuteCommandAsync(cmd, silent: PollSilent);
                if (!CliOutput.IsErrorResponse(output))
                {
                    _workingNeighborCommand = cmd;
                    return output;
                }

                if (cmd == _workingNeighborCommand)
                    _workingNeighborCommand = null;
            }
            catch when (_consoleService.IsConnected)
            {
                // Try the next candidate
            }
        }

        return "";
    }

    /// <summary>
    /// Cisco switches typically alternate odd/even across the top and bottom rows.
    /// E.g. Top row: 1, 3, 5... Bottom row: 2, 4, 6...
    /// This method dynamically sorts any number of access and uplink ports into the correct visual flow.
    /// </summary>
    private List<PortInfo> CalculatePhysicalLayout(List<PortInfo> parsedPorts)
    {
        var orderedPorts = new List<PortInfo>();

        // Ensure IsUplink is dynamically set based on the presence of FastEthernet ports
        bool hasFaPorts = parsedPorts.Any(p => p.PortName.StartsWith("Fa", StringComparison.OrdinalIgnoreCase) || p.PortName.StartsWith("Fast", StringComparison.OrdinalIgnoreCase));
        foreach (var port in parsedPorts)
        {
            if (port.PortName.StartsWith("Te", StringComparison.OrdinalIgnoreCase) || port.PortName.StartsWith("Ten", StringComparison.OrdinalIgnoreCase))
            {
                port.IsUplink = true;
            }
            else if (port.PortName.StartsWith("Gi", StringComparison.OrdinalIgnoreCase) || port.PortName.StartsWith("Giga", StringComparison.OrdinalIgnoreCase))
            {
                port.IsUplink = hasFaPorts;
            }
            else
            {
                port.IsUplink = false;
            }
        }

        var accessPorts = parsedPorts.Where(p => !p.IsUplink).OrderBy(p => p.PortNumber).ToList();
        var uplinkPorts = parsedPorts.Where(p => p.IsUplink).OrderBy(p => p.PortNumber).ToList();

        var topRow = new List<PortInfo>();
        var bottomRow = new List<PortInfo>();

        // Sort Access ports (e.g. FastEthernet, GigabitEthernet)
        foreach (var port in accessPorts)
        {
            if (port.PortNumber % 2 != 0)
                topRow.Add(port);
            else
                bottomRow.Add(port);
        }

        // Sort Uplink ports (e.g. GigabitEthernet uplinks on FastEthernet switch, or TenGigabit)
        for (int i = 0; i < uplinkPorts.Count; i++)
        {
            // Uplinks are often grouped sequentially. Try to pair them vertically.
            if (i % 2 == 0)
                topRow.Add(uplinkPorts[i]);
            else
                bottomRow.Add(uplinkPorts[i]);
        }

        orderedPorts.AddRange(topRow);
        orderedPorts.AddRange(bottomRow);

        return orderedPorts;
    }

    private void StartPolling()
    {
        StopPolling();
        _pollingCancellation = new CancellationTokenSource();
        var token = _pollingCancellation.Token;

        Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    // Delay 15 seconds (minimizes background switch CPU load)
                    await Task.Delay(15000, token);

                    bool userTyping = DateTime.UtcNow - _lastTerminalInputUtc < PollPauseAfterTyping;
                    if (IsConnected && !IsLoading)
                    {
                        // Only talk to the switch when the terminal is sitting at a clean exec prompt; otherwise our
                        // show-commands would land in the user's half-typed line, config mode or a running command.
                        if (userTyping || !IsAtCleanPrompt)
                        {
                            PollingNote = "Auto-refresh paused";
                        }
                        else
                        {
                            PollingNote = "";
                            await FetchSwitchDataAsync(isBackgroundPoll: true);
                        }
                    }
                }
                catch (TaskCanceledException)
                {
                    break;
                }
                catch (Exception)
                {
                    // Ignore background polling errors so the app doesn't crash on transient serial noise
                }
            }
        }, token);
    }

    public void Dispose()
    {
        StopPolling();
        _ageTimer?.Dispose();
        _idleRefreshCts?.Cancel();
        _consoleService.DataReceived -= OnDataReceived;
        (_consoleService as IDisposable)?.Dispose();
    }

    private void StopPolling()
    {
        _pollingCancellation?.Cancel();
        _pollingCancellation?.Dispose();
        _pollingCancellation = null;
    }

    private async Task ExportConfigAsync()
    {
        if (!IsConnected)
        {
            StatusMessage = "Cannot export: Switch is not connected.";
            return;
        }

        DateTime exportTime = DateTime.Now;

        if (_fileDialogs == null)
        {
            StatusMessage = "Cannot export: no file dialog available.";
            return;
        }

        var selectedCommands = ExportItems.Where(i => i.IsSelected).ToDictionary(i => i.Title, i => i.Command);
        bool includePorts = IncludePortTable;
        if (selectedCommands.Count == 0 && !includePorts)
        {
            StatusMessage = "Nothing selected to export";
            return;
        }

        string? chosenPath = await _fileDialogs.PickSaveFileAsync(
            "Export",
            $"Switch_Export_{exportTime:yyyyMMdd_HHmmss}.{(ExportAsJson ? "json" : "txt")}");

        if (!string.IsNullOrEmpty(chosenPath))
        {
            IsLoading = true;
            StatusMessage = "Preparing to export switch diagnostics...";

            string filePath = chosenPath;
            bool isJson = filePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase);

            // Snapshot Ports on the dispatcher thread before starting background task
            List<PortInfo> portSnapshot = new List<PortInfo>();
            UiDispatcher.Invoke(() => portSnapshot = includePorts ? Ports.ToList() : new List<PortInfo>());

            // Run the entire export process inside a background Task to keep UI thread fully responsive
            _ = Task.Run(async () =>
            {
                // Hold the console exclusively so background polls can't interleave with the export
                await _fetchGate.WaitAsync();
                SetConsoleBusy(true);
                try
                {
                // Ensure paging is disabled first
                try
                {
                    await _consoleService.ExecuteCommandAsync(_selectedSwitchProfile.DisablePagingCommand, silent: true);
                }
                catch (Exception)
                {
                    // Ignore or log error
                }

                var commands = selectedCommands;

                var commandResults = new Dictionary<string, string>();

                foreach (var kvp in commands)
                {
                    string title = kvp.Key;
                    string cmd = kvp.Value;

                    if (_unsupportedCommands.Contains(cmd))
                    {
                        commandResults[title] = "Command not supported on this device.";
                        continue;
                    }

                    UiDispatcher.Invoke(() => StatusMessage = $"Exporting: Fetching {title}...");
                    try
                    {
                        string result = "";
                        if (cmd == "show version")
                        {
                            if (!string.IsNullOrEmpty(_switchBaseMac))
                            {
                                if (!string.IsNullOrEmpty(_cachedVersionOutput))
                                {
                                    result = _cachedVersionOutput + "\r\n\r\n[Note: Retrieved from cache to optimize export speed]";
                                }
                                else
                                {
                                    result = $"[Note: Switch Base MAC is already known ({_switchBaseMac}). show version skipped to optimize export speed]";
                                }
                            }
                            else
                            {
                                result = await _consoleService.ExecuteCommandAsync("show version", silent: true);
                                _cachedVersionOutput = result;
                                var macMatch = SwitchMacRegex.Match(result);
                                if (macMatch.Success)
                                {
                                    _switchBaseMac = PortParser.FormatMacAddress(macMatch.Groups["mac"].Value);
                                }
                            }
                        }
                        else
                        {
                            // Run export commands silently so they do NOT print in the UI terminal log box
                            result = await _consoleService.ExecuteCommandAsync(cmd, silent: true);

                            // Fallback check for MAC table syntax variations
                            if (title == "MAC Address Table" && (result.Contains("% Invalid input", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(result)))
                            {
                                string fallbackCmd = "show mac-address-table";
                                if (_unsupportedCommands.Contains(fallbackCmd))
                                {
                                    result = "Command not supported on this device.";
                                }
                                else
                                {
                                    result = await _consoleService.ExecuteCommandAsync(fallbackCmd, silent: true);
                                    if (result.Contains("% Invalid input", StringComparison.OrdinalIgnoreCase))
                                    {
                                        _unsupportedCommands.Add(fallbackCmd);
                                    }
                                }
                            }
                        }

                        if (result.Contains("% Invalid input", StringComparison.OrdinalIgnoreCase))
                        {
                            _unsupportedCommands.Add(cmd);
                            commandResults[title] = "Command not supported on this device.";
                        }
                        else
                        {
                            commandResults[title] = result;
                        }
                    }
                    catch (Exception ex)
                    {
                        commandResults[title] = $"Error executing '{cmd}': {ex.Message}";
                    }
                }

                // Write document to file
                try
                {
                    if (isJson)
                    {
                        // Export as JSON
                        var exportData = new
                        {
                            ExportTimestamp = exportTime,
                            BaseMacAddress = _switchBaseMac,
                            Commands = commandResults.Select(kvp => new { Name = kvp.Key, Command = commands[kvp.Key], Output = kvp.Value }),
                            Ports = portSnapshot.Select(p => new
                            {
                                p.PortName,
                                p.Description,
                                p.Status,
                                p.Vlan,
                                p.Duplex,
                                p.Speed,
                                p.Type,
                                p.IsLoopback,
                                p.MacAddresses
                            }).ToList()
                        };

                        string jsonContent = System.Text.Json.JsonSerializer.Serialize(exportData, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                        await System.IO.File.WriteAllTextAsync(filePath, jsonContent);
                    }
                    else
                    {
                        // Export as beautifully formatted Text
                        var sb = new StringBuilder();
                        string vendorUpper = _selectedSwitchProfile.VendorName.ToUpperInvariant();
                        sb.AppendLine("======================================================================");
                        sb.AppendLine($"                 {vendorUpper} SWITCH REPORT & CONFIGURATION                  ");
                        sb.AppendLine("======================================================================");
                        sb.AppendLine($"Export Date: {exportTime}");
                        sb.AppendLine($"Switch Base MAC: {_switchBaseMac}");
                        sb.AppendLine("----------------------------------------------------------------------");
                        sb.AppendLine();
                        if (portSnapshot.Count > 0)
                        {
                        sb.AppendLine("PORT STATUS SUMMARY");
                        sb.AppendLine("-------------------");
                        sb.AppendLine(string.Format("{0,-12} | {1,-12} | {2,-6} | {3,-10} | {4,-10} | {5,-20} | {6}",
                            "Port", "Status", "VLAN", "Speed", "Duplex", "MAC Address(es)", "Description"));
                        sb.AppendLine(new string('-', 100));

                        foreach (var port in portSnapshot)
                        {
                            string macs = port.HasMacAddress ? string.Join(", ", port.MacAddresses) : "None";
                            sb.AppendLine(string.Format("{0,-12} | {1,-12} | {2,-6} | {3,-10} | {4,-10} | {5,-20} | {6}",
                                port.PortName,
                                port.Status + (port.IsLoopback ? " (LOOP)" : ""),
                                port.Vlan,
                                port.Speed,
                                port.Duplex,
                                macs,
                                port.Description));
                        }
                        sb.AppendLine();
                        }

                        foreach (var kvp in commandResults)
                        {
                            sb.AppendLine("======================================================================");
                            sb.AppendLine($"{kvp.Key.ToUpper()} ({commands[kvp.Key]})");
                            sb.AppendLine("======================================================================");
                            sb.AppendLine(kvp.Value);
                            sb.AppendLine();
                        }

                        await System.IO.File.WriteAllTextAsync(filePath, sb.ToString());
                    }

                    UiDispatcher.Invoke(() =>
                        StatusMessage = $"Exported {System.IO.Path.GetFileName(filePath)}");
                }
                catch (Exception ex)
                {
                    UiDispatcher.Invoke(() =>
                        StatusMessage = $"Export failed to write file: {ex.Message}");
                }
                finally
                {
                    UiDispatcher.Invoke(() => IsLoading = false);
                }
                }
                finally
                {
                    SetConsoleBusy(false);
                    _fetchGate.Release();
                }
            });
        }
    }
}
