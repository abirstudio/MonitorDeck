using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using MonitorDeck.Native;

namespace MonitorDeck;

public partial class BrightnessFlyout : Window
{
    private readonly Func<MonitorDevice?> _monitorProvider;
    private readonly Action<uint> _applied;
    private readonly Action _openApp;
    private readonly Func<string?> _labelProvider;
    private readonly DispatcherTimer _writeTimer;

    private MonitorDevice? _monitor;
    private bool _loading;
    private int _loadVersion;
    private DateTime _lastHiddenUtc = DateTime.MinValue;
    private bool _hasFocus;

    public BrightnessFlyout(Func<MonitorDevice?> monitorProvider, Action<uint> applied, Action openApp, Func<string?> labelProvider)
    {
        InitializeComponent();

        _monitorProvider = monitorProvider;
        _applied = applied;
        _openApp = openApp;
        _labelProvider = labelProvider;

        _writeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(130) };
        _writeTimer.Tick += WriteTimer_Tick;

        Activated += (_, _) => _hasFocus = true;
    }

    public void Toggle()
    {
        if (IsVisible)
        {
            HideFlyout();
            return;
        }

        // The click that deactivates an open flyout also reaches the tray icon; ignore it.
        if ((DateTime.UtcNow - _lastHiddenUtc).TotalMilliseconds < 300)
        {
            return;
        }

        ShowNearTray();
    }

    private void ShowNearTray()
    {
        _monitor = _monitorProvider();

        _loading = true;
        Opacity = 0;
        BrightnessSlider.Maximum = 100;
        BrightnessSlider.Value = 0;
        BrightnessSlider.IsEnabled = _monitor?.SupportsDdc == true;
        ValueText.Text = "—";
        string? label = _labelProvider();
        MonitorLabel.Text = _monitor is null
            ? "No display"
            : string.IsNullOrWhiteSpace(label)
                ? $"{_monitor.Name} · {_monitor.Description}"
                : label;

        if (!IsVisible)
        {
            Show();
        }

        _hasFocus = false;
        UpdateLayout();
        PositionNearTray();
        Opacity = 1;
        Activate();

        _ = LoadBrightnessAsync();
    }

    private void PositionNearTray()
    {
        Rect work = SystemParameters.WorkArea;
        Left = Math.Max(work.Left + 8, work.Right - ActualWidth - 14);
        Top = Math.Max(work.Top + 8, work.Bottom - ActualHeight - 14);
    }

    private async Task LoadBrightnessAsync()
    {
        MonitorDevice? monitor = _monitor;
        int version = ++_loadVersion;

        if (monitor is null || !monitor.SupportsDdc)
        {
            _loading = false;
            ValueText.Text = "n/a";
            return;
        }

        var result = await Task.Run(() =>
        {
            return monitor.TryGetVcp(0x10, out uint current, out uint max)
                ? (ok: true, current, max)
                : (ok: false, current: 0u, max: 100u);
        });

        if (version != _loadVersion || !ReferenceEquals(monitor, _monitor))
        {
            return;
        }

        _loading = true;
        if (result.ok)
        {
            BrightnessSlider.Maximum = Math.Max(result.max, 1);
            BrightnessSlider.Value = Math.Min(result.current, BrightnessSlider.Maximum);
            BrightnessSlider.IsEnabled = true;
            ValueText.Text = result.current.ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            BrightnessSlider.IsEnabled = false;
            ValueText.Text = "n/a";
            MonitorLabel.Text = "DDC/CI unavailable";
        }

        _loading = false;
    }

    public void SyncExternalValue(byte code, uint value)
    {
        if (code != 0x10 || !IsVisible)
        {
            return;
        }

        _loading = true;
        BrightnessSlider.Value = Math.Min(value, BrightnessSlider.Maximum);
        ValueText.Text = value.ToString(CultureInfo.InvariantCulture);
        _loading = false;
    }

    private void Brightness_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loading || ValueText is null)
        {
            return;
        }

        ValueText.Text = ((int)Math.Round(e.NewValue)).ToString(CultureInfo.InvariantCulture);
        _writeTimer.Stop();
        _writeTimer.Start();
    }

    private async void WriteTimer_Tick(object? sender, EventArgs e)
    {
        _writeTimer.Stop();

        MonitorDevice? monitor = _monitor;
        if (monitor is null || !BrightnessSlider.IsEnabled)
        {
            return;
        }

        uint value = (uint)Math.Round(BrightnessSlider.Value);
        bool ok = await Task.Run(() => monitor.SetVcp(0x10, value));
        if (!ok)
        {
            ValueText.Text = "n/a";
            return;
        }

        _applied(value);
    }

    private void HideFlyout()
    {
        _writeTimer.Stop();
        _lastHiddenUtc = DateTime.UtcNow;
        Hide();
    }

    private async void Window_Deactivated(object? sender, EventArgs e)
    {
        if (!IsVisible)
        {
            return;
        }

        // The hidden-icons overflow closes right after the tray click and can
        // steal focus before the flyout ever gets it. Retry activation instead
        // of hiding in that case.
        if (!_hasFocus)
        {
            await Task.Delay(220);
            if (IsVisible)
            {
                Activate();
            }

            return;
        }

        _lastHiddenUtc = DateTime.UtcNow;
        _writeTimer.Stop();
        Hide();
    }

    private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            HideFlyout();
            e.Handled = true;
        }
    }

    private void OpenApp_Click(object sender, RoutedEventArgs e)
    {
        HideFlyout();
        _openApp();
    }

    private void Window_SourceInitialized(object? sender, EventArgs e)
    {
        IntPtr handle = new WindowInteropHelper(this).Handle;
        int preference = 2; // DWMWCP_ROUND
        DwmSetWindowAttribute(handle, 33, ref preference, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
