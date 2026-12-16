# Switch Map Visual

[![build](https://github.com/Tobys2026/Switch-Map-Visual/actions/workflows/build.yml/badge.svg)](https://github.com/Tobys2026/Switch-Map-Visual/actions/workflows/build.yml)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)
![Avalonia](https://img.shields.io/badge/UI-Avalonia%2012-8B44AC)
![Platform](https://img.shields.io/badge/platform-Linux%20%7C%20Windows%20%7C%20macOS-blue)
![License](https://img.shields.io/badge/license-MIT-green)

**See your switch at a glance.** Switch Map Visual is a cross-platform desktop app that connects to a network switch over its **serial console** and turns the CLI output into a **live visual port map**: link state, VLANs, speeds, learned MAC addresses and loopbacks, all drawn on a front-panel view of the switch.

No agents, no SNMP, no network access to the switch needed. Just a console cable.

## Contents

- [Features](#features)
- [Supported switches](#supported-switches)
- [Quick start](#quick-start)
- [Platform notes](#platform-notes)
- [Keyboard shortcuts](#keyboard-shortcuts)
- [How it works](#how-it-works)
- [Development](#development)
- [Security notes](#security-notes)
- [Known limitations](#known-limitations)
- [Roadmap](#roadmap)
- [License](#license)

## Features

**Visualise**
- **Front panel on every page.** Each jack and SFP cage shows its state. Faults carry a text marker (`ERR`, `LOOP`, `OFF`) as well as colour, so it works for colour-blind users. Stack members get their own panel.
- **Sortable, filterable port table.** Filter by port, description, VLAN or MAC (press `/` or `Ctrl+F`). Copy the table, a port summary or MAC lists to the clipboard.
- **VLAN names** next to every VLAN id. Pick a VLAN to filter the table to its ports.
- **MAC learning** per port, with the switch's own MACs filtered out.
- **Loopback detection** from both syslog messages and port state.
- **Events log** of link changes, faults and console connect/disconnect, plus a status bar with port counts and the time of the last poll.

**Control**
- **Port actions (Cisco):** `show interface`, `show mac`, and Shutdown / No shutdown. Commands run visibly in the terminal and only from a clean exec prompt. Anything that changes the switch lists the commands and asks first. Changes are **not** saved to startup config.
- **Real console terminal** (`F2`): a VT100-style emulator with 5,000 lines of scrollback, colours, line editing, command history, Tab completion, `?` help, `Ctrl+C` / `Ctrl+Z`, mouse selection, copy and paste.
- **Automatic login:** username/password prompts and `enable` are handled for you.

**Keep up to date**
- **Background polling** every 15 seconds, plus real-time updates from syslog link events. Polling runs hidden and only when the terminal sits at a clean exec prompt, so it never lands in a half-typed command or config mode. After you run a command the port map refreshes by itself.

**Export**
- Version, running-config, MAC/ARP tables, VLANs, spanning tree and more, as text or JSON. Choose which commands to include.

**Adapts to your screen**
- The layout responds to window size, so it works as a half-screen tile: port details move under the table and less important columns are hidden. `Ctrl` `+` / `-` / `0` zooms the whole interface.

## Supported switches

| Vendor | Model | Ports & VLANs | Syslog events | Port actions |
|---|---|---|---|---|
| Cisco | Catalyst (IOS) | Yes | Yes | Yes |
| Dell | PowerConnect 5548 | Yes (VLAN column shows `n/a`) | Yes (unverified) | Not yet |

Other vendors are easy to add. See [How it works](#how-it-works).

## Quick start

**You need:** the [.NET 10 SDK](https://dotnet.microsoft.com/download) and a USB-to-serial (console) cable.

```bash
git clone https://github.com/Tobys2026/Switch-Map-Visual.git
cd Switch-Map-Visual
dotnet run --project src/SwitchVisualMap
```

1. Plug in the console cable and pick the serial port.
2. Choose the switch profile (Cisco or Dell). The default baud rate is 9600.
3. Connect, and enter credentials if prompted.

**No switch to hand?** Try the demo, which runs against a simulated Cisco console:

```bash
dotnet run --project src/SwitchVisualMap -- --demo
```

## Platform notes

### Linux

```bash
sudo pacman -S dotnet-sdk          # Arch. Or use mise / the dotnet-install script
sudo usermod -aG uucp "$USER"      # serial devices belong to group "uucp" on Arch
```

- Log out and back in after changing groups. On Debian/Ubuntu the group is `dialout` instead of `uucp`.
- USB console cables show up as `/dev/ttyUSB0` (FTDI/CH340/CP210x) or `/dev/ttyACM0` (Cisco USB console).
- If a serial port is missing from the list, check `ls -l /dev/ttyUSB* /dev/ttyACM*` and that `brltty` isn't grabbing the device.
- **Hyprland** with `xwayland:force_zero_scaling`: the app reads each monitor's scale from `hyprctl`. Set `AVALONIA_SCREEN_SCALE_FACTORS` yourself to override it.

### Windows

Same `dotnet run` command. Ports appear as `COM3`, `COM4`, and so on.

### macOS

Same `dotnet run` command. The console cable appears as `/dev/tty.usbserial-*`.

## Keyboard shortcuts

| Key | Action |
|---|---|
| `F2` | Open the Terminal page |
| `/` or `Ctrl+F` | Filter the port table |
| `Ctrl` `+` / `-` / `0` | Zoom in / out / reset |
| `Ctrl+Shift+C` | Copy terminal selection |
| `Ctrl+Shift+V`, right-click or middle-click | Paste into the terminal |
| `Ctrl+C` / `Ctrl+Z` | Sent to the switch from the terminal |

## How it works

```
Serial port ──► SerialConsoleService ──► prompt detection / paging
                                              │
                                              ▼
                      IPortParser (Cisco / Dell) ──► PortInfo models
                                              │
                                              ▼
                       MainViewModel ──► Avalonia window (MainWindow)
```

- `Services/SerialConsoleService.cs` sends commands, waits for the prompt and handles `--More--` paging.
- `Services/PortParser.cs` and `DellPortParser.cs` parse vendor CLI output into `PortInfo`.
- `Services/SwitchProfiles.cs` holds the per-vendor commands. **Adding a vendor means adding a profile and a parser.**
- `Services/SyslogEventParser.cs` turns the raw serial stream into link and loopback events, buffered per line, in Cisco and Dell formats.
- `Services/FaceplateBuilder.cs` lays out the front panel.
- `Services/DemoSwitchConnection.cs` is the simulated switch behind `--demo`.

## Development

```bash
dotnet build SwitchMapVisual.slnx
dotnet test SwitchMapVisual.slnx
```

The xUnit suite (125 tests) covers the parsers, terminal emulator, key mapping, view model, VLAN handling and display scaling. Sample CLI output used for development lives in `tests/fixtures/`, and UI mockups are in `docs/mockups/`. CI runs the build and tests on every push.

## Security notes

- Credentials are entered in a masked box, cleared immediately after sending, and logged as `********`.
- **Exports contain the running-config**, which may include password hashes and SNMP community strings. Treat exported files as sensitive.

## Known limitations

- **Not yet tested on real hardware.** Terminal key handling (backspace as erase, arrow keys as ANSI sequences) is tested against the built-in demo switch and Cisco IOS conventions only. Port actions have only been run against the demo switch.
- **Dell VLANs show as `n/a`.** The Dell `show interfaces status` layouts have no VLAN column. Reading VLANs from `show vlan` needs a real PowerConnect capture to implement reliably, and the VLAN names parsing is not checked against real output yet.
- **Dell syslog link messages** (`%LINK-W-Down` / `%LINK-I-Up`) are matched from the documented format but not verified on hardware. The 15-second poll covers the gap.
- **Front panel layout** is a Catalyst-style heuristic: odd ports on top, with module, 10G and SFP-type ports drawn as cages.
- **Port actions are not offered on Dell** yet.

## Roadmap

- [x] Unit tests for the port parsers
- [x] Cross-platform UI (ported from WPF to Avalonia)
- [ ] Verify against real Cisco and Dell hardware
- [ ] More vendor profiles (HP/Aruba, Juniper)
- [ ] Split `MainViewModel` into smaller services
- [ ] SSH/Telnet connections in addition to serial

## License

[MIT](LICENSE)
