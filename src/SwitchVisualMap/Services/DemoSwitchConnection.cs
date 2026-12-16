using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace SwitchVisualMap.Services;

/// <summary>
/// Offline stand-in for a Cisco switch console (run the app with --demo). It behaves like a very small IOS:
/// it echoes typing, handles backspace, history, Tab, "?", config mode and a few interface commands, so the UI
/// and the terminal can be tried without hardware.
/// </summary>
public class DemoSwitchConnection : ISwitchConnectionService
{
    private enum Mode { Exec, Config, Interface }

    private readonly object _lock = new();
    private bool _connected;
    private string _hostname = "DemoSwitch";
    private Mode _mode = Mode.Exec;
    private string _currentInterface = "";
    private readonly StringBuilder _line = new();
    private readonly List<string> _history = new();
    private int _historyIndex;
    private string _escape = "";

    // Deliberately untidy, like a real access switch. Keys 1-24 are Gi1/0/x, 25-28 the SFP slots Gi1/1/1-4.
    private const int CopperPorts = 24;
    private const int PortCount = 28;

    private readonly Dictionary<int, string> _description = new()
    {
        [1] = "SW-CORE-01 Te1/0/1", [3] = "VOIP-RECEPTION", [5] = "PO#4471-AP-3F", [6] = "PRN-HP-4F-02",
        [7] = "CAM-LOBBY-03", [9] = "jsmith desk", [10] = "DO NOT USE", [12] = "lab bench", [13] = "GUEST-AP-2",
        [15] = "spare 3F cab12", [17] = "NAS-01", [19] = "AP-3F-EAST", [21] = "old HP LJ", [23] = "ILO-SRV04",
        [25] = "TO-DIST-02 Te1/1/1"
    };
    private readonly Dictionary<int, string> _vlan = new()
    {
        [1] = "trunk", [3] = "110", [5] = "101", [6] = "220", [7] = "300", [9] = "220", [10] = "999", [12] = "220",
        [13] = "2002", [15] = "999", [16] = "999", [17] = "220", [19] = "101", [21] = "220", [23] = "101", [25] = "trunk"
    };
    private readonly HashSet<int> _shutdown = new() { 10, 15, 16 };
    private readonly HashSet<int> _errDisabled = new() { 13 };

    /// <summary>Ports with something plugged in, and how many addresses are learned behind each.</summary>
    private static readonly Dictionary<int, int> Linked = new()
    {
        [1] = 214, [3] = 2, [5] = 1, [6] = 1, [7] = 1, [9] = 2, [12] = 1, [17] = 1, [19] = 3, [21] = 1, [23] = 1, [25] = 188
    };

    private static readonly Dictionary<string, string> VlanNames = new()
    {
        ["1"] = "default", ["101"] = "AP-MGMT", ["110"] = "VOICE", ["220"] = "CORP-DATA", ["300"] = "CCTV",
        ["999"] = "BLACKHOLE", ["2002"] = "GUEST"
    };

    private static string PortName(int n) => n <= CopperPorts ? $"Gi1/0/{n}" : $"Gi1/1/{n - CopperPorts}";

    private static string LongName(int n) => PortName(n).Replace("Gi", "GigabitEthernet");

    private bool IsLinked(int n) => Linked.ContainsKey(n) && !_shutdown.Contains(n) && !_errDisabled.Contains(n);

