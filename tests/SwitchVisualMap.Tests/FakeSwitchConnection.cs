using SwitchVisualMap.Services;

namespace SwitchVisualMap.Tests;

/// <summary>Scripted stand-in for the serial console: maps a command to canned output and records what was sent.</summary>
public class FakeSwitchConnection : ISwitchConnectionService
{
    private readonly object _lock = new();
    private readonly List<string> _commands = new();

    public Dictionary<string, string> Responses { get; } = new(StringComparer.OrdinalIgnoreCase);
    public string Prompt { get; set; } = "\r\nSwitch#";
    public TimeSpan CommandDelay { get; set; } = TimeSpan.Zero;
    public bool Connected { get; set; } = true;

    public event Action<string, bool>? DataReceived;
#pragma warning disable CS0067
    public event Action<string>? CommandSent;
#pragma warning restore CS0067

    public bool IsConnected => Connected;

    public IReadOnlyList<string> Commands
    {
        get { lock (_lock) return _commands.ToList(); }
    }

    public int Count(string command) => Commands.Count(c => c.Equals(command, StringComparison.OrdinalIgnoreCase));

    public string[] GetAvailablePorts() => new[] { "/dev/ttyUSB0" };

    public Task<string> ConnectAsync(string portName, int baudRate = 9600) => Task.FromResult(Prompt);

    public async Task<string> ExecuteCommandAsync(string command, bool silent = false)
    {
        if (!Connected)
            throw new InvalidOperationException("Serial port is not connected.");

        lock (_lock) _commands.Add(command);
        if (CommandDelay > TimeSpan.Zero)
            await Task.Delay(CommandDelay);

        return Responses.TryGetValue(command, out var output) ? output + Prompt : Prompt;
    }

    public Task<string> SendCredentialsAsync(string credential) => Task.FromResult(Prompt);
    public void Disconnect() => Connected = false;
    public void SendRaw(string data) { }

    public void Receive(string data) => DataReceived?.Invoke(data, false);
}
