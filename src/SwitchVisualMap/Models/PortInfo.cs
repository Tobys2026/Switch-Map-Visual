using SwitchVisualMap.ViewModels;

namespace SwitchVisualMap.Models;

public class PortInfo : ViewModelBase
{
    private string _portName = string.Empty;
    private string _description = string.Empty;
    private string _status = string.Empty;
    private string _vlan = string.Empty;
    private string _duplex = string.Empty;
    private string _speed = string.Empty;
    private string _type = string.Empty;
    private System.Collections.Generic.List<string> _macAddresses = new();
    private bool _isLoopback;

    public bool IsLoopback
    {
        get => _isLoopback;
        set => SetProperty(ref _isLoopback, value);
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
        set => SetProperty(ref _status, value);
    }

    public string Vlan
    {
        get => _vlan;
        set => SetProperty(ref _vlan, value);
    }

    public string Duplex
    {
        get => _duplex;
        set => SetProperty(ref _duplex, value);
    }

    public string Speed
    {
        get => _speed;
        set => SetProperty(ref _speed, value);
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
            }
        }
    }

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
