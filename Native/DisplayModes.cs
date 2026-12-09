using System.Runtime.InteropServices;

namespace MonitorDeck.Native;

public sealed record DisplayMode(int Width, int Height, int Frequency)
{
    public override string ToString() => $"{Width} × {Height} @ {Frequency} Hz";
}

internal static class DisplayModeNative
{
    public const int EnumCurrentSettings = -1;
    public const uint CdsUpdateRegistry = 0x00000001;
    public const uint CdsTest = 0x00000002;
    public const uint DmBitsPerPel = 0x00040000;
    public const uint DmPelsWidth = 0x00080000;
    public const uint DmPelsHeight = 0x00100000;
    public const uint DmDisplayFrequency = 0x00400000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;

        public ushort SpecVersion;
        public ushort DriverVersion;
        public ushort Size;
        public ushort DriverExtra;
        public uint Fields;
        public int PositionX;
        public int PositionY;
        public uint DisplayOrientation;
        public uint DisplayFixedOutput;
        public short Color;
        public short Duplex;
        public short YResolution;
        public short TTOption;
        public short Collate;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string FormName;

        public ushort LogPixels;
        public uint BitsPerPel;
        public uint PelsWidth;
        public uint PelsHeight;
        public uint DisplayFlags;
        public uint DisplayFrequency;
        public uint IcmMethod;
        public uint IcmIntent;
        public uint MediaType;
        public uint DitherType;
        public uint Reserved1;
        public uint Reserved2;
        public uint PanningWidth;
        public uint PanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern bool EnumDisplaySettings(string? deviceName, int modeNum, ref DevMode devMode);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int ChangeDisplaySettingsEx(string? deviceName, ref DevMode devMode, IntPtr hwnd, uint flags, IntPtr param);
}

public static class DisplayModes
{
    public static List<DisplayMode> GetModes(string deviceName)
    {
        var modes = new List<DisplayMode>();
        var seen = new HashSet<(int, int, int)>();

        for (int i = 0; ; i++)
        {
            var dm = CreateDevMode();
            if (!DisplayModeNative.EnumDisplaySettings(deviceName, i, ref dm))
            {
                break;
            }

            if (dm.BitsPerPel < 32 || dm.PelsWidth == 0 || dm.PelsHeight == 0 || dm.DisplayFrequency == 0)
            {
                continue;
            }

            var mode = new DisplayMode((int)dm.PelsWidth, (int)dm.PelsHeight, (int)dm.DisplayFrequency);
            if (seen.Add((mode.Width, mode.Height, mode.Frequency)))
            {
                modes.Add(mode);
            }
        }

        return modes
            .OrderByDescending(m => (long)m.Width * m.Height)
            .ThenBy(m => m.Width)
            .ThenByDescending(m => m.Frequency)
            .ToList();
    }

    public static DisplayMode? GetCurrent(string deviceName)
    {
        var dm = CreateDevMode();
        if (!DisplayModeNative.EnumDisplaySettings(deviceName, DisplayModeNative.EnumCurrentSettings, ref dm))
        {
            return null;
        }

        return new DisplayMode((int)dm.PelsWidth, (int)dm.PelsHeight, (int)dm.DisplayFrequency);
    }

    /// <summary>Applies a mode and returns the DISP_CHANGE_* code (0 = success).</summary>
    public static int Apply(string deviceName, DisplayMode mode)
    {
        var dm = CreateDevMode();
        if (!DisplayModeNative.EnumDisplaySettings(deviceName, DisplayModeNative.EnumCurrentSettings, ref dm))
        {
            return -1;
        }

        dm.PelsWidth = (uint)mode.Width;
        dm.PelsHeight = (uint)mode.Height;
        dm.DisplayFrequency = (uint)mode.Frequency;
        dm.Fields = DisplayModeNative.DmPelsWidth
                    | DisplayModeNative.DmPelsHeight
                    | DisplayModeNative.DmDisplayFrequency;

        int test = DisplayModeNative.ChangeDisplaySettingsEx(deviceName, ref dm, IntPtr.Zero, DisplayModeNative.CdsTest, IntPtr.Zero);
        if (test != 0)
        {
            return test;
        }

        return DisplayModeNative.ChangeDisplaySettingsEx(deviceName, ref dm, IntPtr.Zero, DisplayModeNative.CdsUpdateRegistry, IntPtr.Zero);
    }

    public static string DescribeResult(int code) => code switch
    {
        0 => "Success",
        1 => "Restart required",
        -1 => "Failed",
        -2 => "Bad mode",
        -3 => "Not updated",
        -4 => "Bad flags",
        -5 => "Bad parameters",
        -6 => "Bad dual view",
        _ => $"Unknown error ({code})"
    };

    private static DisplayModeNative.DevMode CreateDevMode() => new()
    {
        DeviceName = string.Empty,
        FormName = string.Empty,
        Size = (ushort)Marshal.SizeOf<DisplayModeNative.DevMode>()
    };
}
