# Switch Map Visual

[![build](https://github.com/Tobys2026/Switch-Map-Visual/actions/workflows/build.yml/badge.svg)](https://github.com/Tobys2026/Switch-Map-Visual/actions/workflows/build.yml)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)
![Platform](https://img.shields.io/badge/platform-Windows-blue)
![License](https://img.shields.io/badge/license-MIT-green)

A Windows desktop app that connects to a network switch over its **serial console** and turns the CLI output into a **live visual port map**: link state, VLANs, speeds, learned MAC addresses and loopbacks, at a glance.

<!-- TODO: add a screenshot or GIF here, e.g. docs/screenshot.png -->
<!-- ![Switch Map Visual](docs/screenshot.png) -->

## Features

- **Live port map** with status, speed, duplex, VLAN and description for every port
- **MAC address learning** per port, with the switch's own MACs filtered out
- **Loopback detection**, from both syslog messages and port state
- **Automatic login flow**: username/password prompts and `enable` are handled for you
- **Background polling** every 15 seconds, plus real-time updates from syslog link events
- **One-click export** of version, running-config, MAC/ARP tables, VLANs, spanning tree and more, as text or JSON
- **Built-in terminal** for typing commands directly
- **Vendor profiles** for Cisco Catalyst and Dell PowerConnect 5548, easy to extend

## Tech stack

C# · .NET 10 · WPF · MVVM · `System.IO.Ports`

## Getting started

**Requirements:** Windows, the [.NET 10 SDK](https://dotnet.microsoft.com/download), and a USB-to-serial (console) cable.

```powershell
git clone https://github.com/Tobys2026/Switch-Map-Visual.git
cd Switch-Map-Visual
dotnet run --project src/SwitchVisualMap
```

1. Plug in the console cable and pick the COM port.
2. Choose the switch profile (Cisco / Dell). The default baud rate is 9600.
3. Connect. Enter credentials if prompted.

## How it works

```
Serial port ──► SerialConsoleService ──► prompt detection / paging
                                              │
                                              ▼
                      IPortParser (Cisco / Dell) ──► PortInfo models
                                              │
                                              ▼
                       MainViewModel ──► WPF port map (MainWindow)
```

- `Services/SerialConsoleService.cs` sends commands, waits for the prompt and handles `--More--` paging.
- `Services/PortParser.cs` and `DellPortParser.cs` parse vendor CLI output into `PortInfo`.
- `Services/SwitchProfiles.cs` holds the per-vendor commands. Adding a vendor means adding a profile and a parser.
- Sample CLI output used for development lives in `tests/fixtures/`.

## Security notes

- Credentials are entered in a `PasswordBox`, cleared immediately after sending, and logged as `********`.
- **Exports contain the running-config**, which may include password hashes and SNMP community strings. Treat exported files as sensitive.

## Roadmap

- [ ] Unit tests for the port parsers
- [ ] More vendor profiles (HP/Aruba, Juniper)
- [ ] Split `MainViewModel` into smaller services
- [ ] SSH/Telnet connections in addition to serial

## License

[MIT](LICENSE)
