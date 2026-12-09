using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace MonitorDeck.Native;

public sealed class DisplayTopologyEntry
{
    public string DeviceName { get; set; } = string.Empty;
    public string FriendlyName { get; set; } = "Display";
    public string MonitorPath { get; set; } = string.Empty;
    public uint OutputTechnology { get; set; }
    public string Connection { get; set; } = "—";
    public bool HdrSupported { get; set; }
    public bool HdrEnabled { get; set; }
    public uint BitsPerColorChannel { get; set; }
    public uint ColorEncoding { get; set; }
    public MonitorEdid? Edid { get; set; }

    public string DisplayName =>
        Edid is not null && Edid.MonitorName != "—"
            ? Edid.MonitorName
            : FriendlyName;

    public string Identity => Edid?.Identity ?? DeviceName;
}

/// <summary>
/// Maps Windows display paths to physical monitor paths, EDID, HDR and color info.
/// Read-only: no display configuration is changed.
/// </summary>
public static class DisplayTopology
{
    private const uint QdcOnlyActivePaths = 0x00000002;
    private const int ErrorInsufficientBuffer = 122;
    private const uint GetSourceName = 1;
    private const uint GetTargetName = 2;
    private const uint GetAdvancedColorInfo = 9;

    [StructLayout(LayoutKind.Sequential)]
    private struct Luid
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DeviceInfoHeader
    {
        public uint Type;
        public uint Size;
        public Luid AdapterId;
        public uint Id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SourceDeviceName
    {
        public DeviceInfoHeader Header;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string ViewGdiDeviceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct TargetDeviceName
    {
        public DeviceInfoHeader Header;
        public uint Flags;
        public uint OutputTechnology;
        public ushort EdidManufactureId;
        public ushort EdidProductCodeId;
        public uint ConnectorInstance;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string MonitorFriendlyDeviceName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string MonitorDevicePath;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AdvancedColorInfo
    {
        public DeviceInfoHeader Header;
        public uint Value;
        public uint ColorEncoding;
        public uint BitsPerColorChannel;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PathSourceInfo
    {
        public Luid AdapterId;
        public uint Id;
        public uint ModeInfoIdx;
        public uint StatusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PathTargetInfo
    {
        public Luid AdapterId;
        public uint Id;
        public uint ModeInfoIdx;
        public uint OutputTechnology;
        public uint Rotation;
        public uint Scaling;
        public uint RefreshNumerator;
        public uint RefreshDenominator;
        public uint ScanLineOrdering;
        public int TargetAvailable;
        public uint StatusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PathInfo
    {
        public PathSourceInfo SourceInfo;
        public PathTargetInfo TargetInfo;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential, Size = 64)]
    private struct ModeInfo
    {
        private readonly ulong _padding;
    }

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(uint flags, out uint pathCount, out uint modeCount);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(
        uint flags,
        ref uint pathCount,
        [Out] PathInfo[] pathArray,
        ref uint modeCount,
        [Out] ModeInfo[] modeArray,
        IntPtr currentTopologyId);

    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")]
    private static extern int GetSourceDeviceInfo(ref SourceDeviceName info);

    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")]
    private static extern int GetTargetDeviceInfo(ref TargetDeviceName info);

    [DllImport("user32.dll", EntryPoint = "DisplayConfigGetDeviceInfo")]
    private static extern int GetAdvancedColorDeviceInfo(ref AdvancedColorInfo info);

    public static List<DisplayTopologyEntry> ReadAll()
    {
        var result = new List<DisplayTopologyEntry>();

        try
        {
            uint pathCount = 0;
            uint modeCount = 0;
            int status = GetDisplayConfigBufferSizes(QdcOnlyActivePaths, out pathCount, out modeCount);
            if (status != 0)
            {
                return result;
            }

            var paths = new PathInfo[pathCount];
            var modes = new ModeInfo[modeCount];
            status = QueryDisplayConfig(
                QdcOnlyActivePaths,
                ref pathCount,
                paths,
                ref modeCount,
                modes,
                IntPtr.Zero);

            if (status == ErrorInsufficientBuffer)
            {
                // The topology changed between the size query and the read; retry once.
                if (GetDisplayConfigBufferSizes(QdcOnlyActivePaths, out pathCount, out modeCount) != 0)
                {
                    return result;
                }

                paths = new PathInfo[pathCount];
                modes = new ModeInfo[modeCount];
                status = QueryDisplayConfig(
                    QdcOnlyActivePaths,
                    ref pathCount,
                    paths,
                    ref modeCount,
                    modes,
                    IntPtr.Zero);
            }

            if (status != 0)
            {
                return result;
            }

            for (int i = 0; i < pathCount; i++)
            {
                PathInfo path = paths[i];
                if (path.TargetInfo.TargetAvailable == 0)
                {
                    continue;
                }

                var source = new SourceDeviceName
                {
                    Header = new DeviceInfoHeader
                    {
                        Type = GetSourceName,
                        Size = (uint)Marshal.SizeOf<SourceDeviceName>(),
                        AdapterId = path.SourceInfo.AdapterId,
                        Id = path.SourceInfo.Id
                    },
                    ViewGdiDeviceName = string.Empty
                };

                if (GetSourceDeviceInfo(ref source) != 0)
                {
                    continue;
                }

                var target = new TargetDeviceName
                {
                    Header = new DeviceInfoHeader
                    {
                        Type = GetTargetName,
                        Size = (uint)Marshal.SizeOf<TargetDeviceName>(),
                        AdapterId = path.TargetInfo.AdapterId,
                        Id = path.TargetInfo.Id
                    },
                    MonitorFriendlyDeviceName = string.Empty,
                    MonitorDevicePath = string.Empty
                };

                if (GetTargetDeviceInfo(ref target) != 0)
                {
                    continue;
                }

                var entry = new DisplayTopologyEntry
                {
                    DeviceName = source.ViewGdiDeviceName ?? string.Empty,
                    FriendlyName = string.IsNullOrWhiteSpace(target.MonitorFriendlyDeviceName)
                        ? "Display"
                        : target.MonitorFriendlyDeviceName,
                    MonitorPath = target.MonitorDevicePath ?? string.Empty,
                    OutputTechnology = target.OutputTechnology,
                    Connection = DescribeOutput(target.OutputTechnology)
                };

                byte[]? edid = ReadEdid(target.MonitorDevicePath);
                entry.Edid = MonitorEdid.Parse(edid);

                var color = new AdvancedColorInfo
                {
                    Header = new DeviceInfoHeader
                    {
                        Type = GetAdvancedColorInfo,
                        Size = (uint)Marshal.SizeOf<AdvancedColorInfo>(),
                        AdapterId = path.TargetInfo.AdapterId,
                        Id = path.TargetInfo.Id
                    }
                };

                if (GetAdvancedColorDeviceInfo(ref color) == 0)
                {
                    entry.HdrSupported = (color.Value & 0x01) != 0;
                    entry.HdrEnabled = (color.Value & 0x02) != 0;
                    entry.BitsPerColorChannel = color.BitsPerColorChannel;
                    entry.ColorEncoding = color.ColorEncoding;
                }

                result.Add(entry);
            }
        }
        catch
        {
            // Read-only best effort. The app falls back to plain GDI display names.
        }

        return result;
    }

    private static byte[]? ReadEdid(string? monitorPath)
    {
        if (string.IsNullOrWhiteSpace(monitorPath))
        {
            return null;
        }

        try
        {
            string[] parts = monitorPath.Split('#');
            if (parts.Length < 3)
            {
                return null;
            }

            string pnpId = parts[1];
            string instance = parts[2];
            using RegistryKey? key = Registry.LocalMachine.OpenSubKey(
                $@"SYSTEM\CurrentControlSet\Enum\DISPLAY\{pnpId}\{instance}\Device Parameters");

            return key?.GetValue("EDID") as byte[];
        }
        catch
        {
            return null;
        }
    }

    public static string DescribeOutput(uint technology) => technology switch
    {
        0 => "VGA",
        1 => "S-Video",
        2 => "Composite",
        3 => "Component",
        4 => "DVI",
        5 => "HDMI",
        6 => "LVDS",
        8 => "D-Terminal",
        9 => "SDI",
        10 => "DisplayPort",
        11 => "DisplayPort (internal)",
        12 => "UDI",
        13 => "UDI (internal)",
        14 => "SDTV dongle",
        0x80000000 => "Internal",
        _ => $"Output {technology}"
    };
}
