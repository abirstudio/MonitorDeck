using System.ComponentModel;
using System.Runtime.InteropServices;

namespace MonitorDeck.Native;

internal static class NativeMethods
{
    public const int MonitorInfoPrimary = 0x00000001;

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct MonitorInfoEx
    {
        public int Size;
        public Rect Monitor;
        public Rect Work;
        public int Flags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct PhysicalMonitor
    {
        public IntPtr Handle;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Description;
    }

    public delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, ref Rect rect, IntPtr data);

    [DllImport("user32.dll")]
    public static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfoEx info);

    [DllImport("dxva2.dll", SetLastError = true)]
    public static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr monitor, out uint count);

    [DllImport("dxva2.dll", SetLastError = true)]
    public static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr monitor, uint count, [Out] PhysicalMonitor[] physicalMonitors);

    [DllImport("dxva2.dll", SetLastError = true)]
    public static extern bool DestroyPhysicalMonitors(uint count, [In] PhysicalMonitor[] physicalMonitors);

    [DllImport("dxva2.dll", SetLastError = true)]
    public static extern bool GetMonitorCapabilities(IntPtr monitor, out uint capabilities, out uint colorTemperatures);

    [DllImport("dxva2.dll", SetLastError = true)]
    public static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr monitor, byte code, out uint type, out uint current, out uint max);

    [DllImport("dxva2.dll", SetLastError = true)]
    public static extern bool SetVCPFeature(IntPtr monitor, byte code, uint value);

    [DllImport("dxva2.dll", SetLastError = true)]
    public static extern bool GetMonitorColorTemperature(IntPtr monitor, out uint temperature);

    [DllImport("dxva2.dll", SetLastError = true)]
    public static extern bool SetMonitorColorTemperature(IntPtr monitor, uint temperature);
}

/// <summary>A physical monitor exposed over DDC/CI (MCCS/VCP).</summary>
public sealed class MonitorDevice : INotifyPropertyChanged, IDisposable
{
    private readonly object _sync = new();
    private NativeMethods.PhysicalMonitor _physical;
    private bool _disposed;
    private string _summary = string.Empty;

