using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace MonitorDeck.Native;

public sealed class GpuDetails
{
    public string Name { get; set; } = "Unknown adapter";
    public string Chip { get; set; } = "—";
    public string Vendor { get; set; } = "—";
    public string DeviceId { get; set; } = "—";
    public string VramText { get; set; } = "—";
    public string DriverVersion { get; set; } = "—";
    public string DriverDateText { get; set; } = "—";
    public string Provider { get; set; } = "—";
    public string Service { get; set; } = "—";
    public string AdapterStatus { get; set; } = "Unknown";
    public bool DriverInstalled { get; set; }
    public bool ServicePresent { get; set; }
    public bool AdapterWorking { get; set; }
}

public sealed class DisplayDetails
{
    public string Name { get; set; } = "—";
    public string DeviceId { get; set; } = "—";
    public string Driver { get; set; } = "—";
    public string Status { get; set; } = "Unknown";
    public bool Present { get; set; }
    public bool Working { get; set; }
}

public sealed class SystemSnapshot
{
    public GpuDetails Gpu { get; set; } = new();
    public DisplayDetails Display { get; set; } = new();
}

/// <summary>
/// Read-only system inspection. Never installs, updates or changes a driver.
/// </summary>
public static class SystemProbe
{
    private const uint DnStarted = 0x00000008;
    private const uint DnHasProblem = 0x00000400;
    private const uint DisplayDeviceActive = 0x00000001;
    private const uint DisplayDeviceMirroring = 0x00000008;
    private const uint DisplayDevicePrimary = 0x00000004;
    private const int ConfigFlagDisabled = 0x00000001;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Size;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;

