using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MonitorDeck.Native;

internal static class ProcessTuning
{
    [DllImport("psapi.dll")]
    private static extern bool EmptyWorkingSet(IntPtr process);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    /// <summary>Runs only when the window is hidden, so the UI stays perfectly responsive.</summary>
    public static void EnterBackground()
    {
        try
        {
            Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal;
        }
        catch
        {
            // Priority is best-effort.
        }

        try
        {
            GC.Collect(2, GCCollectionMode.Optimized, false, true);
            EmptyWorkingSet(GetCurrentProcess());
        }
        catch
        {
            // Working-set trimming is best-effort.
        }
    }

    public static void EnterForeground()
    {
        try
        {
            Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.Normal;
        }
        catch
        {
            // Priority is best-effort.
        }
    }
}
