using System.Linq;
using SwitchVisualMap.ViewModels;

namespace SwitchVisualMap.Models;

public class PortInfo : ViewModelBase
{
    private string _portName = string.Empty;
    private string _description = string.Empty;
    private string _status = string.Empty;
    private string _vlan = string.Empty;
    private string _vlanName = string.Empty;
    private string _duplex = string.Empty;
    private string _speed = string.Empty;
    private string _type = string.Empty;
    private System.Collections.Generic.List<string> _macAddresses = new();
    private bool _isLoopback;

    private bool _isSelected;
    private bool _isSfp;
    private string _faceLabel = string.Empty;

    /// <summary>Highlighted on the faceplate.</summary>
    public bool IsSelected { get => _isSelected; set => SetProperty(ref _isSelected, value); }

    /// <summary>Drawn as an SFP cage instead of a jack.</summary>
    public bool IsSfp
    {
        get => _isSfp;
        set
        {
            if (SetProperty(ref _isSfp, value)) OnPropertyChanged(nameof(IsJack));
        }
    }

    public bool IsJack => !IsSfp;

    /// <summary>Number printed under the jack.</summary>
    public string FaceLabel { get => _faceLabel; set => SetProperty(ref _faceLabel, value); }

    /// <summary>Text marker under the number so faults read without colour.</summary>
    public string FaultMarker => VisualState switch
    {
        "loopback" => "LOOP",
        "errdisabled" => "ERR",
        "disabled" => "OFF",
        _ => string.Empty
    };

    public bool IsLoopback
    {
        get => _isLoopback;
        set
        {
            if (SetProperty(ref _isLoopback, value))
            {
                NotifyStateChanged();
            }
        }
    }

    public string PortName
    {
        get => _portName;
        set
        {
            if (SetProperty(ref _portName, value))
            {
                OnPropertyChanged(nameof(PortNumber));
                OnPropertyChanged(nameof(IsUplink));
                OnPropertyChanged(nameof(ShortPortName));
            }
        }
    }

    public string Description
    {
        get => _description;
        set => SetProperty(ref _description, value);
    }

    public string Status
    {
        get => _status;
        set
        {
            if (SetProperty(ref _status, value))
            {
                NotifyStateChanged();
            }
        }
    }

    public string Vlan
    {
        get => _vlan;
        set
        {
            if (SetProperty(ref _vlan, value))
            {
                OnPropertyChanged(nameof(VlanDisplay));
                OnPropertyChanged(nameof(VlanLabel));
                OnPropertyChanged(nameof(VlanContext));
                OnPropertyChanged(nameof(IsTrunk));
            }
        }
    }

    /// <summary>Name the switch gives this port's VLAN (empty for trunks or when unknown).</summary>
    public string VlanName
    {
        get => _vlanName;
        set
        {
            if (SetProperty(ref _vlanName, value ?? string.Empty))
                OnPropertyChanged(nameof(VlanLabel));
                OnPropertyChanged(nameof(VlanContext));
        }
    }

    public string Duplex
    {
        get => _duplex;
        set
        {
            if (SetProperty(ref _duplex, value))
                OnPropertyChanged(nameof(DuplexDisplay));
        }
    }

    public string Speed
    {
        get => _speed;
        set
        {
            if (SetProperty(ref _speed, value))
                OnPropertyChanged(nameof(SpeedBadge));
        }
    }

    public string Type
    {
        get => _type;
        set => SetProperty(ref _type, value);
    }

    public System.Collections.Generic.List<string> MacAddresses
    {
        get => _macAddresses;
        set
        {
            if (SetProperty(ref _macAddresses, value))
            {
                OnPropertyChanged(nameof(HasMacAddress));
                OnPropertyChanged(nameof(MacAddressesDisplay));
                OnPropertyChanged(nameof(MacCountText));
                OnPropertyChanged(nameof(MacLines));
                OnPropertyChanged(nameof(MacPreview));
                OnPropertyChanged(nameof(MacHeading));
                NotifyStateChanged();
            }
        }
    }

