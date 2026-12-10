using System;
using System.Threading.Tasks;

namespace SwitchVisualMap.Services;

public interface ISwitchConnectionService
{
    string[] GetAvailablePorts();
    Task<string> ConnectAsync(string portName, int baudRate = 9600);
    Task<string> ExecuteCommandAsync(string command, bool silent = false);
    Task<string> SendCredentialsAsync(string credential);
    void Disconnect();
    bool IsConnected { get; }
    void SendRaw(string data);
    event Action<string, bool>? DataReceived;
    event Action<string>? CommandSent;
}
