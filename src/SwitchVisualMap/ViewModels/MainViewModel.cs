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

namespace SwitchVisualMap.ViewModels;

public class MainViewModel : ViewModelBase
{
    private readonly ISwitchConnectionService _consoleService;
    private IPortParser _portParser;

    // Connection Properties
    private string _selectedComPort = "";
    private int _baudRate = 9600;
    private bool _isLoading;
    private bool _autoConnect = true;
    private string _statusMessage = "Ready. Select a COM port and connect.";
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

    private static readonly Regex SyslogLinkRegex = new Regex(
        @"%LINK-3-UPDOWN:\s*Interface\s+(?<port>[a-zA-Z0-9/.-]+),\s+changed\s+state\s+to\s+(?<state>up|down)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex SyslogLoopbackDetectedRegex = new Regex(
        @"loopback.*?(?:detected|error).*?(?<port>(?:Fa|Gi|Te|Eth|Po|FastEthernet|GigabitEthernet|TenGigabitEthernet)[0-9/.-]+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex SyslogLoopbackClearedRegex = new Regex(
        @"loopback.*?cleared.*?(?<port>(?:Fa|Gi|Te|Eth|Po|FastEthernet|GigabitEthernet|TenGigabitEthernet)[0-9/.-]+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex SwitchMacRegex = new Regex(
        @"(?:Base\s+ethernet\s+MAC\s+Address|Switch/Stack\s+Mac\s+Address|System\s+MAC\s+Address)\s*:?\s*(?<mac>[0-9a-fA-F]{2}[:\-][0-9a-fA-F]{2}[:\-][0-9a-fA-F]{2}[:\-][0-9a-fA-F]{2}[:\-][0-9a-fA-F]{2}[:\-][0-9a-fA-F]{2}|[0-9a-fA-F]{4}\.[0-9a-fA-F]{4}\.[0-9a-fA-F]{4}|[0-9a-fA-F]{12}|[0-9a-fA-F.:-]+)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private string _switchBaseMac = "";
    private string _switchHostname = "";
    private string _cachedVersionOutput = "";
    private readonly HashSet<string> _unsupportedCommands = new();

    private readonly StringBuilder _rawConsoleLog = new();
    private string _consoleLog = "";
    private string _pendingCleanedLog = "";
    private readonly object _consoleUpdateLock = new();
    private bool _isUpdateScheduled = false;

    public string ConsoleLog
    {
        get => _consoleLog;
        set => SetProperty(ref _consoleLog, value);
    }

    private SwitchProfile _selectedSwitchProfile = SwitchProfiles.Cisco;
    public SwitchProfile SelectedSwitchProfile
    {
        get => _selectedSwitchProfile;
        set
        {
            if (SetProperty(ref _selectedSwitchProfile, value))
            {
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

    public MainViewModel()
    {
        _consoleService = new SerialConsoleService();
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
        _consoleService.CommandSent += OnCommandSent;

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
        set => SetProperty(ref _selectedPort, value);
    }

    // UI States
    public bool IsConnected
    {
        get => _isConnected;
        set => SetProperty(ref _isConnected, value);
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
        set => SetProperty(ref _isLoginRequired, value);
    }

    public bool IsPasswordRequired
    {
        get => _isPasswordRequired;
        set => SetProperty(ref _isPasswordRequired, value);
    }

    public string CredentialInput
    {
        get => _credentialInput;
        set => SetProperty(ref _credentialInput, value);
    }

    public ObservableCollection<PortInfo> Ports { get; }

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

        lock (_rawConsoleLog)
        {
            _rawConsoleLog.Clear();
            ConsoleLog = "";
        }

        IsLoading = true;
        StatusMessage = $"Connecting to {SelectedComPort} at {BaudRate} baud...";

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
            StatusMessage = "Connected successfully. Fetching switch configuration...";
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
                    App.Current?.Dispatcher?.Invoke(() => AnalyzePrompt(enableOutput));
                }
                catch (Exception ex)
                {
                    App.Current?.Dispatcher?.Invoke(() => StatusMessage = $"Connection lost: {ex.Message}");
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
                    App.Current?.Dispatcher?.Invoke(() => AnalyzePrompt(newOutput));
                }
                catch (Exception ex)
                {
                    App.Current?.Dispatcher?.Invoke(() => StatusMessage = $"Connection lost: {ex.Message}");
                }
            });
        }
    }

    private void OnDataReceived(string data, bool isSilent)
    {
        if (!isSilent)
        {
            lock (_rawConsoleLog)
            {
                _rawConsoleLog.Append(data);
                if (_rawConsoleLog.Length > 20000)
                {
                    _rawConsoleLog.Remove(0, _rawConsoleLog.Length - 15000);
                }
                string cleaned = TerminalHelper.CleanOutput(_rawConsoleLog.ToString());

                bool shouldUpdateImmediately = data.Contains('\r') || data.Contains('\n') || data.Contains('#') || data.Contains('>');

                lock (_consoleUpdateLock)
                {
                    _pendingCleanedLog = cleaned;
                    if (shouldUpdateImmediately)
                    {
                        App.Current?.Dispatcher?.BeginInvoke(new Action(() =>
                        {
                            lock (_consoleUpdateLock)
                            {
                                ConsoleLog = _pendingCleanedLog;
                                _isUpdateScheduled = false;
                            }
                        }));
                    }
                    else if (!_isUpdateScheduled)
                    {
                        _isUpdateScheduled = true;
                        Task.Run(async () =>
                        {
                            await Task.Delay(100);
                            App.Current?.Dispatcher?.BeginInvoke(new Action(() =>
                            {
                                lock (_consoleUpdateLock)
                                {
                                    ConsoleLog = _pendingCleanedLog;
                                    _isUpdateScheduled = false;
                                }
                            }));
                        });
                    }
                }
            }
        }

        // Real-time local state updates based on Syslog messages (instant visual feedback!)
        var match = SyslogLinkRegex.Match(data);
        if (match.Success)
        {
            string rawPort = match.Groups["port"].Value;
            string state = match.Groups["state"].Value.ToLowerInvariant();
            string normalized = _portParser.NormalizePortName(rawPort);

            App.Current?.Dispatcher?.BeginInvoke(new Action(() =>
            {
                var portInfo = Ports.FirstOrDefault(p => _portParser.NormalizePortName(p.PortName).Equals(normalized, StringComparison.OrdinalIgnoreCase));
                if (portInfo != null)
                {
                    if (state == "down")
                    {
                        portInfo.Status = "notconnect";
                        portInfo.MacAddresses = new List<string>();
                        portInfo.IsLoopback = false;
                    }
                    else if (state == "up")
                    {
                        portInfo.Status = "connected";
                    }

                    // Re-calculate the global AnyPortConnected status immediately
                    AnyPortConnected = Ports.Any(p =>
                        p.Status.Equals("connected", StringComparison.OrdinalIgnoreCase) ||
                        p.HasMacAddress);
                }
            }));
        }

        // Loopback detection syslog updates
        var loopbackDetectMatch = SyslogLoopbackDetectedRegex.Match(data);
        if (loopbackDetectMatch.Success)
        {
            string rawPort = loopbackDetectMatch.Groups["port"].Value;
            string normalized = _portParser.NormalizePortName(rawPort);
            App.Current?.Dispatcher?.BeginInvoke(new Action(() =>
            {
                var portInfo = Ports.FirstOrDefault(p => _portParser.NormalizePortName(p.PortName).Equals(normalized, StringComparison.OrdinalIgnoreCase));
                if (portInfo != null)
                {
                    portInfo.IsLoopback = true;
                }
            }));
        }

        var loopbackClearMatch = SyslogLoopbackClearedRegex.Match(data);
        if (loopbackClearMatch.Success)
        {
            string rawPort = loopbackClearMatch.Groups["port"].Value;
            string normalized = _portParser.NormalizePortName(rawPort);
            App.Current?.Dispatcher?.BeginInvoke(new Action(() =>
            {
                var portInfo = Ports.FirstOrDefault(p => _portParser.NormalizePortName(p.PortName).Equals(normalized, StringComparison.OrdinalIgnoreCase));
                if (portInfo != null)
                {
                    portInfo.IsLoopback = false;
                }
            }));
        }

        // Asynchronous link change trigger (full fetch sync after stabilization)
        if (IsConnected && !IsLoading)
        {
            if (data.Contains("%LINK-") || data.Contains("%LINEPROTO-"))
            {
                // Delay 1.5 seconds to allow the switch console output to settle down completely
                Task.Run(async () =>
                {
                    await Task.Delay(1500);
                    await FetchSwitchDataAsync();
                });
            }
        }
    }

    private void OnCommandSent(string command)
    {
        lock (_rawConsoleLog)
        {
            _rawConsoleLog.Append(command);
            if (_rawConsoleLog.Length > 20000)
            {
                _rawConsoleLog.Remove(0, _rawConsoleLog.Length - 15000);
            }
            string cleaned = TerminalHelper.CleanOutput(_rawConsoleLog.ToString());

            lock (_consoleUpdateLock)
            {
                _pendingCleanedLog = cleaned;
                App.Current?.Dispatcher?.BeginInvoke(new Action(() =>
                {
                    lock (_consoleUpdateLock)
                    {
                        ConsoleLog = _pendingCleanedLog;
                    }
                }));
            }
        }
    }

    public void SendTerminalInput(string text)
    {
        if (_consoleService.IsConnected)
        {
            _consoleService.SendRaw(text);
        }
    }

    private async Task FetchSwitchDataAsync(bool isBackgroundPoll = false)
    {
        if (!_consoleService.IsConnected)
        {
            App.Current?.Dispatcher?.Invoke(() =>
            {
                IsConnected = false;
                AnyPortConnected = false;
                StopPolling();
            });
            return;
        }

        IsLoading = true;
        StatusMessage = "Fetching interface status...";

        try
        {
            // 1. Get status
            // Note: In console we need to deal with pagination (terminal length 0)
            await _consoleService.ExecuteCommandAsync(_selectedSwitchProfile.DisablePagingCommand);

            // Retrieve base MAC address of the switch if not already cached
            if (string.IsNullOrEmpty(_switchBaseMac))
            {
                StatusMessage = "Retrieving base MAC address...";
                string macCmd = _selectedSwitchProfile.VendorName == "Dell" ? "show system" : _selectedSwitchProfile.ShowVersionCommand;
                string output = await _consoleService.ExecuteCommandAsync(macCmd);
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
                    string stpOutput = await _consoleService.ExecuteCommandAsync("show spanning-tree");

                    // Match "Address <MAC>" or "Bridge Address <MAC>" or similar
                    var stpMatch = Regex.Match(stpOutput, @"(?:Address|Bridge\s+Address)\s*:?\s*(?<mac>[0-9a-fA-F]{2}[:\-][0-9a-fA-F]{2}[:\-][0-9a-fA-F]{2}[:\-][0-9a-fA-F]{2}[:\-][0-9a-fA-F]{2}[:\-][0-9a-fA-F]{2}|[0-9a-fA-F]{4}\.[0-9a-fA-F]{4}\.[0-9a-fA-F]{4}|[0-9a-fA-F.:-]+)", RegexOptions.IgnoreCase);
                    if (stpMatch.Success)
                    {
                        _switchBaseMac = PortParser.FormatMacAddress(stpMatch.Groups["mac"].Value);
                    }
                }
            }

            StatusMessage = "Fetching interface status...";
            string statusOutput = await _consoleService.ExecuteCommandAsync(_selectedSwitchProfile.ShowStatusCommand);

            StatusMessage = "Fetching MAC address table...";
            string macOutput = await _consoleService.ExecuteCommandAsync(_selectedSwitchProfile.ShowMacTableCommand);

            if (macOutput.Contains("Invalid input") || string.IsNullOrWhiteSpace(macOutput))
            {
                StatusMessage = "Retrying MAC Address Table fallback command...";
                macOutput = await _consoleService.ExecuteCommandAsync(_selectedSwitchProfile.ShowMacTableFallbackCommand);
            }



            var parsedPorts = _portParser.ParseStatus(statusOutput);
            var parsedMacs = _portParser.ParseMacAddresses(macOutput);

            if (parsedPorts.Count == 0)
            {
                App.Current?.Dispatcher?.Invoke(() =>
                {
                    StatusMessage = "No interfaces found. Check connection or user privileges.";
                    if (!isBackgroundPoll)
                    {
                        Ports.Clear();
                    }
                });
                return;
            }

            if (isBackgroundPoll && Ports.Count > 0 && parsedPorts.Count < Ports.Count)
            {
                App.Current?.Dispatcher?.Invoke(() =>
                {
                    StatusMessage = "Received incomplete port list. Preserving current visual map.";
                });
                return;
            }

            StatusMessage = "Checking for loopback ports...";
            string cdpOutput = "";
            if (!string.IsNullOrEmpty(_selectedSwitchProfile.ShowNeighborCommand))
            {
                string cmdToRun = _selectedSwitchProfile.ShowNeighborCommand;
                var fallbacks = new List<string>();

                if (cmdToRun.Contains("lldp", StringComparison.OrdinalIgnoreCase))
                {
                    fallbacks.Add("show lldp neighbors");
                    fallbacks.Add("show cdp neighbors detail");
                    fallbacks.Add("show cdp neighbors");
                }
                else if (cmdToRun.Contains("cdp", StringComparison.OrdinalIgnoreCase))
                {
                    fallbacks.Add("show cdp neighbors");
                    fallbacks.Add("show lldp neighbors detail");
                    fallbacks.Add("show lldp neighbors");
                }

                try
                {
                    cdpOutput = await _consoleService.ExecuteCommandAsync(cmdToRun);
                    if (IsErrorResponse(cdpOutput))
                    {
                        foreach (var fallbackCmd in fallbacks)
                        {
                            StatusMessage = $"Neighbor command failed. Trying fallback: {fallbackCmd}...";
                            string fallbackOutput = await _consoleService.ExecuteCommandAsync(fallbackCmd);
                            if (!IsErrorResponse(fallbackOutput))
                            {
                                cdpOutput = fallbackOutput;
                                break;
                            }
                        }
                    }
                }
                catch
                {
                    // Ignore errors and try fallbacks if the execution threw
                    foreach (var fallbackCmd in fallbacks)
                    {
                        try
                        {
                            StatusMessage = $"Trying fallback command: {fallbackCmd}...";
                            string fallbackOutput = await _consoleService.ExecuteCommandAsync(fallbackCmd);
                            if (!IsErrorResponse(fallbackOutput))
                            {
                                cdpOutput = fallbackOutput;
                                break;
                            }
                        }
                        catch { }
                    }
                }
            }
            var loopbackPorts = _portParser.ParseCdpLoopbackPorts(cdpOutput, _switchHostname, _switchBaseMac);

            // Determine dynamically what counts as an uplink in the current switch context
            bool hasFaPorts = parsedPorts.Any(p => p.PortName.StartsWith("Fa", StringComparison.OrdinalIgnoreCase) || p.PortName.StartsWith("Fast", StringComparison.OrdinalIgnoreCase));

            // Merge MACs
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

            App.Current?.Dispatcher?.Invoke(() =>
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
                            existingPort.Status = newPort.Status;
                            existingPort.Description = newPort.Description;
                            existingPort.Vlan = newPort.Vlan;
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
            });

            StatusMessage = $"Success. Loaded {parsedPorts.Count} ports and {parsedMacs.Count} MACs at {DateTime.Now:HH:mm:ss}.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Error fetching data: {ex.Message}";
        }
        finally
        {
            IsLoading = false;
        }
    }

    private bool IsErrorResponse(string output)
    {
        if (string.IsNullOrWhiteSpace(output))
            return true;

        string trimmed = output.Trim();
        return trimmed.Contains("Invalid input", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Contains("Invalid parameter", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Contains("invalid command", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Contains("Unrecognized command", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Contains("parameter error", StringComparison.OrdinalIgnoreCase) ||
               trimmed.Contains("% ", StringComparison.OrdinalIgnoreCase);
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

                    if (IsConnected && !IsLoading)
                    {
                        await FetchSwitchDataAsync(isBackgroundPoll: true);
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

    private string NormalizeMac(string mac)
    {
        if (string.IsNullOrEmpty(mac)) return "";
        return new string(mac.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
    }

    private bool IsSwitchOwnedMac(string learnedMac, string baseMac)
    {
        string normLearned = NormalizeMac(learnedMac);
        string normBase = NormalizeMac(baseMac);
        if (string.IsNullOrEmpty(normLearned) || string.IsNullOrEmpty(normBase)) return false;

        // Check if the learned MAC starts with the same prefix block (first 10 hex characters)
        if (normLearned.Length >= 10 && normBase.Length >= 10)
        {
            return normLearned.Substring(0, 10).Equals(normBase.Substring(0, 10), StringComparison.OrdinalIgnoreCase);
        }
        return normLearned.Equals(normBase, StringComparison.OrdinalIgnoreCase);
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

        var saveFileDialog = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "Text Files (*.txt)|*.txt|JSON Files (*.json)|*.json|All Files (*.*)|*.*",
            FileName = $"Switch_Export_{exportTime:yyyyMMdd_HHmmss}.txt",
            Title = "Save Switch Details & Configuration"
        };

        if (saveFileDialog.ShowDialog() == true)
        {
            IsLoading = true;
            StatusMessage = "Preparing to export switch diagnostics...";

            string filePath = saveFileDialog.FileName;
            bool isJson = filePath.EndsWith(".json", StringComparison.OrdinalIgnoreCase);

            // Snapshot Ports on the dispatcher thread before starting background task
            List<PortInfo> portSnapshot = new List<PortInfo>();
            App.Current?.Dispatcher?.Invoke(() => portSnapshot = Ports.ToList());

            // Run the entire export process inside a background Task to keep UI thread fully responsive
            _ = Task.Run(async () =>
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

                var commands = _selectedSwitchProfile.ExportCommands;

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

                    App.Current?.Dispatcher?.Invoke(() => StatusMessage = $"Exporting: Fetching {title}...");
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

                    App.Current?.Dispatcher?.Invoke(() =>
                        StatusMessage = $"Successfully exported switch configuration to: {System.IO.Path.GetFileName(filePath)}");
                }
                catch (Exception ex)
                {
                    App.Current?.Dispatcher?.Invoke(() =>
                        StatusMessage = $"Export failed to write file: {ex.Message}");
                }
                finally
                {
                    App.Current?.Dispatcher?.Invoke(() => IsLoading = false);
                }
            });
        }
    }
}
