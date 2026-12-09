using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace MonitorDeck.Native;

public sealed class GamingState
{
    public bool GameMode { get; set; }
    public bool Vrr { get; set; }
    public bool? Hags { get; set; }
}

/// <summary>
/// Windows gaming switches that can be changed safely without a driver install.
/// Vendor sync modes (G-Sync / FreeSync / Intel Adaptive Sync) stay in the GPU panel.
/// </summary>
public static class GamingSettings
{
    private const string GameBarKey = @"Software\Microsoft\GameBar";
    private const string DirectXKey = @"Software\Microsoft\DirectX\UserGpuPreferences";
    private const string GraphicsDriversKey = @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers";

    public static GamingState Read()
    {
        return new GamingState
        {
            GameMode = ReadGameMode(),
            Vrr = ReadVrr(),
            Hags = ReadHags()
        };
    }

    public static bool ReadGameMode()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(GameBarKey);
            object? auto = key?.GetValue("AutoGameModeEnabled");
            if (auto is int autoValue)
            {
                return autoValue != 0;
            }

            object? allow = key?.GetValue("AllowAutoGameMode");
            if (allow is int allowValue)
            {
                return allowValue != 0;
            }
        }
        catch
        {
            // Default to Windows 11's normal Game Mode state.
        }

        return true;
    }

    public static bool SetGameMode(bool enabled)
    {
        try
        {
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(GameBarKey);
            key.SetValue("AutoGameModeEnabled", enabled ? 1 : 0, RegistryValueKind.DWord);
            key.SetValue("AllowAutoGameMode", enabled ? 1 : 0, RegistryValueKind.DWord);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool ReadVrr()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(DirectXKey);
            string? raw = key?.GetValue("DirectXUserGlobalSettings") as string;
            if (string.IsNullOrWhiteSpace(raw))
            {
                return false;
            }

            foreach (string pair in raw.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                int equal = pair.IndexOf('=');
                if (equal <= 0)
                {
                    continue;
                }

                if (pair[..equal].Trim().Equals("VRROptimizeEnable", StringComparison.OrdinalIgnoreCase))
                {
                    return pair[(equal + 1)..].Trim() == "1";
                }
            }
        }
        catch
        {
            // Unreadable DirectX settings are treated as off.
        }

        return false;
    }

    public static bool SetVrr(bool enabled)
    {
        try
        {
            using RegistryKey key = Registry.CurrentUser.CreateSubKey(DirectXKey);
            string? raw = key.GetValue("DirectXUserGlobalSettings") as string;
            var pairs = new List<string>();

            if (!string.IsNullOrWhiteSpace(raw))
            {
                foreach (string pair in raw.Split(';', StringSplitOptions.RemoveEmptyEntries))
                {
                    string trimmed = pair.Trim();
                    int equal = trimmed.IndexOf('=');
                    if (equal <= 0)
                    {
                        continue;
                    }

                    string name = trimmed[..equal].Trim();
                    if (name.Equals("VRROptimizeEnable", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    pairs.Add(trimmed);
                }
            }

            pairs.Add($"VRROptimizeEnable={(enabled ? 1 : 0)}");
            key.SetValue("DirectXUserGlobalSettings", string.Join(';', pairs), RegistryValueKind.String);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool? ReadHags()
    {
        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(GraphicsDriversKey);
            object? value = key?.GetValue("HwSchMode");
            if (value is int number)
            {
                return number switch
                {
                    2 => true,
                    1 => false,
                    _ => null
                };
            }
        }
        catch
        {
            // Unknown.
        }

        return null;
    }

    public static void OpenWindowsGraphicsSettings()
    {
        OpenUri("ms-settings:display-advancedgraphics", "ms-settings:display");
    }

    public static void OpenVendorPanel(string? vendor)
    {
        string normalized = (vendor ?? string.Empty).ToUpperInvariant();

        if (normalized.Contains("NVIDIA"))
        {
            string[] candidates =
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    "NVIDIA Corporation", "Control Panel Client", "nvcplui.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    "NVIDIA Corporation", "NVIDIA App", "NVIDIA App.exe")
            };

            foreach (string candidate in candidates)
            {
                if (File.Exists(candidate) && Start(candidate))
                {
                    return;
                }
            }

            if (StartShellApp("NVIDIACorp.NVIDIAControlPanel_56jybvy8sckqj!NVIDIACorp.NVIDIAControlPanel"))
            {
                return;
            }
        }
        else if (normalized.Contains("AMD") || normalized.Contains("RADEON"))
        {
            string[] candidates =
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    "AMD", "CNext", "CNext", "RadeonSoftware.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    "AMD", "CNext", "CNext", "RadeonSettings.exe")
            };

            foreach (string candidate in candidates)
            {
                if (File.Exists(candidate) && Start(candidate))
                {
                    return;
                }
            }
        }
        else if (normalized.Contains("INTEL"))
        {
            string[] candidates =
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    "Intel", "Intel(R) Graphics Command Center", "GCC", "GCC.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                    "Intel", "Intel(R) Graphics Command Center", "GCC", "GCC.exe")
            };

            foreach (string candidate in candidates)
            {
                if (File.Exists(candidate) && Start(candidate))
                {
                    return;
                }
            }
        }

        OpenWindowsGraphicsSettings();
    }

    private static void OpenUri(params string[] candidates)
    {
        foreach (string uri in candidates)
        {
            if (Start(uri))
            {
                return;
            }
        }
    }

    private static bool StartShellApp(string aumid)
    {
        try
        {
            var info = new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"shell:AppsFolder\\{aumid}",
                UseShellExecute = true
            };
            Process.Start(info);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool Start(string fileName)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = fileName,
                UseShellExecute = true
            });
            return true;
        }
        catch
        {
            return false;
        }
    }
}
