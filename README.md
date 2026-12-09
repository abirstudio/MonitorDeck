# MonitorDeck

**Hardware monitor control for Windows — brightness, contrast, color, volume, display modes and gaming tools in one small dashboard.**

No ads. No telemetry. No driver installs.

![Windows 10 | 11](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4?logo=windows&logoColor=white)
![.NET 9](https://img.shields.io/badge/.NET-9.0-512BD4?logo=dotnet&logoColor=white)
![MIT License](https://img.shields.io/badge/license-MIT-7C6CF6.svg)

![MonitorDeck overview](docs/screenshots/overview.png)

## Download and install

1. Open **[Releases](../../releases/latest)**.
2. Download **`MonitorDeck-win-x64.zip`**.
3. Extract the zip.
4. Install the **[.NET 9 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/9.0)** (one time).
5. Run **`MonitorDeck.exe`**.

That is all. No installer, no admin prompt, no background service.

> Windows SmartScreen may warn because the app is not code-signed. Choose **More info → Run anyway**.
>
> For hardware control, enable **DDC/CI** in your monitor's OSD menu.

Need pictures and troubleshooting? See **[INSTALL.md](INSTALL.md)**.

## Features

- **Real hardware control** over DDC/CI: brightness, contrast, sharpness and volume.
- **Display modes**: resolution and refresh rate changes with a 15 second auto-revert.
- **Full monitor details** from EDID: model, serial, panel size, native mode, FreeSync range, HDR and audio support.
- **Per-monitor volume** when more than one display is connected.
- **Gaming preset** with Undo: balanced picture, Windows Game Mode and variable refresh rate.
- **Gaming status**: G-Sync / FreeSync / Adaptive Sync detected from the monitor, plus one-click access to the GPU panel.
- **Advanced VCP tools**: scan every control your panel reports, read and write raw values.
- **Read-only system check**: GPU, driver, monitor driver and DDC/CI status. Nothing is installed or modified.
- **Start with Windows**, start minimized to tray, restore your last picture settings.
- **Tray brightness slider** and global hotkeys.

| Gaming | Advanced |
| --- | --- |
| ![Gaming page](docs/screenshots/gaming.png) | ![Advanced page](docs/screenshots/advanced.png) |

## Hotkeys and tray

| Action | Result |
| --- | --- |
| `Ctrl + Alt + ↑` | Brightness +5 |
| `Ctrl + Alt + ↓` | Brightness −5 |
| Left-click tray icon | Brightness slider |
| Right-click tray icon | Open app, turn off display, exit |
| Close window | Keeps running in the tray |

Use **Exit** in the tray menu to quit fully.

## Safety and limits

- MonitorDeck only talks to the monitor through **DDC/CI**. It does not flash, install or update display drivers.
- Some monitors reject some controls. The app reports the failure instead of forcing a value.
- **V-Sync is a per-game setting.** Windows cannot force it system-wide — use the game or GPU panel.
- **G-Sync / FreeSync** are driver features. MonitorDeck shows what the monitor reports and opens the NVIDIA, AMD or Intel panel.
- Input latency ("MS") is usually not in EDID. The app says **not reported** instead of showing a fake number.
- A display power-off command may need the physical power button on some monitors.

## Settings

Settings are saved to:

```
%LOCALAPPDATA%\MonitorDeck\settings.json
```

Delete that file to reset everything. Startup uses the current-user Run key and launches `MonitorDeck.exe --startup`.

## Build from source

Requirements: Windows 10/11, .NET 9 SDK.

```powershell
git clone https://github.com/abirhassanBD/MonitorDeck.git
cd MonitorDeck
dotnet build MonitorDeck.csproj -c Release
```

The app will be in `bin\Release\net9.0-windows\MonitorDeck.exe`.

## Project layout

```
MonitorDeck/
├─ Native/                 DDC/CI, EDID, display modes, settings, Windows integration
├─ Assets/                 App icon
├─ docs/screenshots/       README images
├─ MainWindow.xaml(.cs)    Dashboard
├─ BrightnessFlyout.xaml   Tray slider
└─ MonitorDeck.csproj
```

## Contributing

Bug reports and pull requests are welcome. Please include your Windows version, GPU and monitor model in bug reports.

## License

[MIT](LICENSE) © 2026 MonitorDeck contributors.
