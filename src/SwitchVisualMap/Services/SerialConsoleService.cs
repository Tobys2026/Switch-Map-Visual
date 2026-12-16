using System;
using System.IO.Ports;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using System.Threading;
using System.Threading.Tasks;

namespace SwitchVisualMap.Services;

public class SerialConsoleService : ISwitchConnectionService, IDisposable
{
    private SerialPort? _serialPort;
    private readonly StringBuilder _buffer = new();
    private readonly SemaphoreSlim _readLock = new(1, 1);
    private readonly object _writeLock = new();

    private static readonly Regex PromptRegex = new Regex(
        @"(?:>|#|username:|password:|login:|user\s*name:|password\s*:)\s*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private bool _isSilentActive;

    // Terminal keystrokes and pastes go through one ordered writer so they can never be reordered or block the UI.
    private Channel<string>? _sendQueue;

    public event Action<string, bool>? DataReceived;
    public event Action<string>? CommandSent;

    public bool IsConnected
    {
        get
        {
            var port = _serialPort;
            if (port == null || !port.IsOpen)
                return false;

            // On Linux/macOS the handle stays "open" after a USB-serial adapter is unplugged,
            // but the device node disappears, so check for it.
            if (!OperatingSystem.IsWindows() && port.PortName.StartsWith('/'))
                return System.IO.File.Exists(port.PortName);

            return true;
        }
    }

    private void Write(string data)
    {
        var port = _serialPort ?? throw new InvalidOperationException("Serial port is not connected.");
        lock (_writeLock)
        {
            port.Write(data);
        }
    }

    public string[] GetAvailablePorts()
    {
        return SerialPort.GetPortNames();
    }

    public async Task<string> ConnectAsync(string portName, int baudRate = 9600)
    {
        await Task.Run(() => Disconnect());

        _serialPort = new SerialPort(portName, baudRate, Parity.None, 8, StopBits.One)
        {
            ReadTimeout = 5000,
            WriteTimeout = 5000,
            DtrEnable = true,
            RtsEnable = true,
            Handshake = Handshake.None
        };

        _serialPort.DataReceived += SerialPort_DataReceived;

        var openTask = Task.Run(() => _serialPort.Open());
        if (await Task.WhenAny(openTask, Task.Delay(5000)) != openTask)
        {
            _serialPort.DataReceived -= SerialPort_DataReceived;
            _serialPort.Dispose();
            _serialPort = null;
            throw new TimeoutException($"Connection to {portName} timed out. The device may be unresponsive.");
        }
        await openTask; // Propagate exceptions if any
        StartSendQueue();

        // Send a carriage return to wake up the console and get the prompt
        return await ExecuteCommandAsync("");
    }

    private void SerialPort_DataReceived(object sender, SerialDataReceivedEventArgs e)
    {
        if (_serialPort != null && _serialPort.IsOpen)
        {
            try
            {
                string data = _serialPort.ReadExisting();
                lock (_buffer)
                {
                    _buffer.Append(data);
                }
                DataReceived?.Invoke(data, _isSilentActive);
            }
            catch
            {
                // Ignore read errors during disconnect
            }
        }
    }

    public async Task<string> ExecuteCommandAsync(string command, bool silent = false)
    {
        if (!IsConnected)
            throw new InvalidOperationException("Serial port is not connected.");

        await _readLock.WaitAsync();
        try
        {
            _isSilentActive = silent;

            lock (_buffer)
            {
                _buffer.Clear();
            }

            // Write the command with a carriage return
            await Task.Run(() => Write(command + "\r\n"));
            if (!silent)
            {
                CommandSent?.Invoke(command + "\r\n");
            }

            return await WaitForPromptAsync();
        }
        finally
        {
            _isSilentActive = false;
            _readLock.Release();
        }
    }

    public async Task<string> SendCredentialsAsync(string credential)
    {
        // For sending passwords/usernames without logging them
        // Send but notify of command (with masked text if needed, let's notify with generic indicator)
        if (_serialPort == null || !_serialPort.IsOpen)
            throw new InvalidOperationException("Serial port is not connected.");

        await _readLock.WaitAsync();
        try
        {
            lock (_buffer)
            {
                _buffer.Clear();
            }

            await Task.Run(() => Write(credential + "\r\n"));
            CommandSent?.Invoke("********\r\n");

            return await WaitForPromptAsync();
        }
        finally
        {
            _readLock.Release();
        }
    }

    private async Task<string> WaitForPromptAsync()
    {
        int delayMs = 50;
        int maxIdleMs = 15000; // 15 seconds idle timeout
        int elapsedIdleMs = 0;
        int lastBufferLength = 0;

        while (true)
        {
            string currentOutput;
            lock (_buffer)
            {
                currentOutput = _buffer.ToString();
            }

            string cleaned = TerminalHelper.CleanOutput(currentOutput);
            string trimmedOutput = cleaned.TrimEnd();

            // Check if output ends with a known prompt
            if (PromptRegex.IsMatch(trimmedOutput))
            {
                return cleaned;
            }

            if (trimmedOutput.EndsWith("--More--", StringComparison.OrdinalIgnoreCase) ||
                trimmedOutput.EndsWith("- More -", StringComparison.OrdinalIgnoreCase))
            {
                if (_serialPort != null && _serialPort.IsOpen)
                {
                    await Task.Run(() =>
                    {
                        try { Write(" "); } catch { }
                    });
                    elapsedIdleMs = 0; // Reset timeout since we sent input
                }
            }

            int currentLength = currentOutput.Length;
            if (currentLength != lastBufferLength)
            {
                lastBufferLength = currentLength;
                elapsedIdleMs = 0; // Reset idle timer since we received new data
            }
            else
            {
                elapsedIdleMs += delayMs;
                if (elapsedIdleMs >= maxIdleMs)
                {
                    break; // Idle timeout exceeded
                }
            }

            await Task.Delay(delayMs);
        }

        lock (_buffer)
        {
            return TerminalHelper.CleanOutput(_buffer.ToString());
        }
    }

    public void SendRaw(string data)
    {
        if (string.IsNullOrEmpty(data)) return;

        var queue = _sendQueue;
        if (queue == null || _serialPort is not { IsOpen: true })
            return;

        queue.Writer.TryWrite(data);
    }

    private void StartSendQueue()
    {
        _sendQueue?.Writer.TryComplete();
        var queue = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });
        _sendQueue = queue;

        _ = Task.Run(async () =>
        {
            await foreach (string chunk in queue.Reader.ReadAllAsync())
            {
                try { Write(chunk); }
                catch { /* port closed or unplugged: the connection check reports it */ }
            }
        });
    }

    public void Disconnect()
    {
        _sendQueue?.Writer.TryComplete();
        _sendQueue = null;
        if (_serialPort != null)
        {
            // Detach first so a port that closed itself (e.g. unplugged USB adapter) never keeps the handler
            _serialPort.DataReceived -= SerialPort_DataReceived;
            if (_serialPort.IsOpen)
            {
                _serialPort.Close();
            }
            _serialPort.Dispose();
            _serialPort = null;
        }
    }

    public void Dispose()
    {
        Disconnect();
        _readLock.Dispose();
    }
}