    private static int PortNumberFor(string name)
    {
        var match = System.Text.RegularExpressions.Regex.Match(name.Trim(), @"^g[a-z]*\s*1/([01])/(\d+)$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (!match.Success || !int.TryParse(match.Groups[2].Value, out int number)) return 0;

        bool module = match.Groups[1].Value == "1";
        if (number < 1 || number > (module ? PortCount - CopperPorts : CopperPorts)) return 0;
        return module ? CopperPorts + number : number;
    }

    private static readonly string[] ExecCommands =
    {
        "show version", "show interfaces status", "show vlan brief", "show mac address-table",
        "show cdp neighbors detail", "show running-config", "configure terminal", "terminal length 0", "enable"
    };

    public event Action<string, bool>? DataReceived;
#pragma warning disable CS0067
    public event Action<string>? CommandSent;
#pragma warning restore CS0067

    public bool IsConnected => _connected;

    private string Prompt => _mode switch
    {
        Mode.Config => $"{_hostname}(config)#",
        Mode.Interface => $"{_hostname}(config-if)#",
        _ => $"{_hostname}#"
    };

    public string[] GetAvailablePorts() => new[] { "demo" };

    public Task<string> ConnectAsync(string portName, int baudRate = 9600)
    {
        _connected = true;
        string banner = "\r\n" + Prompt;
        DataReceived?.Invoke(banner, false);
        return Task.FromResult(banner);
    }

    // ------------------------------------------------------------------ programmatic commands (the app's polls)

    public Task<string> ExecuteCommandAsync(string command, bool silent = false)
    {
        string output;
        lock (_lock)
        {
            output = Run(command.Trim(), out _);
        }

        string tail = "\r\n" + Prompt;
        if (!silent && command.Length > 0)
            DataReceived?.Invoke(command + "\r\n" + output + tail, false);

        return Task.FromResult(output + tail);
    }

    public Task<string> SendCredentialsAsync(string credential) => Task.FromResult("\r\n" + Prompt);

    public void Disconnect() => _connected = false;

    // ------------------------------------------------------------------ interactive typing

    public void SendRaw(string data)
    {
        var echo = new StringBuilder();
        lock (_lock)
        {
            foreach (char c in data)
                HandleKey(c, echo);
        }
        if (echo.Length > 0)
            DataReceived?.Invoke(echo.ToString(), false);
    }

    private void HandleKey(char c, StringBuilder echo)
    {
        // Arrow keys arrive as ESC [ A/B
        if (_escape.Length > 0 || c == '\x1b')
        {
            _escape += c;
            if (_escape.Length == 2 && c != '[') { _escape = ""; return; }
            if (_escape.Length >= 3)
            {
                char final = _escape[2];
                _escape = "";
                if (final == 'A') Recall(-1, echo);
                else if (final == 'B') Recall(+1, echo);
            }
            return;
        }

        switch (c)
        {
            case '\r':
            case '\n':
                if (c == '\n') return;                       // CR already ended the line
                string typed = _line.ToString();
                _line.Clear();
                echo.Append("\r\n");
                if (typed.Trim().Length > 0)
                {
                    _history.Add(typed);
                    echo.Append(Run(typed.Trim(), out bool noNewline));
                    if (!noNewline && echo.Length > 0 && !echo.ToString().EndsWith("\r\n")) echo.Append("\r\n");
                }
                _historyIndex = _history.Count;
                echo.Append(Prompt);
                break;

            case '\b':
            case '\x7f':
                if (_line.Length > 0)
                {
                    _line.Length--;
                    echo.Append("\b \b");
                }
                break;

            case '\x03':                                     // Ctrl+C
                _line.Clear();
                echo.Append("^C\r\n").Append(Prompt);
                break;

            case '\x1a':                                     // Ctrl+Z
                _mode = Mode.Exec;
                _line.Clear();
                echo.Append("\r\n").Append(Prompt);
                break;

            case '\t':
                Complete(echo);
                break;

            case '?':
                echo.Append("?\r\n").Append(Help(_line.ToString())).Append("\r\n").Append(Prompt).Append(_line);
                break;

            default:
                if (c >= ' ')
                {
                    _line.Append(c);
                    echo.Append(c);
                }
                break;
        }
    }

    private void Recall(int direction, StringBuilder echo)
    {
        if (_history.Count == 0) return;
        _historyIndex = Math.Clamp(_historyIndex + direction, 0, _history.Count);
        string text = _historyIndex >= _history.Count ? "" : _history[_historyIndex];
        _line.Clear().Append(text);
        echo.Append("\r\x1b[K").Append(Prompt).Append(text);          // redraw the line the way IOS does
    }

    private void Complete(StringBuilder echo)
    {
        string typed = _line.ToString();
        var matches = ExecCommands.Where(cmd => cmd.StartsWith(typed, StringComparison.OrdinalIgnoreCase)).ToList();
        if (_mode != Mode.Exec || matches.Count != 1 || typed.Length == 0) return;

        string rest = matches[0].Substring(typed.Length);
        _line.Append(rest);
        echo.Append(rest);
    }

    private static string Help(string typed)
    {
        var words = typed.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
            return "Exec commands:\r\n  configure  Enter configuration mode\r\n  enable     Turn on privileged commands\r\n  show       Show running system information\r\n  terminal   Set terminal line parameters";
        if (words[0].StartsWith("sh", StringComparison.OrdinalIgnoreCase))
            return "  cdp                Cisco Discovery Protocol\r\n  interfaces         Interface status and configuration\r\n  mac                MAC configuration\r\n  running-config     Current operating configuration\r\n  version            System hardware and software status\r\n  vlan               VTP VLAN status";
        return "% Unrecognized command";
    }

    // ------------------------------------------------------------------ command interpreter

    private string Run(string command, out bool noNewline)
    {
        noNewline = false;
        if (command.Length == 0) return "";

        string[] words = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string first = words[0].ToLowerInvariant();

        bool Is(string full, string w) => w.Length > 0 && full.StartsWith(w, StringComparison.OrdinalIgnoreCase);

        if (_mode == Mode.Exec)
        {
            if (Is("show", first) && words.Length >= 2)
            {
                string rest = string.Join(' ', words.Skip(1)).ToLowerInvariant();
                if (Is("version", words[1]))
                    return "Cisco IOS Software, C2960X Software (C2960X-UNIVERSALK9-M), Version 15.2(7)E3\r\n" +
                           "cisco WS-C2960X-24TS-L (APM86XXX) processor with 524288K bytes of memory.\r\n" +
                           "Base ethernet MAC Address       : 00:AA:BB:CC:DD:EE\r\n";
                if (rest.StartsWith("int") && rest.Contains("status")) return BuildStatusTable();
                if (rest.StartsWith("int") && words.Length == 3 && PortNumberFor(words[2]) is var shown && shown > 0)
                    return BuildInterfaceDetail(shown);
                if (rest.StartsWith("vlan")) return BuildVlanTable();
                if (rest.StartsWith("mac"))
                {
                    int only = words.Length >= 5 && Is("interface", words[3]) ? PortNumberFor(words[4]) : 0;
                    return BuildMacTable(only);
                }
                if (rest.StartsWith("cdp") && rest.Contains("detail"))
                    return $"-------------------------\r\nDevice ID: {_hostname}\r\nInterface: GigabitEthernet1/0/12,  Port ID (outgoing port): GigabitEthernet1/0/12\r\n";
                if (rest.StartsWith("run")) return BuildRunningConfig();
                return "% Invalid input detected at '^' marker.\r\n";
            }
            if (Is("terminal", first)) return "";
            if (Is("enable", first)) return "";
            if (Is("configure", first)) { _mode = Mode.Config; return "Enter configuration commands, one per line.  End with CNTL/Z.\r\n"; }
            if (first == "exit" || first == "logout") return "";
            return "% Invalid input detected at '^' marker.\r\n";
        }

        if (first == "end") { _mode = Mode.Exec; return ""; }
        if (first == "exit") { _mode = _mode == Mode.Interface ? Mode.Config : Mode.Exec; return ""; }

        if (_mode == Mode.Config)
        {
            if (Is("hostname", first) && words.Length > 1) { _hostname = words[1]; return ""; }
            if (Is("interface", first) && words.Length > 1)
            {
                _currentInterface = string.Concat(words.Skip(1));
                _mode = Mode.Interface;
                return "";
            }
            return "% Invalid input detected at '^' marker.\r\n";
        }

        // Interface mode
        int port = PortNumberFor(_currentInterface);
        bool negate = first == "no";
        if (negate) words = words.Skip(1).ToArray();
        if (words.Length == 0) return "% Incomplete command.\r\n";
        string cmd = words[0].ToLowerInvariant();

        if (port == 0) return "% Invalid input detected at '^' marker.\r\n";
        if (Is("shutdown", cmd))
        {
            _errDisabled.Remove(port);                       // bouncing a port clears err-disabled
            if (negate) _shutdown.Remove(port); else _shutdown.Add(port);
            return "";
        }
        if (Is("description", cmd))
        {
            if (negate || words.Length == 1) _description.Remove(port);
            else _description[port] = string.Join(' ', words.Skip(1));
            return "";
        }
        if (Is("switchport", cmd) && words.Length >= 4 && Is("access", words[1]) && Is("vlan", words[2]))
        {
            _vlan[port] = words[3];
            return "";
        }
        return "% Invalid input detected at '^' marker.\r\n";
    }

    private (string Status, string Duplex, string Speed) LinkState(int n)
    {
        string status = _shutdown.Contains(n) ? "disabled"
            : _errDisabled.Contains(n) ? "err-disabled"
            : IsLinked(n) ? "connected" : "notconnect";
        if (status != "connected") return (status, "auto", "auto");

        return n switch
        {
            3 or 6 or 7 => (status, "a-full", "a-100"),
            21 => (status, "a-half", "a-10"),
            _ => (status, "a-full", "a-1000")
        };
    }

    private string BuildStatusTable()
    {
        var sb = new StringBuilder("Port      Name               Status       Vlan       Duplex  Speed Type\r\n");
        for (int i = 1; i <= PortCount; i++)
        {
            var (status, duplex, speed) = LinkState(i);
            string type = i <= CopperPorts ? "10/100/1000BaseTX" : IsLinked(i) ? "1000BaseSX SFP" : "Not Present";
            sb.Append($"{PortName(i),-9} {_description.GetValueOrDefault(i, ""),-18} {status,-12} {_vlan.GetValueOrDefault(i, "1"),-10} {duplex,-7} {speed,-6} {type}\r\n");
        }
        return sb.ToString();
    }

    private string BuildInterfaceDetail(int n)
    {
        var (status, duplex, speed) = LinkState(n);
        string line = status switch
        {
            "connected" => "is up, line protocol is up (connected)",
            "disabled" => "is administratively down, line protocol is down (disabled)",
            "err-disabled" => "is down, line protocol is down (err-disabled)",
            _ => "is down, line protocol is down (notconnect)"
        };
        var sb = new StringBuilder($"{LongName(n)} {line}\r\n");
        if (_description.TryGetValue(n, out var description)) sb.Append($"  Description: {description}\r\n");
        sb.Append(status == "connected"
            ? $"  {(duplex == "a-half" ? "Half" : "Full")}-duplex, {speed.Replace("a-", "")}Mb/s\r\n"
            : "  Auto-duplex, Auto-speed\r\n");
        sb.Append("  0 input errors, 0 CRC, 0 output errors, 0 collisions\r\n");
        return sb.ToString();
    }

    private string BuildVlanTable()
    {
        var sb = new StringBuilder();
        sb.Append("VLAN Name                             Status    Ports\r\n");
        sb.Append("---- -------------------------------- --------- -------------------------------\r\n");
        foreach (var (id, name) in VlanNames.OrderBy(v => int.Parse(v.Key)))
        {
            var ports = Enumerable.Range(1, PortCount)
                .Where(i => _vlan.GetValueOrDefault(i, "1") == id)
                .Select(PortName);
            sb.Append($"{id,-4} {name,-32} active    {string.Join(", ", ports)}\r\n");
        }
        sb.Append("1002 fddi-default                     act/unsup\r\n");
        return sb.ToString();
    }

    /// <summary>Addresses behind linked ports; <paramref name="only"/> limits the table to one port.</summary>
    private string BuildMacTable(int only)
    {
        var sb = new StringBuilder();
        foreach (var (port, count) in Linked.OrderBy(p => p.Key))
        {
            if (!IsLinked(port) || (only != 0 && port != only)) continue;

            string vlan = _vlan.GetValueOrDefault(port, "1");
            if (vlan == "trunk") vlan = "1";
            for (int i = 0; i < count; i++)
            {
                uint tail = unchecked((uint)port * 2654435761u + (uint)i * 40503u);
                string hex = $"00{port * 7 % 256:x2}{tail:x8}";
                sb.Append($"{vlan,4}    {hex[..4]}.{hex[4..8]}.{hex[8..]}    DYNAMIC     {PortName(port)}\r\n");
            }
        }
        return sb.ToString();
    }

    private string BuildRunningConfig()
    {
        var sb = new StringBuilder($"Building configuration...\r\n\r\nhostname {_hostname}\r\n!\r\n");
        foreach (var vlan in VlanNames.Where(v => v.Key != "1"))
            sb.Append($"vlan {vlan.Key}\r\n name {vlan.Value}\r\n!\r\n");
        for (int i = 1; i <= PortCount; i++)
        {
            sb.Append($"interface {LongName(i)}\r\n");
            if (_description.TryGetValue(i, out var d)) sb.Append($" description {d}\r\n");
            if (_vlan.GetValueOrDefault(i) == "trunk") sb.Append(" switchport mode trunk\r\n");
            else if (_vlan.TryGetValue(i, out var v)) sb.Append($" switchport access vlan {v}\r\n");
            if (_shutdown.Contains(i)) sb.Append(" shutdown\r\n");
            sb.Append("!\r\n");
        }
        sb.Append("end\r\n");
        return sb.ToString();
    }
}