    /// <summary>
    /// Single value the view styles the port by. Precedence (highest first): loopback, MAC learned,
    /// notconnect, disabled, err-disabled, connected, otherwise "unknown".
    /// </summary>
    public string VisualState
    {
        get
        {
            if (IsLoopback) return "loopback";
            // What the switch reports as shut or faulted wins over any address still in the MAC table
            string? status = Status?.ToLowerInvariant();
            if (HasMacAddress && status is not ("disabled" or "err-disabled")) return "active";
            return status switch
            {
                "notconnect" => "notconnect",
                "disabled" => "disabled",
                "err-disabled" => "errdisabled",
                "connected" => "connected",
                _ => "unknown"
            };
        }
    }

    /// <summary>Text for the side-panel badge: LOOPBACK overrides the raw switch status.</summary>
    public string StatusDisplay => IsLoopback ? "LOOPBACK" : (Status ?? string.Empty).ToUpperInvariant();

    private void NotifyStateChanged()
    {
        OnPropertyChanged(nameof(VisualState));
        OnPropertyChanged(nameof(StatusDisplay));
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(StateGlyph));
        OnPropertyChanged(nameof(IsUp));
        OnPropertyChanged(nameof(IsDown));
        OnPropertyChanged(nameof(IsFault));
        OnPropertyChanged(nameof(SpeedBadge));
        OnPropertyChanged(nameof(TileLabel));
        OnPropertyChanged(nameof(FaultMarker));
        OnPropertyChanged(nameof(IsAdminDown));
        OnPropertyChanged(nameof(DuplexDisplay));
    }

    /// <summary>True when the link is up (switch says "connected", or a MAC has been learned on it).</summary>
    public bool IsUp => VisualState is "active" or "connected" or "loopback";

    /// <summary>A plain unused / no-link port. This is normal, not a fault.</summary>
    public bool IsDown => VisualState == "notconnect";

    /// <summary>Something an engineer should look at: err-disabled or a loop.</summary>
    public bool IsFault => VisualState is "errdisabled" or "loopback";

    /// <summary>Lower-case state wording like a switch would print it.</summary>
    public string StateText => VisualState switch
    {
        "loopback" => "loopback",
        "active" or "connected" => "up",
        "notconnect" => "down",
        "disabled" => "admin down",
        "errdisabled" => "err-disabled",
        _ => string.IsNullOrWhiteSpace(Status) ? "unknown" : Status.ToLowerInvariant()
    };

    /// <summary>Shape marker so state is readable without colour.</summary>
    public string StateGlyph => VisualState switch
    {
        "active" or "connected" => "●",
        "notconnect" => "○",
        "disabled" => "◌",
        "errdisabled" => "▲",
        "loopback" => "◆",
        _ => "·"
    };

    public bool IsAdminDown => VisualState == "disabled";

    /// <summary>Bottom line of the faceplate tile: speed when up, otherwise a short text marker (works without colour).</summary>
    public string TileLabel => VisualState switch
    {
        "loopback" => "LOOP",
        "errdisabled" => "ERR",
        "disabled" => "OFF",
        _ => SpeedBadge
    };

    public string DuplexDisplay
    {
        get
        {
            if (!IsUp || string.IsNullOrWhiteSpace(Duplex)) return string.Empty;
            string d = Duplex.Trim();
            return d.StartsWith("a-", System.StringComparison.OrdinalIgnoreCase) ? d.Substring(2) : d;
        }
    }

    public string MacLines => HasMacAddress ? string.Join("\n", MacAddresses) : "none learned";

    public bool IsTrunk => string.Equals(Vlan, "trunk", System.StringComparison.OrdinalIgnoreCase);

    /// <summary>"20 · printers" when the name is known, otherwise just the id.</summary>
    public string VlanLabel => string.IsNullOrEmpty(VlanName) ? VlanDisplay : $"{VlanDisplay} {VlanName}";

    public string VlanDisplay => string.IsNullOrWhiteSpace(Vlan) ? "-" : Vlan;

    /// <summary>Short negotiated-speed label for the faceplate ("1G", "100M"); empty when the link is down.</summary>
    public string SpeedBadge => IsUp ? FormatSpeed(Speed) : string.Empty;

    public static string FormatSpeed(string? speed)
    {
        if (string.IsNullOrWhiteSpace(speed)) return string.Empty;
        string s = speed.Trim();
        if (s.StartsWith("a-", System.StringComparison.OrdinalIgnoreCase)) s = s.Substring(2);
        if (s.EndsWith("G", System.StringComparison.OrdinalIgnoreCase) || s.EndsWith("M", System.StringComparison.OrdinalIgnoreCase))
            return s.ToUpperInvariant();
        if (!int.TryParse(s, out int mbps)) return string.Empty;
        return mbps switch
        {
            10 => "10M",
            100 => "100M",
            1000 => "1G",
            2500 => "2.5G",
            5000 => "5G",
            10000 => "10G",
            25000 => "25G",
            40000 => "40G",
            100000 => "100G",
            _ => mbps >= 1000 ? (mbps / 1000.0).ToString("0.#") + "G" : mbps + "M"
        };
    }

    public string MacCountText => MacAddresses.Count == 0 ? string.Empty : MacAddresses.Count.ToString();

    private const int MacPreviewLimit = 8;

    public string MacHeading => $"MAC addresses ({MacAddresses.Count})";

    /// <summary>The first few learned addresses; "Copy" takes the whole list.</summary>
    public string MacPreview => MacAddresses.Count == 0 ? "none"
        : string.Join("\n", MacAddresses.Take(MacPreviewLimit))
          + (MacAddresses.Count > MacPreviewLimit ? $"\n{MacAddresses.Count - MacPreviewLimit} more" : "");

    public string VlanContext => IsTrunk ? "trunk" : string.IsNullOrWhiteSpace(Vlan) ? "" : $"VLAN {Vlan} {VlanName}".Trim();

    /// <summary>One tab-separated line for pasting into a ticket or spreadsheet.</summary>
    public string ToSummaryLine() => string.Join("\t",
        PortName, Description, StateText, VlanDisplay, VlanName, Speed, Duplex, string.Join(",", MacAddresses));

    public bool HasMacAddress => MacAddresses.Count > 0;
    public string MacAddressesDisplay => HasMacAddress ? string.Join(", ", MacAddresses) : "None Detected";

    // Helper property to extract numerical value of the port for logical layout sorting
    public int PortNumber
    {
        get
        {
            if (string.IsNullOrEmpty(PortName))
                return 0;

            // Extract trailing digits from port name (e.g. "Fa0/24" -> 24)
            var match = System.Text.RegularExpressions.Regex.Match(PortName, @"\d+$");
            if (match.Success && int.TryParse(match.Value, out int num))
            {
                return num;
            }
            return 0;
        }
    }

    public string ShortPortName
    {
        get
        {
            if (string.IsNullOrEmpty(PortName))
                return string.Empty;

            string suffix = PortNumber.ToString();

            if (PortName.StartsWith("Te", System.StringComparison.OrdinalIgnoreCase) ||
                PortName.StartsWith("Ten", System.StringComparison.OrdinalIgnoreCase))
            {
                return "T" + suffix;
            }

            if (IsUplink &&
                !PortName.StartsWith("Fa", System.StringComparison.OrdinalIgnoreCase) &&
                !PortName.StartsWith("Fast", System.StringComparison.OrdinalIgnoreCase))
            {
                return "G" + suffix;
            }

            return suffix;
        }
    }

    private bool? _isUplinkOverride;
    // Helper to determine if port is an uplink port (defaults to prefix matching, but can be overridden)
    public bool IsUplink
    {
        get => _isUplinkOverride ?? (PortName.StartsWith("Gi") || PortName.StartsWith("Te") || PortName.StartsWith("Gigabit") || PortName.StartsWith("Ten"));
        set
        {
            if (SetProperty(ref _isUplinkOverride, value))
            {
                OnPropertyChanged(nameof(ShortPortName));
            }
        }
    }
}
