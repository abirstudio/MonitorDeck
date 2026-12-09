# Install MonitorDeck

MonitorDeck is a portable Windows app. It never asks for admin rights and does not run a background service.

## What you need

- Windows 10 or Windows 11 (64-bit)
- An HDMI or DisplayPort cable
- **DDC/CI enabled** in your monitor menu
- The **[.NET 9 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/9.0)** (the installer can add it for you)

![MonitorDeck overview](docs/screenshots/overview.png)

## Option 1: installer (recommended)

1. Open the **[Releases page](../../releases/latest)**.
2. Download **`MonitorDeckSetup.exe`**.
3. Run it.
4. If .NET 9 is missing, the setup installs it with winget automatically.
5. Launch MonitorDeck from the Start Menu.

The app is installed to:

```
%LOCALAPPDATA%\Programs\MonitorDeck
```

Windows may show a SmartScreen warning because the app is not code-signed.
Choose **More info → Run anyway**.

## Option 2: one command

Open PowerShell and run:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -Command "irm https://raw.githubusercontent.com/abirhassanBD/MonitorDeck/main/install.ps1 | iex"
```

This downloads the latest release, installs it to the same folder, and adds a Start Menu shortcut.

## Option 3: portable zip

1. Open the **[Releases page](../../releases/latest)**.
2. Download **`MonitorDeck-win-x64.zip`**.
3. Right-click the zip and choose **Extract All**.
4. Install the **[.NET 9 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/9.0)** if the app does not start.
5. Run **`MonitorDeck.exe`**.

## First run

1. Enable **DDC/CI** in your monitor menu (usually under System or OSD settings).
2. Start MonitorDeck.
3. Your monitor should appear in the top-left card.
4. Move the **Brightness** slider. The monitor backlight should change.

If DDC/CI is not available, check the cable (HDMI and DisplayPort work best)
and try another port on the GPU.

## Tray and hotkeys

| Action | Result |
| --- | --- |
| `Ctrl + Alt + ↑` | Brightness +5 |
| `Ctrl + Alt + ↓` | Brightness −5 |
| Left-click tray icon | Brightness slider |
| Right-click tray icon | Open app, turn off display, exit |

Closing the window keeps MonitorDeck in the tray.
Use **Exit** in the tray menu to quit.

## Start with Windows

Open **Settings** and turn on **Start with Windows**.
Turn on **Start minimized to tray** if you want it to stay hidden at login.

## Uninstall

**Installer or one-command install**

1. Open Windows **Settings → Apps → Installed apps**.
2. Find **MonitorDeck** and choose **Uninstall**.
3. Optional: delete `%LOCALAPPDATA%\MonitorDeck` to remove saved settings.

**Portable zip**

1. Turn off **Start with Windows** in Settings.
2. Right-click the tray icon and choose **Exit**.
3. Delete the MonitorDeck folder.
4. Optional: delete `%LOCALAPPDATA%\MonitorDeck` to remove saved settings.

## Troubleshooting

**No display found**
- Enable DDC/CI in the monitor menu.
- Reconnect the HDMI/DisplayPort cable.
- Some USB-C hubs and adapters do not pass DDC/CI.

**A slider does not move**
- The panel may not support that control. This is common for volume and sharpness.
- The app reports a failure instead of forcing the value.

**Hotkeys do nothing**
- Another app may already use `Ctrl + Alt + ↑/↓`.
- Restart MonitorDeck after closing that app.
