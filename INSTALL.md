# Install MonitorDeck

MonitorDeck is portable. There is no installer and no admin prompt.

## What you need

- Windows 10 or Windows 11 (64-bit)
- The **[.NET 9 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/9.0)**
- An HDMI or DisplayPort cable
- **DDC/CI enabled** in your monitor menu

![MonitorDeck overview](docs/screenshots/overview.png)

## Steps

1. Open the **[Releases page](../../releases/latest)**.
2. Download **`MonitorDeck-win-x64.zip`**.
3. Right-click the zip and choose **Extract All**.
4. Open the extracted folder.
5. If the app does not start, install the
   **[.NET 9 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/9.0)**
   and try again.
6. Run **`MonitorDeck.exe`**.

Windows may show a SmartScreen warning because the app is not code-signed.
Choose **More info → Run anyway**.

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