        public int StateFlags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceId;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? device, uint deviceNumber, ref DisplayDevice displayDevice, uint flags);

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
    private static extern int CM_Locate_DevNode(out uint deviceInstance, string deviceId, uint flags);

    [DllImport("cfgmgr32.dll")]
    private static extern int CM_Get_DevNode_Status(out uint status, out uint problem, uint deviceInstance, uint flags);

    public static SystemSnapshot Read()
    {
        var snapshot = new SystemSnapshot();

        DisplayDevice? adapter = null;
        for (uint index = 0; index < 16; index++)
        {
            var candidate = NewDisplayDevice();
            if (!EnumDisplayDevices(null, index, ref candidate, 0))
            {
                break;
            }

            if ((candidate.StateFlags & DisplayDeviceMirroring) != 0)
            {
                continue;
            }

            if (adapter is null ||
                ((candidate.StateFlags & DisplayDevicePrimary) != 0 && (adapter.Value.StateFlags & DisplayDevicePrimary) == 0))
            {
                adapter = candidate;
            }
        }

        DisplayDevice? monitor = null;
        if (adapter is not null)
        {
            var candidate = NewDisplayDevice();
            if (EnumDisplayDevices(adapter.Value.DeviceName, 0, ref candidate, 0))
            {
                monitor = candidate;
            }
        }

        var gpuRegistry = ReadGpuRegistry(adapter?.DeviceString, adapter?.DeviceId);
        AdapterInstance? instance = adapter is null ? null : ReadAdapterInstance(adapter.Value.DeviceId);
        string? service = gpuRegistry?.Service;
        if (string.IsNullOrWhiteSpace(service))
        {
            service = instance?.Service;
        }

        var gpu = new GpuDetails
        {
            Name = gpuRegistry?.Description ?? adapter?.DeviceString ?? "Unknown adapter",
            Chip = gpuRegistry?.Chip ?? gpuRegistry?.Description ?? "—",
            Vendor = gpuRegistry?.Provider ?? "—",
            DeviceId = adapter?.DeviceId ?? gpuRegistry?.MatchingId ?? "—",
            VramText = FormatBytes(gpuRegistry?.VramBytes ?? 0),
            DriverVersion = gpuRegistry?.DriverVersion ?? "—",
            DriverDateText = FormatDate(gpuRegistry?.DriverDate),
            Provider = gpuRegistry?.Provider ?? "—",
            Service = string.IsNullOrWhiteSpace(service) ? "—" : service,
            DriverInstalled = !string.IsNullOrWhiteSpace(gpuRegistry?.DriverVersion),
            ServicePresent = IsServicePresent(service),
            AdapterStatus = "Unknown",
            AdapterWorking = false
        };

        if (adapter is not null && !string.IsNullOrWhiteSpace(adapter.Value.DeviceId))
        {
            (bool started, string status) = ReadDeviceStatus(instance?.InstanceId, adapter.Value.DeviceId, instance?.Disabled == true);
            gpu.AdapterStatus = started
                ? "Working properly"
                : status;
            gpu.AdapterWorking = started;
        }
        else if ((adapter?.StateFlags & DisplayDeviceActive) != 0)
        {
            gpu.AdapterStatus = "Active";
            gpu.AdapterWorking = true;
        }

        var display = new DisplayDetails
        {
            Name = monitor?.DeviceString ?? "Generic PnP Monitor",
            DeviceId = monitor?.DeviceId ?? "—",
            Driver = monitor?.DeviceString ?? "—",
            Present = monitor is not null,
            Working = monitor is not null,
            Status = monitor is not null ? "Connected" : "Not connected"
        };

        // EnumDisplayDevices only reports attached monitors, so presence is already
        // trustworthy. A device-node status is a bonus when Windows exposes it.
        if (monitor is not null && !string.IsNullOrWhiteSpace(monitor.Value.DeviceId))
        {
            (bool started, string status) = ReadDeviceStatus(null, monitor.Value.DeviceId, false);
            if (started)
            {
                display.Status = "Working properly";
            }
            else if (status is not "Unknown" and not "Not found")
            {
                display.Status = status;
                display.Working = false;
            }
        }

        snapshot.Gpu = gpu;
        snapshot.Display = display;
        return snapshot;
    }

    private static DisplayDevice NewDisplayDevice() => new()
    {
        Size = Marshal.SizeOf<DisplayDevice>(),
        DeviceName = string.Empty,
        DeviceString = string.Empty,
        DeviceId = string.Empty,
        DeviceKey = string.Empty
    };

    private sealed class AdapterInstance
    {
        public string? InstanceId;
        public string? Service;
        public bool Disabled;
    }

    /// <summary>
    /// DisplayDevices returns a hardware ID such as PCI\VEN_...&amp;REV_A1 without the
    /// PCI instance suffix. The Enum key has the full instance plus the driver service.
    /// </summary>
    private static AdapterInstance? ReadAdapterInstance(string hardwareId)
    {
        int slash = hardwareId.IndexOf('\\');
        if (slash <= 0 || slash >= hardwareId.Length - 1)
        {
            return null;
        }

        string enumerator = hardwareId[..slash];
        string hardware = hardwareId[(slash + 1)..];

        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(
                $@"SYSTEM\CurrentControlSet\Enum\{enumerator}\{hardware}");

            if (key is null)
            {
                return null;
            }

            foreach (string name in key.GetSubKeyNames())
            {
                using RegistryKey? child = key.OpenSubKey(name);
                if (child is null)
                {
                    continue;
                }

                int flags = child.GetValue("ConfigFlags") is int number ? number : 0;
                return new AdapterInstance
                {
                    InstanceId = $@"{hardwareId}\{name}",
                    Service = child.GetValue("Service") as string,
                    Disabled = (flags & ConfigFlagDisabled) != 0
                };
            }
        }
        catch
        {
            // Registry enumeration is best-effort and read-only.
        }

        return null;
    }

    private static (bool Started, string Status) ReadDeviceStatus(string? fullInstanceId, string fallbackId, bool disabled)
    {
        try
        {
            string? id = fullInstanceId;
            if (id is null)
            {
                if (CM_Locate_DevNode(out _, fallbackId, 0) != 0)
                {
                    return (false, disabled ? "Disabled" : "Unknown");
                }

                id = fallbackId;
            }

            if (CM_Locate_DevNode(out uint instance, id, 0) != 0)
            {
                return (false, disabled ? "Disabled" : "Unknown");
            }

            if (CM_Get_DevNode_Status(out uint status, out uint problem, instance, 0) != 0)
            {
                return (false, "Unknown");
            }

            if ((status & DnHasProblem) != 0)
            {
                return problem switch
                {
                    22 => (false, "Disabled"),
                    28 => (false, "Driver not installed"),
                    _ => (false, $"Problem code {problem}")
                };
            }

            if ((status & DnStarted) == 0)
            {
                return (false, "Not started");
            }

            return (true, "Working properly");
        }
        catch
        {
            return (false, "Unknown");
        }
    }

    private sealed class GpuRegistry
    {
        public string? Description;
        public string? Provider;
        public string? DriverVersion;
        public string? DriverDate;
        public string? Chip;
        public string? Service;
        public string? MatchingId;
        public ulong VramBytes;
    }

    private static GpuRegistry? ReadGpuRegistry(string? adapterName, string? adapterId)
    {
        const string classKey = @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}";
        try
        {
            using RegistryKey? classes = Registry.LocalMachine.OpenSubKey(classKey);
            if (classes is null)
            {
                return null;
            }

            GpuRegistry? fallback = null;
            foreach (string subKeyName in classes.GetSubKeyNames())
            {
                if (subKeyName.Length != 4 || !subKeyName.All(char.IsDigit))
                {
                    continue;
                }

                try
                {
                    using RegistryKey? key = classes.OpenSubKey(subKeyName);
                    if (key is null)
                    {
                        continue;
                    }

                    string? description = key.GetValue("DriverDesc") as string;
                    if (string.IsNullOrWhiteSpace(description))
                    {
                        continue;
                    }

                    var entry = new GpuRegistry
                    {
                        Description = description,
                        Provider = key.GetValue("ProviderName") as string,
                        DriverVersion = key.GetValue("DriverVersion") as string,
                        DriverDate = key.GetValue("DriverDate") as string,
                        Chip = key.GetValue("HardwareInformation.ChipType") as string,
                        Service = key.GetValue("Service") as string,
                        MatchingId = key.GetValue("MatchingDeviceId") as string,
                        VramBytes = ReadVram(key)
                    };

                    fallback ??= entry;

                    string match = entry.MatchingId ?? string.Empty;
                    if (!string.IsNullOrWhiteSpace(match) &&
                        !string.IsNullOrWhiteSpace(adapterId) &&
                        adapterId.Contains(match, StringComparison.OrdinalIgnoreCase))
                    {
                        return entry;
                    }

                    if (!string.IsNullOrWhiteSpace(adapterName) &&
                        string.Equals(description, adapterName, StringComparison.OrdinalIgnoreCase))
                    {
                        return entry;
                    }
                }
                catch
                {
                    // Some class subkeys are protected; skip them.
                }
            }

            return fallback;
        }
        catch
        {
            return null;
        }
    }

    private static ulong ReadVram(RegistryKey key)
    {
        try
        {
            object? value = key.GetValue("HardwareInformation.qwMemorySize")
                             ?? key.GetValue("HardwareInformation.MemorySize");

            return value switch
            {
                long number when number > 0 => (ulong)number,
                int number when number > 0 => (uint)number,
                byte[] bytes when bytes.Length == 8 => BitConverter.ToUInt64(bytes, 0),
                byte[] bytes when bytes.Length == 4 => BitConverter.ToUInt32(bytes, 0),
                _ => 0
            };
        }
        catch
        {
            return 0;
        }
    }

    private static bool IsServicePresent(string? service)
    {
        if (string.IsNullOrWhiteSpace(service))
        {
            return false;
        }

        try
        {
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\" + service);
            return key is not null;
        }
        catch
        {
            return false;
        }
    }

    private static string FormatBytes(ulong bytes)
    {
        if (bytes == 0)
        {
            return "—";
        }

        if (bytes >= 1UL << 30)
        {
            return $"{bytes / (double)(1UL << 30):0.#} GB";
        }

        return $"{bytes / (1UL << 20):0} MB";
    }

    private static string FormatDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "—";
        }

        return DateTime.TryParse(raw, CultureInfo.CurrentCulture, DateTimeStyles.None, out DateTime parsed)
            ? parsed.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : raw;
    }
}