    internal MonitorDevice(string deviceName, string description, bool isPrimary, NativeMethods.Rect bounds, NativeMethods.PhysicalMonitor physical)
    {
        DeviceName = deviceName;
        Description = description;
        IsPrimary = isPrimary;
        Bounds = bounds;
        _physical = physical;

        uint caps = 0;
        uint temps = 0;
        if (_physical.Handle != IntPtr.Zero)
        {
            try
            {
                if (!NativeMethods.GetMonitorCapabilities(_physical.Handle, out caps, out temps))
                {
                    caps = 0;
                    temps = 0;
                }
            }
            catch
            {
                caps = 0;
                temps = 0;
            }
        }

        Capabilities = caps;
        SupportedColorTemperatures = temps;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string DeviceName { get; }
    public string Description { get; }
    public bool IsPrimary { get; }
    internal NativeMethods.Rect Bounds { get; }
    public uint Capabilities { get; }
    public uint SupportedColorTemperatures { get; }
    public bool SupportsDdc => _physical.Handle != IntPtr.Zero;

    public string Name { get; set; } = "Display";

    public string Summary
    {
        get => _summary;
        set
        {
            if (_summary == value)
            {
                return;
            }

            _summary = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Summary)));
        }
    }

    public bool TryGetVcp(byte code, out uint current, out uint max)
    {
        lock (_sync)
        {
            current = 0;
            max = 0;
            return !_disposed
                && _physical.Handle != IntPtr.Zero
                && NativeMethods.GetVCPFeatureAndVCPFeatureReply(_physical.Handle, code, out _, out current, out max);
        }
    }

    public bool SetVcp(byte code, uint value)
    {
        lock (_sync)
        {
            return !_disposed
                && _physical.Handle != IntPtr.Zero
                && NativeMethods.SetVCPFeature(_physical.Handle, code, value);
        }
    }

    public bool TryGetColorTemperature(out uint temperature)
    {
        lock (_sync)
        {
            temperature = 0;
            return !_disposed
                && _physical.Handle != IntPtr.Zero
                && NativeMethods.GetMonitorColorTemperature(_physical.Handle, out temperature);
        }
    }

    public bool SetColorTemperature(uint temperature)
    {
        lock (_sync)
        {
            return !_disposed
                && _physical.Handle != IntPtr.Zero
                && NativeMethods.SetMonitorColorTemperature(_physical.Handle, temperature);
        }
    }

    public void RefreshSummary(DisplayMode? current)
    {
        current ??= DisplayModes.GetCurrent(DeviceName);
        string mode = current is null ? "Unknown mode" : $"{current.Width} × {current.Height} @ {current.Frequency} Hz";
        Summary = $"{Description} · {mode}{(SupportsDdc ? " · DDC/CI" : " · no DDC")}";
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_physical.Handle != IntPtr.Zero)
        {
            try
            {
                NativeMethods.DestroyPhysicalMonitors(1, new[] { _physical });
            }
            catch
            {
                // Ignore teardown failures; the process is exiting or the monitor was unplugged.
            }

            _physical.Handle = IntPtr.Zero;
        }
    }

    /// <summary>Enumerates every DDC/CI-capable physical monitor attached to the desktop.</summary>
    public static List<MonitorDevice> Enumerate()
    {
        var entries = new List<(IntPtr Handle, NativeMethods.MonitorInfoEx Info)>();
        try
        {
            NativeMethods.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr monitor, IntPtr hdc, ref NativeMethods.Rect rect, IntPtr data) =>
            {
                var info = new NativeMethods.MonitorInfoEx
                {
                    Size = Marshal.SizeOf<NativeMethods.MonitorInfoEx>(),
                    DeviceName = string.Empty
                };

                if (NativeMethods.GetMonitorInfo(monitor, ref info))
                {
                    entries.Add((monitor, info));
                }

                return true;
            }, IntPtr.Zero);
        }
        catch
        {
            return new List<MonitorDevice>();
        }

        var result = new List<MonitorDevice>();
        foreach (var (hMonitor, info) in entries
                     .OrderBy(entry => entry.Info.Monitor.Left)
                     .ThenBy(entry => entry.Info.Monitor.Top))
        {
            uint count;
            if (!NativeMethods.GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out count) || count == 0)
            {
                continue;
            }

            var physical = new NativeMethods.PhysicalMonitor[count];
            bool opened = false;
            for (int attempt = 0; attempt < 6; attempt++)
            {
                if (!NativeMethods.GetPhysicalMonitorsFromHMONITOR(hMonitor, count, physical))
                {
                    Thread.Sleep(120);
                    continue;
                }

                opened = physical.Any(item => item.Handle != IntPtr.Zero);
                if (opened)
                {
                    break;
                }

                // The first DDC/CI open after process start can return a NULL handle on some drivers.
                Thread.Sleep(150);
            }

            if (!opened)
            {
                DdcLog.Write($"No DDC handle for {info.DeviceName} after retries.");
                continue;
            }

            foreach (var pm in physical.Where(item => item.Handle != IntPtr.Zero))
            {
                result.Add(new MonitorDevice(
                    info.DeviceName,
                    string.IsNullOrWhiteSpace(pm.Description) ? "Generic PnP Monitor" : pm.Description,
                    (info.Flags & NativeMethods.MonitorInfoPrimary) != 0,
                    info.Monitor,
                    pm));
            }
        }

        for (int i = 0; i < result.Count; i++)
        {
            result[i].Name = result.Count == 1 ? "Display 1" : $"Display {i + 1}";
            result[i].RefreshSummary(null);
        }

        return result;
    }
}
