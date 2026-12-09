using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using MonitorDeck.Native;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Drawing = System.Drawing;
using RadioButton = System.Windows.Controls.RadioButton;
using WinForms = System.Windows.Forms;
using MessageBox = System.Windows.MessageBox;

namespace MonitorDeck;

public partial class MainWindow : Window
{
    private const int WmHotkey = 0x0312;
    private const int HotkeyBrightnessUp = 0xA001;
    private const int HotkeyBrightnessDown = 0xA002;

    private readonly List<MonitorDevice> _monitors = new();
    private readonly ObservableCollection<VcpRow> _vcpRows = new();
    private readonly ObservableCollection<DisplayCardModel> _displayCards = new();
    private readonly Dictionary<byte, uint> _pending = new();
    private readonly HashSet<string> _restored = new();
    private readonly DispatcherTimer _debounce;
    private readonly DispatcherTimer _confirmTimer;
    private readonly DispatcherTimer _settingsSaveTimer;
    private readonly AppSettings _settings;
    private readonly bool _startedFromStartup;

    private MonitorDevice? _selected;
    private bool _loading;
    private bool _trayReady;
    private bool _balloonShown;
    private bool _navReady;
    private bool _syncingGaming;
    private bool _syncingSettings;
    private bool _suppressCardVolume;
    private int _cardVolumeVersion;
    private WinForms.NotifyIcon? _tray;
    private BrightnessFlyout? _brightnessFlyout;
    private HwndSource? _hwndSource;
    private IntPtr _hwnd;
    private int _loadGeneration;
    private string _currentPage = "Overview";

    private Task? _scanTask;
    private CancellationTokenSource? _scanCts;

    private SystemSnapshot? _system;
    private List<DisplayTopologyEntry> _topology = new();
    private GamingState _gaming = new();
    private PresetBackupDoc? _presetBackup;
    private DisplayMode? _currentMode;
    private uint? _currentInput;

    private DisplayMode? _previousMode;
    private DisplayMode? _pendingMode;
    private int _confirmSeconds;

    private static readonly Brush DdcOkBrush = new SolidColorBrush(Color.FromRgb(0x46, 0xC0, 0x7A));
    private static readonly Brush DdcIdleBrush = new SolidColorBrush(Color.FromRgb(0x6B, 0x76, 0x88));
    private static readonly Brush DdcWarnBrush = new SolidColorBrush(Color.FromRgb(0xF5, 0xB9, 0x55));

    private static readonly (string Label, uint Value)[] InputSources =
    {
        ("VGA / Analog", 1),
        ("DVI", 3),
        ("HDMI", 5),
        ("HDMI 2", 6),
        ("DisplayPort 1", 15),
        ("DisplayPort 2", 16),
        ("DisplayPort 3", 17),
        ("USB-C", 27)
    };

    private static readonly (string Label, uint Value)[] ColorTemperatures =
    {
        ("4000 K", 1),
        ("5000 K", 2),
        ("6500 K", 3),
        ("7500 K", 4),
        ("8200 K", 5),
        ("9300 K", 6),
        ("10 000 K", 7),
        ("11 500 K", 8)
    };

    public MainWindow()
    {
        _settings = AppSettings.Load();
        _startedFromStartup = Environment.GetCommandLineArgs()
            .Any(argument => argument.Equals("--startup", StringComparison.OrdinalIgnoreCase));

        InitializeComponent();

        VcpGrid.ItemsSource = _vcpRows;
        DisplaysList.ItemsSource = _displayCards;

        _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _debounce.Tick += Debounce_Tick;

        _confirmTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _confirmTimer.Tick += ConfirmTimer_Tick;

        _settingsSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(800) };
        _settingsSaveTimer.Tick += (_, _) =>
        {
            _settingsSaveTimer.Stop();
            SaveSettings();
        };

        if (_settings.RememberWindow)
        {
            RestoreWindowBounds();
        }

        Loaded += MainWindow_Loaded;
        SourceInitialized += MainWindow_SourceInitialized;
        Closing += MainWindow_Closing;
        StateChanged += MainWindow_StateChanged;

        if (_startedFromStartup && _settings.StartMinimized)
        {
            ShowInTaskbar = false;
            WindowState = WindowState.Minimized;
        }

        _navReady = true;
        string page = NormalizePage(_settings.LastPage);
        ShowPage(page);

        RadioButton? nav = FindNavButton(page);
        if (nav is not null)
        {
            _navReady = false;
            nav.IsChecked = true;
            _navReady = true;
        }
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        InitTray();
        UpdateStartupUi();

        if (_settings.RememberWindow && _settings.WindowMaximized && !_startedFromStartup)
        {
            WindowState = WindowState.Maximized;
        }

        _ = RefreshSystemAsync();
        await RefreshTopologyAsync();
        await ReloadMonitorsAsync();
        UpdateGamingUi();
        UpdateSavedSummary();

        if (_startedFromStartup && _settings.StartMinimized)
        {
            MinimizeToTray(false);
        }
    }

    private void MainWindow_SourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        TryEnableDarkTitleBar(_hwnd);

        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);

        RegisterHotKey(_hwnd, HotkeyBrightnessUp, 0x0003, 0x26);
        RegisterHotKey(_hwnd, HotkeyBrightnessDown, 0x0003, 0x28);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey)
        {
            int id = wParam.ToInt32();
            if (id == HotkeyBrightnessUp)
            {
                AdjustBrightness(5);
                handled = true;
            }
            else if (id == HotkeyBrightnessDown)
            {
                AdjustBrightness(-5);
                handled = true;
            }
        }

        return IntPtr.Zero;
    }

    // ------------------------------------------------------------------
    // Navigation and window plumbing
    // ------------------------------------------------------------------

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (!_navReady || sender is not RadioButton { Tag: string page })
        {
            return;
        }

        ShowPage(page);
    }

    private void ShowPage(string page)
    {
        if (OverviewPage is null)
        {
            return;
        }

        _currentPage = page;

        OverviewPage.Visibility = page == "Overview" ? Visibility.Visible : Visibility.Collapsed;
        GamingPage.Visibility = page == "Gaming" ? Visibility.Visible : Visibility.Collapsed;
        AdvancedPage.Visibility = page == "Advanced" ? Visibility.Visible : Visibility.Collapsed;
        SystemPage.Visibility = page == "System" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = page == "Settings" ? Visibility.Visible : Visibility.Collapsed;

        (PageTitle.Text, PageSubtitle.Text) = page switch
        {
            "Gaming" => ("Gaming", "Sync, frame pacing and one-click tuning."),
            "Advanced" => ("Advanced", "Every hardware control your panel reports."),
            "System" => ("System", "Monitor identity, audio and read-only driver checks."),
            "Settings" => ("Settings", "Startup, memory and privacy."),
            _ => ("Overview", "Your display at a glance.")
        };

        if (page == "Advanced")
        {
            EnsureScan();
        }
        else if (page == "Gaming")
        {
            UpdateGamingUi();
        }
        else if (page == "System")
        {
            UpdateDisplayCards();
        }
        else if (page == "Settings")
        {
            UpdateStartupUi();
        }

        QueueSettingsSave();
    }

    private void NavigateTo(string page)
    {
        ShowPage(page);
        RadioButton? nav = FindNavButton(page);
        if (nav is not null && nav.IsChecked != true)
        {
            nav.IsChecked = true;
        }
    }

    private RadioButton? FindNavButton(string page) => page switch
    {
        "Overview" => NavOverview,
        "Gaming" => NavGaming,
        "Advanced" => NavAdvanced,
        "System" => NavSystem,
        "Settings" => NavSettings,
        _ => NavOverview
    };

    private static string NormalizePage(string? page) =>
        page is "Overview" or "Gaming" or "Advanced" or "System" or "Settings"
            ? page
            : "Overview";

    private void GoGaming_Click(object sender, RoutedEventArgs e) => NavigateTo("Gaming");

    private void GoAdvanced_Click(object sender, RoutedEventArgs e) => NavigateTo("Advanced");

    private void RestoreWindowBounds()
    {
        if (_settings.WindowWidth is not double width ||
            _settings.WindowHeight is not double height ||
            width < MinWidth ||
            height < MinHeight)
        {
            return;
        }

        Width = width;
        Height = height;

        if (_settings.WindowLeft is double left &&
            _settings.WindowTop is double top &&
            left + width > SystemParameters.VirtualScreenLeft + 40 &&
            top + height > SystemParameters.VirtualScreenTop + 40 &&
            left < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 40 &&
            top < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 40)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = left;
            Top = top;
        }
    }

    private void QueueSettingsSave()
    {
        if (!IsLoaded)
        {
            return;
        }

        _settingsSaveTimer.Stop();
        _settingsSaveTimer.Start();
    }

    private void SaveSettings()
    {
        if (!IsLoaded)
        {
            return;
        }

        if (_settings.RememberWindow)
        {
            Rect bounds = WindowState == WindowState.Normal
                ? new Rect(Left, Top, Width, Height)
                : RestoreBounds;

            if (!bounds.IsEmpty && bounds.Width >= MinWidth && bounds.Height >= MinHeight)
            {
                _settings.WindowLeft = bounds.Left;
                _settings.WindowTop = bounds.Top;
                _settings.WindowWidth = bounds.Width;
                _settings.WindowHeight = bounds.Height;
            }

            _settings.WindowMaximized = WindowState == WindowState.Maximized;
        }

        _settings.LastPage = _currentPage;

        if (_selected is not null)
        {
            _settings.LastMonitor = MonitorKey(_selected);
        }

        _settings.Save();
    }

    private void MinimizeToTray(bool showBalloon)
    {
        _scanCts?.Cancel();
        _brightnessFlyout?.Hide();
        ShowInTaskbar = false;
        Hide();
        ProcessTuning.EnterBackground();

        if (showBalloon && _tray is not null && !_balloonShown)
        {
            _balloonShown = true;
            _tray.BalloonTipTitle = "MonitorDeck is still running";
            _tray.BalloonTipText = "Left-click the tray icon for the brightness slider.";
            _tray.ShowBalloonTip(2000);
        }
    }

    private void RestoreFromTray()
    {
        _brightnessFlyout?.Hide();
        ShowInTaskbar = true;
        Show();
        WindowState = WindowState.Normal;
        Activate();
        ProcessTuning.EnterForeground();
    }

    private void MainWindow_StateChanged(object? sender, EventArgs e)
    {
        if (WindowState != WindowState.Minimized || _tray is null)
        {
            return;
        }

        MinimizeToTray(true);
    }

    // ------------------------------------------------------------------
    // Displays and monitor state
    // ------------------------------------------------------------------

    private async Task ReloadMonitorsAsync()
    {
        await StopScanAsync();
        _debounce.Stop();
        _pending.Clear();
        _restored.Clear();
        _vcpRows.Clear();

        foreach (MonitorDevice monitor in _monitors)
        {
            monitor.Dispose();
        }

        _monitors.Clear();
        _selected = null;
        _currentMode = null;
        _currentInput = null;
        _loadGeneration++;
        SetDdcIndicator(false);
        SetStatus("Detecting displays…");

        List<MonitorDevice> found = await Task.Run(MonitorDevice.Enumerate);
        _monitors.AddRange(found);

        MonitorCombo.ItemsSource = null;
        MonitorCombo.ItemsSource = _monitors;
        MonitorCombo.Visibility = found.Count > 1 ? Visibility.Visible : Visibility.Collapsed;

        if (found.Count == 0)
        {
            ResetControls();
            SetStatus("No DDC/CI display detected. Check the cable and enable DDC/CI in the monitor menu.");
            return;
        }

        int savedIndex = found.FindIndex(monitor =>
            string.Equals(MonitorKey(monitor), _settings.LastMonitor, StringComparison.OrdinalIgnoreCase));
        MonitorCombo.SelectedIndex = savedIndex >= 0 ? savedIndex : 0;
    }

    private async void MonitorCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MonitorCombo.SelectedItem is not MonitorDevice monitor)
        {
            return;
        }

        if (ReferenceEquals(monitor, _selected) && _currentMode is not null)
        {
            return;
        }

        _selected = monitor;
        SetDdcIndicator(monitor.SupportsDdc);
        await LoadMonitorAsync(monitor);
    }

    private async Task LoadMonitorAsync(MonitorDevice monitor)
    {
        int generation = ++_loadGeneration;
        await StopScanAsync();
        _loading = true;
        _debounce.Stop();
        _pending.Clear();
        _vcpRows.Clear();
        SetStatus($"Reading {monitor.Name}…");

        Snapshot snapshot;
        try
        {
            snapshot = await Task.Run(() => Capture(monitor));
        }
        catch (Exception ex)
        {
            _loading = false;
            SetStatus($"Could not read monitor: {ex.Message}");
            return;
        }

        if (generation != _loadGeneration)
        {
            return;
        }

        await RestorePictureIfNeededAsync(monitor, snapshot);

        if (generation != _loadGeneration)
        {
            return;
        }

        ApplySlider(BrightnessSlider, BrightnessValue, snapshot.Brightness);
        ApplySlider(ContrastSlider, ContrastValue, snapshot.Contrast);
        ApplySlider(SharpnessSlider, SharpnessValue, snapshot.Sharpness);
        ApplySlider(VolumeSlider, VolumeValue, snapshot.Volume);

        PopulateInput(snapshot.Input);
        PopulateColorTemperature(snapshot.ColorTemperature, monitor.SupportsDdc);
        PopulateModes(snapshot.Modes, snapshot.CurrentMode);

        _currentMode = snapshot.CurrentMode;
        _currentInput = snapshot.Input.Ok ? snapshot.Input.Value : null;
        _loading = false;

        monitor.RefreshSummary(snapshot.CurrentMode);
        _settings.LastMonitor = MonitorKey(monitor);
        QueueSettingsSave();

        UpdateSystemUi();
        UpdateMonitorDetailsUi();
        UpdateDisplayCards();
        UpdateGamingUi();
        UpdateSavedSummary();
        SetDdcIndicator(monitor.SupportsDdc);

        SetStatus($"{monitor.Name} · {snapshot.CurrentMode?.ToString() ?? "unknown mode"} · {(monitor.SupportsDdc ? "DDC/CI online" : "no DDC/CI")}");

        if (_currentPage == "Advanced")
        {
            StartScan(false);
        }
    }

    private async Task RestorePictureIfNeededAsync(MonitorDevice monitor, Snapshot snapshot)
    {
        string key = MonitorKey(monitor);
        if (!_settings.RestorePicture || _restored.Contains(key))
        {
            return;
        }

        _restored.Add(key);
        SavedPicture? saved = _settings.GetPicture(key);
        if (saved is null)
        {
            return;
        }

        snapshot.Brightness = await RestoreVcpAsync(monitor, 0x10, saved.Brightness, snapshot.Brightness);
        snapshot.Contrast = await RestoreVcpAsync(monitor, 0x12, saved.Contrast, snapshot.Contrast);
        snapshot.Sharpness = await RestoreVcpAsync(monitor, 0x87, saved.Sharpness, snapshot.Sharpness);
        snapshot.Volume = await RestoreVcpAsync(monitor, 0x62, saved.Volume, snapshot.Volume);

        if (saved.ColorTemperature is uint temperature &&
            temperature is >= 1 and <= 9 &&
            monitor.SupportedColorTemperatures != 0 &&
            await Task.Run(() => monitor.SetColorTemperature(temperature)))
        {
            snapshot.ColorTemperature = temperature;
        }
    }

    private static async Task<Vcp> RestoreVcpAsync(MonitorDevice monitor, byte code, uint? saved, Vcp current)
    {
        if (saved is not uint value || !current.Ok || current.Max == 0)
        {
            return current;
        }

        uint clamped = Math.Min(value, current.Max);
        bool ok = await Task.Run(() => monitor.SetVcp(code, clamped));
        return ok ? new Vcp(true, clamped, current.Max) : current;
    }

    private void ResetControls()
    {
        _loading = true;
        ApplySlider(BrightnessSlider, BrightnessValue, new Vcp(false, 0, 100));
        ApplySlider(ContrastSlider, ContrastValue, new Vcp(false, 0, 100));
        ApplySlider(SharpnessSlider, SharpnessValue, new Vcp(false, 0, 100));
        ApplySlider(VolumeSlider, VolumeValue, new Vcp(false, 0, 100));
        InputCombo.ItemsSource = null;
        ColorTempCombo.ItemsSource = null;
        ResolutionCombo.ItemsSource = null;
        RefreshCombo.ItemsSource = null;
        ApplyButton.IsEnabled = false;
        ModeHint.Text = "Current mode: —";
        _currentMode = null;
        _currentInput = null;
        _loading = false;

        UpdateSystemUi();
        UpdateMonitorDetailsUi();
        UpdateDisplayCards();
        UpdateGamingUi();
        UpdateSavedSummary();
    }

    private static Snapshot Capture(MonitorDevice monitor)
    {
        var snapshot = new Snapshot
        {
            Brightness = ReadVcp(monitor, 0x10),
            Contrast = ReadVcp(monitor, 0x12),
            Sharpness = ReadVcp(monitor, 0x87),
            Volume = ReadVcp(monitor, 0x62),
            Input = ReadVcp(monitor, 0x60)
        };

        snapshot.ColorTemperature = monitor.TryGetColorTemperature(out uint temperature) && temperature is >= 1 and <= 8
            ? temperature
            : null;
        snapshot.Modes = DisplayModes.GetModes(monitor.DeviceName);
        snapshot.CurrentMode = DisplayModes.GetCurrent(monitor.DeviceName);
        return snapshot;
    }

    private static Vcp ReadVcp(MonitorDevice monitor, byte code)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (monitor.TryGetVcp(code, out uint current, out uint max))
            {
                return new Vcp(true, current, max);
            }

            Thread.Sleep(60);
        }

        return new Vcp(false, 0, 100);
    }

    private static void ApplySlider(Slider slider, TextBlock label, Vcp value)
    {
        slider.IsEnabled = value.Ok;
        slider.Maximum = value.Max > 0 ? value.Max : 100;
        slider.Value = Math.Min(value.Value, (uint)slider.Maximum);
        label.Text = value.Ok ? value.Value.ToString(CultureInfo.InvariantCulture) : "n/a";
    }

    private void PopulateInput(Vcp input)
    {
        var items = InputSources.Select(item => new ComboItem(item.Label, item.Value)).ToList();
        if (input.Ok && items.All(item => item.Value != input.Value))
        {
            items.Add(new ComboItem(VcpControls.InputLabel(input.Value), input.Value));
        }

        InputCombo.ItemsSource = items;
        InputCombo.IsEnabled = input.Ok;
        if (input.Ok)
        {
            InputCombo.SelectedValue = input.Value;
        }
        else
        {
            InputCombo.SelectedItem = null;
        }
    }

    private void PopulateColorTemperature(uint? current, bool ddcAvailable)
    {
        var items = new List<ComboItem> { new("Auto / not reported", 0) };
        items.AddRange(ColorTemperatures.Select(item => new ComboItem(item.Label, item.Value)));

        ColorTempCombo.ItemsSource = items;
        ColorTempCombo.IsEnabled = ddcAvailable;
        ColorTempCombo.SelectedValue = current ?? 0u;
        if (ColorTempCombo.SelectedIndex < 0)
        {
            ColorTempCombo.SelectedIndex = 0;
        }
    }

    private void PopulateModes(List<DisplayMode> modes, DisplayMode? current)
    {
        var groups = modes
            .GroupBy(mode => (mode.Width, mode.Height))
            .OrderByDescending(group => (long)group.Key.Width * group.Key.Height)
            .ThenBy(group => group.Key.Width)
            .Select(group => new ResolutionOption(
                group.Key.Width,
                group.Key.Height,
                group.Select(mode => mode.Frequency).Distinct().OrderByDescending(frequency => frequency).ToList()))
            .ToList();

        ResolutionCombo.ItemsSource = groups;

        ResolutionOption? selected = groups.FirstOrDefault(group => current is not null && group.Width == current.Width && group.Height == current.Height)
                                     ?? groups.FirstOrDefault();

        ResolutionCombo.SelectedItem = selected;

        if (selected is not null)
        {
            RefreshCombo.ItemsSource = selected.Frequencies;
            RefreshCombo.SelectedItem = current is not null && selected.Frequencies.Contains(current.Frequency)
                ? current.Frequency
                : selected.Frequencies.FirstOrDefault();
        }

        ApplyButton.IsEnabled = groups.Count > 0;
        ModeHint.Text = current is null
            ? "Current mode: —"
            : $"Current mode: {current.Width} × {current.Height} @ {current.Frequency} Hz";
    }

    private void Resolution_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        if (ResolutionCombo.SelectedItem is ResolutionOption option)
        {
            RefreshCombo.ItemsSource = option.Frequencies;
            RefreshCombo.SelectedItem = option.Frequencies.FirstOrDefault();
        }
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null || ResolutionCombo.SelectedItem is not ResolutionOption option)
        {
            return;
        }

        int frequency = RefreshCombo.SelectedItem is int selectedFrequency && selectedFrequency > 0
            ? selectedFrequency
            : option.Frequencies.FirstOrDefault();

        if (frequency <= 0)
        {
            return;
        }

        var target = new DisplayMode(option.Width, option.Height, frequency);
        DisplayMode? previous = DisplayModes.GetCurrent(_selected.DeviceName);

        if (previous is not null && previous.Width == target.Width && previous.Height == target.Height && previous.Frequency == target.Frequency)
        {
            SetStatus("That display mode is already active.");
            return;
        }

        ApplyButton.IsEnabled = false;
        SetStatus("Applying display mode…");

        MonitorDevice monitor = _selected;
        int result = await Task.Run(() => DisplayModes.Apply(monitor.DeviceName, target));
        ApplyButton.IsEnabled = true;

        if (result != 0)
        {
            SetStatus($"Mode rejected: {DisplayModes.DescribeResult(result)}");
            MessageBox.Show(
                this,
                $"Windows rejected this display mode.\n\n{DisplayModes.DescribeResult(result)}",
                "MonitorDeck",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        _currentMode = target;
        UpdateQuickInfo();
        UpdateMonitorDetailsUi();
        BeginConfirm(target, previous);
    }

    private void BeginConfirm(DisplayMode target, DisplayMode? previous)
    {
        _previousMode = previous;
        _pendingMode = target;
        _confirmSeconds = 15;
        UpdateConfirmText();
        ConfirmOverlay.Visibility = Visibility.Visible;
        _confirmTimer.Start();
        SetStatus("Confirm the new display mode.");
    }

    private void UpdateConfirmText()
    {
        ConfirmText.Text = $"{_pendingMode}\n\nWindows will revert to the previous mode in {_confirmSeconds} seconds unless you keep it.";
    }

    private async void ConfirmTimer_Tick(object? sender, EventArgs e)
    {
        _confirmSeconds--;
        if (_confirmSeconds <= 0)
        {
            await RevertAsync();
            return;
        }

        UpdateConfirmText();
    }

    private async void Revert_Click(object sender, RoutedEventArgs e)
    {
        await RevertAsync();
    }

    private async Task RevertAsync()
    {
        _confirmTimer.Stop();
        ConfirmOverlay.Visibility = Visibility.Collapsed;

        if (_selected is MonitorDevice monitor && _previousMode is DisplayMode previous)
        {
            SetStatus("Reverting display mode…");
            await Task.Run(() => DisplayModes.Apply(monitor.DeviceName, previous));
            _currentMode = previous;
            monitor.RefreshSummary(previous);
            PopulateModes(DisplayModes.GetModes(monitor.DeviceName), previous);
            UpdateQuickInfo();
            UpdateMonitorDetailsUi();
            SetStatus($"Reverted to {previous}");
        }
    }

    private void Keep_Click(object sender, RoutedEventArgs e)
    {
        _confirmTimer.Stop();
        ConfirmOverlay.Visibility = Visibility.Collapsed;

        if (_selected is MonitorDevice monitor && _pendingMode is DisplayMode mode)
        {
            _currentMode = mode;
            monitor.RefreshSummary(mode);
            PopulateModes(DisplayModes.GetModes(monitor.DeviceName), mode);
            UpdateQuickInfo();
            UpdateMonitorDetailsUi();
            SetStatus($"Display mode set to {mode}");
        }
    }

    // ------------------------------------------------------------------
    // Picture controls
    // ------------------------------------------------------------------

    private void Brightness_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (BrightnessValue is null)
        {
            return;
        }

        uint value = (uint)Math.Round(e.NewValue);
        BrightnessValue.Text = value.ToString(CultureInfo.InvariantCulture);
        if (!_loading && _selected is not null)
        {
            QueueVcp(0x10, value);
        }
    }

    private void Contrast_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ContrastValue is null)
        {
            return;
        }

        uint value = (uint)Math.Round(e.NewValue);
        ContrastValue.Text = value.ToString(CultureInfo.InvariantCulture);
        if (!_loading && _selected is not null)
        {
            QueueVcp(0x12, value);
        }
    }

    private void Sharpness_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (SharpnessValue is null)
        {
            return;
        }

        uint value = (uint)Math.Round(e.NewValue);
        SharpnessValue.Text = value.ToString(CultureInfo.InvariantCulture);
        if (!_loading && _selected is not null)
        {
            QueueVcp(0x87, value);
        }
    }

    private void Volume_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (VolumeValue is null)
        {
            return;
        }

        uint value = (uint)Math.Round(e.NewValue);
        VolumeValue.Text = value.ToString(CultureInfo.InvariantCulture);
        if (!_loading && _selected is not null)
        {
            QueueVcp(0x62, value);
        }
    }

    private void QueueVcp(byte code, uint value)
    {
        if (_selected is null)
        {
            return;
        }

        _pending[code] = value;
        _debounce.Stop();
        _debounce.Start();
    }

    private async void Debounce_Tick(object? sender, EventArgs e)
    {
        _debounce.Stop();
        await FlushAsync();
    }

    private async Task FlushAsync()
    {
        if (_selected is not MonitorDevice monitor || _pending.Count == 0)
        {
            return;
        }

        var batch = _pending.ToArray();
        _pending.Clear();
        bool failed = false;
        string? last = null;

        foreach (var (code, value) in batch)
        {
            bool ok = await Task.Run(() => monitor.SetVcp(code, value));
            if (!ok)
            {
                failed = true;
                continue;
            }

            SavePictureValue(code, value, monitor);
            last = $"{VcpControls.NameFor(code)} {value}";

            if (code == 0x60)
            {
                _currentInput = value;
                UpdateQuickInfo();
            }
            else if (code == 0x62)
            {
                UpdateCardVolume(monitor, value);
            }
        }

        if (failed)
        {
            SetStatus("A hardware write failed. The panel may not support that control.");
        }
        else if (last is not null)
        {
            SetStatus($"{last} saved.");
        }
    }

    private void Input_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || _selected is null)
        {
            return;
        }

        if (InputCombo.SelectedValue is uint value)
        {
            QueueVcp(0x60, value);
        }
    }

    private async void ColorTemp_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || _selected is null)
        {
            return;
        }

        if (ColorTempCombo.SelectedValue is not uint temperature || temperature == 0)
        {
            return;
        }

        MonitorDevice monitor = _selected;
        bool ok = await Task.Run(() => monitor.SetColorTemperature(temperature));
        if (ok)
        {
            SavePictureValue(0x0C, temperature, monitor);
            UpdateSavedSummary();
        }

        SetStatus(ok
            ? $"Color temperature set to {VcpControls.TemperatureLabel(temperature)}"
            : "Color temperature change was rejected by the panel.");
    }

    private async void PowerOff_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null)
        {
            return;
        }

        MessageBoxResult result = MessageBox.Show(
            this,
            "Turn off this monitor now?\n\nSome monitors only come back with their physical power button.",
            "MonitorDeck",
            MessageBoxButton.OKCancel,
            MessageBoxImage.Warning);

        if (result != MessageBoxResult.OK)
        {
            return;
        }

        MonitorDevice monitor = _selected;
        bool ok = await Task.Run(() => monitor.SetVcp(0xD6, 4));
        if (ok)
        {
            VcpRow? row = _vcpRows.FirstOrDefault(item => item.Code == 0xD6);
            if (row is not null)
            {
                row.Current = 4;
            }
        }

        SetStatus(ok ? "Monitor power-off command sent." : "Power command was rejected.");
    }

    private void SyncQuickControls(byte code, uint value, bool updateRow)
    {
        bool wasLoading = _loading;
        _loading = true;
        switch (code)
        {
            case 0x10:
                BrightnessSlider.Value = Math.Min(value, BrightnessSlider.Maximum);
                BrightnessValue.Text = value.ToString(CultureInfo.InvariantCulture);
                break;
            case 0x12:
                ContrastSlider.Value = Math.Min(value, ContrastSlider.Maximum);
                ContrastValue.Text = value.ToString(CultureInfo.InvariantCulture);
                break;
            case 0x87:
                SharpnessSlider.Value = Math.Min(value, SharpnessSlider.Maximum);
                SharpnessValue.Text = value.ToString(CultureInfo.InvariantCulture);
                break;
            case 0x62:
                VolumeSlider.Value = Math.Min(value, VolumeSlider.Maximum);
                VolumeValue.Text = value.ToString(CultureInfo.InvariantCulture);
                if (_selected is not null)
                {
                    UpdateCardVolume(_selected, value);
                }
                break;
            case 0x60:
                _currentInput = value;
                if (InputCombo.ItemsSource is IEnumerable<ComboItem> inputs && inputs.Any(item => item.Value == value))
                {
                    InputCombo.SelectedValue = value;
                }
                break;
        }

        _loading = wasLoading;

        if (updateRow)
        {
            VcpRow? row = _vcpRows.FirstOrDefault(item => item.Code == code);
            if (row is not null)
            {
                row.Current = value;
            }
        }

        if (code == 0x60)
        {
            UpdateQuickInfo();
        }

        _brightnessFlyout?.SyncExternalValue(code, value);
    }

    private async void AdjustBrightness(int delta)
    {
        if (_selected is not MonitorDevice monitor)
        {
            return;
        }

        uint? updated = await Task.Run<uint?>(() =>
        {
            if (!monitor.TryGetVcp(0x10, out uint current, out uint max))
            {
                return null;
            }

            int next = Math.Clamp((int)current + delta, 0, (int)max);
            return monitor.SetVcp(0x10, (uint)next) ? (uint?)next : null;
        });

        if (updated is uint value)
        {
            SyncQuickControls(0x10, value, true);
            SavePictureValue(0x10, value, monitor);
            SetStatus($"Brightness {value}");
        }
        else
        {
            SetStatus("Brightness change failed.");
        }
    }

    private void MonitorVolume_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_suppressCardVolume || sender is not Slider { Tag: string deviceName } slider)
        {
            return;
        }

        uint value = (uint)Math.Round(e.NewValue);
        DisplayCardModel? card = _displayCards.FirstOrDefault(item =>
            string.Equals(item.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase));
        card?.SetUserVolume(value);

        MonitorDevice? monitor = _monitors.FirstOrDefault(item =>
            string.Equals(item.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase));
        if (monitor is null)
        {
            return;
        }

        if (ReferenceEquals(monitor, _selected))
        {
            QueueVcp(0x62, value);
        }
        else
        {
            _ = WriteMonitorVolumeAsync(monitor, value);
        }
    }

    private async Task WriteMonitorVolumeAsync(MonitorDevice monitor, uint value)
    {
        bool ok = await Task.Run(() => monitor.SetVcp(0x62, value));
        if (!ok)
        {
            SetStatus($"Volume write failed on {monitor.Name}.");
            return;
        }

        SavePictureValue(0x62, value, monitor);
        UpdateCardVolume(monitor, value);
        SetStatus($"Volume {value} · {monitor.Name}");
    }

    // ------------------------------------------------------------------
    // Settings persistence
    // ------------------------------------------------------------------

    private string MonitorKey(MonitorDevice monitor)
    {
        DisplayTopologyEntry? entry = _topology.FirstOrDefault(item =>
            string.Equals(item.DeviceName, monitor.DeviceName, StringComparison.OrdinalIgnoreCase));

        if (entry?.Edid is not null)
        {
            return entry.Edid.Identity;
        }

        return string.IsNullOrWhiteSpace(monitor.Description) ? monitor.DeviceName : monitor.Description;
    }

    private void SavePictureValue(byte code, uint value, MonitorDevice? monitor = null)
    {
        monitor ??= _selected;
        if (monitor is null)
        {
            return;
        }

        if (code is not (0x10 or 0x12 or 0x87 or 0x62 or 0x0C))
        {
            return;
        }

        SavedPicture picture = _settings.EnsurePicture(MonitorKey(monitor));
        switch (code)
        {
            case 0x10:
                picture.Brightness = value;
                break;
            case 0x12:
                picture.Contrast = value;
                break;
            case 0x87:
                picture.Sharpness = value;
                break;
            case 0x62:
                picture.Volume = value;
                break;
            case 0x0C:
                picture.ColorTemperature = value;
                break;
        }

        picture.SavedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        QueueSettingsSave();

        if (ReferenceEquals(monitor, _selected))
        {
            UpdateSavedSummary();
        }
    }

    private void UpdateSavedSummary()
    {
        if (SavedSummary is null)
        {
            return;
        }

        if (_selected is null)
        {
            SavedSummary.Text = "No display selected.";
            return;
        }

        SavedPicture? picture = _settings.GetPicture(MonitorKey(_selected));
        if (picture is null)
        {
            SavedSummary.Text = "No picture saved for this display yet. Changes are remembered automatically.";
            return;
        }

        var parts = new List<string>();
        if (picture.Brightness is uint brightness)
        {
            parts.Add($"brightness {brightness}");
        }

        if (picture.Contrast is uint contrast)
        {
            parts.Add($"contrast {contrast}");
        }

        if (picture.Sharpness is uint sharpness)
        {
            parts.Add($"sharpness {sharpness}");
        }

        if (picture.Volume is uint volume)
        {
            parts.Add($"volume {volume}");
        }

        if (picture.ColorTemperature is uint temperature)
        {
            parts.Add(VcpControls.TemperatureLabel(temperature));
        }

        string when = string.IsNullOrWhiteSpace(picture.SavedAt) ? "last session" : picture.SavedAt;
        SavedSummary.Text = parts.Count == 0
            ? $"Saved {when}: no picture values."
            : $"Saved {when}: {string.Join(" · ", parts)}.";
    }

    private async void ReapplyPicture_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null)
        {
            return;
        }

        SavedPicture? saved = _settings.GetPicture(MonitorKey(_selected));
        if (saved is null)
        {
            SetStatus("No saved picture for this display yet.");
            return;
        }

        MonitorDevice monitor = _selected;
        var applied = new List<string>();

        if (saved.Brightness is uint brightness && await WriteControlAsync(monitor, 0x10, BrightnessSlider, brightness))
        {
            applied.Add($"brightness {brightness}");
        }

        if (saved.Contrast is uint contrast && await WriteControlAsync(monitor, 0x12, ContrastSlider, contrast))
        {
            applied.Add($"contrast {contrast}");
        }

        if (saved.Sharpness is uint sharpness && await WriteControlAsync(monitor, 0x87, SharpnessSlider, sharpness))
        {
            applied.Add($"sharpness {sharpness}");
        }

        if (saved.Volume is uint volume && await WriteControlAsync(monitor, 0x62, VolumeSlider, volume))
        {
            applied.Add($"volume {volume}");
        }

        if (saved.ColorTemperature is uint temperature &&
            temperature is >= 1 and <= 9 &&
            await WriteColorTemperatureAsync(monitor, temperature))
        {
            applied.Add(VcpControls.TemperatureLabel(temperature));
        }

        SetStatus(applied.Count > 0
            ? $"Reapplied: {string.Join(" · ", applied)}"
            : "Nothing could be reapplied on this display.");
    }

    private async Task<bool> WriteControlAsync(MonitorDevice monitor, byte code, Slider slider, uint value)
    {
        if (!slider.IsEnabled)
        {
            return false;
        }

        uint maximum = (uint)Math.Max(1, Math.Round(slider.Maximum));
        uint clamped = Math.Min(value, maximum);
        bool ok = await Task.Run(() => monitor.SetVcp(code, clamped));
        if (ok)
        {
            SyncQuickControls(code, clamped, true);
            SavePictureValue(code, clamped, monitor);
        }

        return ok;
    }

    private async Task<bool> WriteColorTemperatureAsync(MonitorDevice monitor, uint temperature)
    {
        if (!ColorTempCombo.IsEnabled)
        {
            return false;
        }

        bool ok = await Task.Run(() => monitor.SetColorTemperature(temperature));
        if (ok)
        {
            _loading = true;
            ColorTempCombo.SelectedValue = temperature;
            _loading = false;
            SavePictureValue(0x0C, temperature, monitor);
        }

        return ok;
    }

    private void ForgetPicture_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null)
        {
            return;
        }

        if (_settings.Pictures.Remove(MonitorKey(_selected)))
        {
            QueueSettingsSave();
            UpdateSavedSummary();
            SetStatus("Saved picture forgotten for this display.");
        }
        else
        {
            SetStatus("Nothing saved to forget.");
        }
    }

    private void OpenDataFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(AppSettings.FolderPath);
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{AppSettings.FolderPath}\"",
                UseShellExecute = true
            });
        }
        catch
        {
            SetStatus("Could not open the settings folder.");
        }
    }

    // ------------------------------------------------------------------
    // Startup and settings toggles
    // ------------------------------------------------------------------

    private void UpdateStartupUi()
    {
        if (StartWithWindowsSwitch is null)
        {
            return;
        }

        _syncingSettings = true;
        StartWithWindowsSwitch.IsChecked = StartupManager.IsEnabled();
        StartMinimizedSwitch.IsChecked = _settings.StartMinimized;
        RestorePictureSwitch.IsChecked = _settings.RestorePicture;
        RememberWindowSwitch.IsChecked = _settings.RememberWindow;
        _syncingSettings = false;

        StartupHint.Text = StartupManager.IsEnabled()
            ? "Runs at login for this Windows user."
            : "Adds MonitorDeck to your login startup.";

        AppVersionText.Text = $"v{Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "1.0.0"}";
    }

    private void StartWithWindows_Toggled(object sender, RoutedEventArgs e)
    {
        if (_syncingSettings)
        {
            return;
        }

        bool wanted = StartWithWindowsSwitch.IsChecked == true;
        if (!StartupManager.SetEnabled(wanted))
        {
            _syncingSettings = true;
            StartWithWindowsSwitch.IsChecked = !wanted;
            _syncingSettings = false;
            SetStatus("Could not change the Windows startup entry.");
            return;
        }

        StartupHint.Text = wanted
            ? "Runs at login for this Windows user."
            : "Adds MonitorDeck to your login startup.";
        SetStatus(wanted ? "MonitorDeck will start with Windows." : "Windows startup entry removed.");
    }

    private void StartMinimized_Toggled(object sender, RoutedEventArgs e)
    {
        if (_syncingSettings)
        {
            return;
        }

        _settings.StartMinimized = StartMinimizedSwitch.IsChecked == true;
        QueueSettingsSave();
    }

    private void RestorePicture_Toggled(object sender, RoutedEventArgs e)
    {
        if (_syncingSettings)
        {
            return;
        }

        _settings.RestorePicture = RestorePictureSwitch.IsChecked == true;
        QueueSettingsSave();
        SetStatus(_settings.RestorePicture
            ? "Saved picture will be restored on launch."
            : "Saved picture will not be restored automatically.");
    }

    private void RememberWindow_Toggled(object sender, RoutedEventArgs e)
    {
        if (_syncingSettings)
        {
            return;
        }

        _settings.RememberWindow = RememberWindowSwitch.IsChecked == true;
        QueueSettingsSave();
    }

    // ------------------------------------------------------------------
    // Gaming controls
    // ------------------------------------------------------------------

    private void Vrr_Toggled(object sender, RoutedEventArgs e)
    {
        if (_syncingGaming)
        {
            return;
        }

        bool enabled = VrrSwitch.IsChecked == true;
        if (!GamingSettings.SetVrr(enabled))
        {
            _syncingGaming = true;
            VrrSwitch.IsChecked = !enabled;
            _syncingGaming = false;
            GamingStatus.Text = "Windows rejected the variable refresh setting.";
            return;
        }

        GamingStatus.Text = enabled
            ? "Variable refresh rate is on. Sign out if a game does not see it."
            : "Variable refresh rate is off.";
        SetStatus(GamingStatus.Text);
    }

    private void GameMode_Toggled(object sender, RoutedEventArgs e)
    {
        if (_syncingGaming)
        {
            return;
        }

        bool enabled = GameModeSwitch.IsChecked == true;
        if (!GamingSettings.SetGameMode(enabled))
        {
            _syncingGaming = true;
            GameModeSwitch.IsChecked = !enabled;
            _syncingGaming = false;
            GamingStatus.Text = "Windows rejected the Game Mode setting.";
            return;
        }

        GamingStatus.Text = enabled ? "Windows Game Mode is on." : "Windows Game Mode is off.";
        SetStatus(GamingStatus.Text);
    }

    private async void GamingPreset_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null)
        {
            PresetResult.Text = "No DDC/CI display is available.";
            return;
        }

        _presetBackup = new PresetBackupDoc
        {
            Brightness = BrightnessSlider.IsEnabled ? (uint)Math.Round(BrightnessSlider.Value) : null,
            Contrast = ContrastSlider.IsEnabled ? (uint)Math.Round(ContrastSlider.Value) : null,
            Sharpness = SharpnessSlider.IsEnabled ? (uint)Math.Round(SharpnessSlider.Value) : null,
            ColorTemperature = ColorTempCombo.IsEnabled && ColorTempCombo.SelectedValue is uint temperature && temperature > 0
                ? temperature
                : null,
            GameMode = GameModeSwitch.IsChecked == true,
            Vrr = VrrSwitch.IsChecked == true
        };

        MonitorDevice monitor = _selected;
        var applied = new List<string>();
        var skipped = new List<string>();

        await ApplyPresetControlAsync(monitor, 0x10, "brightness", BrightnessSlider, 0.70, applied, skipped);
        await ApplyPresetControlAsync(monitor, 0x12, "contrast", ContrastSlider, 0.75, applied, skipped);
        await ApplyPresetControlAsync(monitor, 0x87, "sharpness", SharpnessSlider, 0.50, applied, skipped);

        if (ColorTempCombo.IsEnabled && HasColorTemperature(3) && await WriteColorTemperatureAsync(monitor, 3))
        {
            applied.Add("6500 K");
        }
        else
        {
            skipped.Add("color temperature");
        }

        if (GamingSettings.SetGameMode(true))
        {
            _syncingGaming = true;
            GameModeSwitch.IsChecked = true;
            _syncingGaming = false;
            applied.Add("Game Mode on");
        }
        else
        {
            skipped.Add("Game Mode");
        }

        if (GamingSettings.SetVrr(true))
        {
            _syncingGaming = true;
            VrrSwitch.IsChecked = true;
            _syncingGaming = false;
            applied.Add("VRR on");
        }
        else
        {
            skipped.Add("VRR");
        }

        UndoPresetButton.IsEnabled = true;
        PresetResult.Text = applied.Count > 0
            ? $"Applied: {string.Join(" · ", applied)}" +
              (skipped.Count > 0 ? $"\nSkipped: {string.Join(", ", skipped)}" : string.Empty)
            : "This display rejected every preset change.";
        GamingStatus.Text = "Gaming preset applied. Use Undo to go back.";
        SetStatus("Gaming preset applied.");
        QueueSettingsSave();
    }

    private async Task ApplyPresetControlAsync(
        MonitorDevice monitor,
        byte code,
        string label,
        Slider slider,
        double fraction,
        List<string> applied,
        List<string> skipped)
    {
        if (!slider.IsEnabled || slider.Maximum <= 0)
        {
            skipped.Add(label);
            return;
        }

        uint target = (uint)Math.Round(slider.Maximum * fraction, MidpointRounding.AwayFromZero);
        if (await WriteControlAsync(monitor, code, slider, target))
        {
            applied.Add($"{label} {Math.Min(target, (uint)Math.Round(slider.Maximum))}");
        }
        else
        {
            skipped.Add(label);
        }
    }

    private bool HasColorTemperature(uint value) =>
        ColorTempCombo.ItemsSource is IEnumerable<ComboItem> items && items.Any(item => item.Value == value);

    private async void UndoPreset_Click(object sender, RoutedEventArgs e)
    {
        if (_presetBackup is not PresetBackupDoc backup || _selected is null)
        {
            return;
        }

        MonitorDevice monitor = _selected;
        var restored = new List<string>();

        if (backup.Brightness is uint brightness && await WriteControlAsync(monitor, 0x10, BrightnessSlider, brightness))
        {
            restored.Add($"brightness {brightness}");
        }

        if (backup.Contrast is uint contrast && await WriteControlAsync(monitor, 0x12, ContrastSlider, contrast))
        {
            restored.Add($"contrast {contrast}");
        }

        if (backup.Sharpness is uint sharpness && await WriteControlAsync(monitor, 0x87, SharpnessSlider, sharpness))
        {
            restored.Add($"sharpness {sharpness}");
        }

        if (backup.ColorTemperature is uint temperature && await WriteColorTemperatureAsync(monitor, temperature))
        {
            restored.Add(VcpControls.TemperatureLabel(temperature));
        }

        if (GamingSettings.SetGameMode(backup.GameMode))
        {
            _syncingGaming = true;
            GameModeSwitch.IsChecked = backup.GameMode;
            _syncingGaming = false;
        }

        if (GamingSettings.SetVrr(backup.Vrr))
        {
            _syncingGaming = true;
            VrrSwitch.IsChecked = backup.Vrr;
            _syncingGaming = false;
        }

        PresetResult.Text = restored.Count > 0
            ? $"Preset undone. Restored {string.Join(" · ", restored)} and the previous Windows toggles."
            : "Preset undone. Windows gaming toggles were restored.";
        UndoPresetButton.IsEnabled = false;
        _presetBackup = null;

        GamingStatus.Text = "Gaming preset undone.";
        SetStatus("Gaming preset undone.");
        QueueSettingsSave();
    }

    private void OpenGpuPanel_Click(object sender, RoutedEventArgs e)
    {
        GamingSettings.OpenVendorPanel(_system?.Gpu.Provider);
        SetStatus("Opening the GPU control panel.");
    }

    private void OpenWindowsGraphics_Click(object sender, RoutedEventArgs e)
    {
        GamingSettings.OpenWindowsGraphicsSettings();
        SetStatus("Opening Windows graphics settings.");
    }

    private void UpdateGamingUi()
    {
        if (VrrSwitch is null)
        {
            return;
        }

        _gaming = GamingSettings.Read();

        _syncingGaming = true;
        GameModeSwitch.IsChecked = _gaming.GameMode;
        VrrSwitch.IsChecked = _gaming.Vrr;
        _syncingGaming = false;

        HagsText.Text = _gaming.Hags switch
        {
            true => "Enabled · on",
            false => "Disabled · off",
            null => "Not reported · open settings"
        };

        GamingStatus.Text = $"Windows VRR {(_gaming.Vrr ? "on" : "off")} · Game Mode {(_gaming.GameMode ? "on" : "off")}.";

        DisplayTopologyEntry? entry = CurrentEntry;
        MonitorEdid? edid = entry?.Edid;
        if (edid?.FreeSync == true)
        {
            SyncMonitorText.Text = $"AMD FreeSync reported · {edid.FreeSyncRange}";
        }
        else if (entry is not null)
        {
            SyncMonitorText.Text = "No adaptive-sync block in the monitor EDID.";
        }
        else
        {
            SyncMonitorText.Text = "Monitor sync details unavailable.";
        }

        string gpuName = _system?.Gpu.Name ?? "GPU";
        VendorSyncText.Text = $"{gpuName} · G-Sync / FreeSync / Adaptive Sync is controlled by the GPU panel.";
    }

    // ------------------------------------------------------------------
    // Topology, details and system cards
    // ------------------------------------------------------------------

    private DisplayTopologyEntry? CurrentEntry =>
        _selected is null
            ? null
            : _topology.FirstOrDefault(entry =>
                string.Equals(entry.DeviceName, _selected.DeviceName, StringComparison.OrdinalIgnoreCase));

    private async Task RefreshTopologyAsync()
    {
        try
        {
            _topology = await Task.Run(DisplayTopology.ReadAll);
        }
        catch
        {
            _topology = new List<DisplayTopologyEntry>();
        }

        UpdateMonitorDetailsUi();
        UpdateDisplayCards();
        UpdateGamingUi();
    }

    private void UpdateMonitorDetailsUi()
    {
        if (HeroName is null)
        {
            return;
        }

        SetDdcIndicator(_selected?.SupportsDdc == true);

        DisplayTopologyEntry? entry = CurrentEntry;
        MonitorEdid? edid = entry?.Edid;

        HeroName.Text = _selected is null
            ? "No display"
            : edid is not null && edid.MonitorName != "—"
                ? $"{edid.ManufacturerName} {edid.MonitorName}"
                : entry?.DisplayName ?? _selected.Description;

        if (_selected is null)
        {
            HeroMeta.Text = "No DDC/CI display detected.";
        }
        else
        {
            var meta = new List<string>();
            if (entry is not null)
            {
                meta.Add(entry.Connection);
            }

            if (edid is not null && edid.NativeMode != "—")
            {
                meta.Add($"Native {edid.NativeMode}");
            }

            if (edid is not null && edid.SizeText != "—")
            {
                meta.Add(edid.SizeText);
            }

            HeroMeta.Text = meta.Count > 0 ? string.Join(" · ", meta) : _selected.Description;
        }

        HeroMode.Text = _currentMode is null ? "—" : $"{_currentMode.Width} × {_currentMode.Height}";
        HeroRefresh.Text = _currentMode is null ? "—" : $"{_currentMode.Frequency} Hz";

        HeroDdcText.Text = _selected?.SupportsDdc == true ? "DDC/CI online" : "DDC/CI unavailable";
        HeroSyncText.Text = edid?.FreeSync == true
            ? $"FreeSync {edid.FreeSyncRange}"
            : "Adaptive sync";
        HeroHdrText.Text = edid is null
            ? "HDR unknown"
            : edid.Hdr10 || edid.Hlg
                ? edid.HdrText
                : "SDR";

        UpdateAudioCard(edid);
        UpdatePanelDetails(entry, edid);
        UpdateQuickInfo();
    }

    private void UpdateAudioCard(MonitorEdid? edid)
    {
        if (AudioSpeakerText is null)
        {
            return;
        }

        bool volumeSupported = VolumeSlider.IsEnabled;

        if (edid is null)
        {
            AudioSpeakerText.Text = _selected is null ? "No display" : "EDID not available";
            AudioFormatText.Text = "Speaker and audio data are not reported.";
            AudioVolumeText.Text = volumeSupported ? $"Hardware volume · {VolumeValue.Text} / {VolumeSlider.Maximum:0}" : "Hardware volume not reported.";
            AudioDot.Fill = volumeSupported ? DdcWarnBrush : DdcIdleBrush;
            return;
        }

        AudioSpeakerText.Text = edid.SpeakerAllocation
            ? "Speakers reported"
            : edid.BasicAudio
                ? "HDMI audio supported"
                : edid.AudioBlock
                    ? "Audio format reported"
                    : "No speakers reported";

        AudioFormatText.Text = edid.AudioBlock
            ? edid.AudioFormat
            : edid.BasicAudio
                ? "Basic audio flag · no audio data block"
                : "No audio data block in EDID";

        AudioVolumeText.Text = volumeSupported
            ? $"Hardware volume supported · {VolumeValue.Text} / {VolumeSlider.Maximum:0}"
            : "Hardware volume not supported by this panel.";

        bool hasAudio = edid.BasicAudio || edid.AudioBlock || edid.SpeakerAllocation;
        AudioDot.Fill = hasAudio
            ? DdcOkBrush
            : volumeSupported
                ? DdcWarnBrush
                : DdcIdleBrush;
    }

    private void UpdatePanelDetails(DisplayTopologyEntry? entry, MonitorEdid? edid)
    {
        if (DisplayInfoList is null)
        {
            return;
        }

        var panel = new List<InfoRow>();
        var audio = new List<InfoRow>();
        var signal = new List<InfoRow>();

        if (_selected is null)
        {
            panel.Add(new InfoRow("Status", "No display selected"));
        }
        else if (edid is null)
        {
            panel.Add(new InfoRow("Monitor", _selected.Description));
            panel.Add(new InfoRow("Status", "EDID not available"));
        }
        else
        {
            panel.Add(new InfoRow("Monitor", $"{edid.ManufacturerName} {edid.MonitorName}"));
            panel.Add(new InfoRow("Product code", edid.ProductCodeText));
            panel.Add(new InfoRow("Serial", edid.SerialDescriptor != "—" ? edid.SerialDescriptor : edid.SerialNumber));
            panel.Add(new InfoRow("Manufactured", edid.ManufactureDate));
            panel.Add(new InfoRow("EDID version", edid.VersionText));
            panel.Add(new InfoRow("Panel size", edid.SizeText));
            panel.Add(new InfoRow("Gamma", edid.GammaText));
            panel.Add(new InfoRow("Color depth", edid.ColorDepth));
            panel.Add(new InfoRow("Color format", edid.ColorFormat));
            panel.Add(new InfoRow("Native mode", edid.NativeMode));
            panel.Add(new InfoRow("Refresh range", edid.RefreshRange));
            panel.Add(new InfoRow("Max pixel clock", edid.MaxPixelClockMHz > 0 ? $"{edid.MaxPixelClockMHz:0} MHz" : "—"));

            audio.Add(new InfoRow("Speakers", edid.SpeakerAllocation ? "Speaker allocation block" : "No speaker allocation block"));
            audio.Add(new InfoRow("Basic audio", edid.BasicAudio ? "Supported" : "Not reported"));
            audio.Add(new InfoRow("Audio data block", edid.AudioBlock ? edid.AudioFormat : "Not present"));
            audio.Add(new InfoRow("HDMI latency", edid.LatencyText));
            audio.Add(new InfoRow("HDR EOTF", edid.HdrText));
            audio.Add(new InfoRow("Hardware volume", VolumeSlider.IsEnabled ? $"VCP 0x62 · {VolumeValue.Text} / {VolumeSlider.Maximum:0}" : "Not supported"));

            signal.Add(new InfoRow("Connection", entry?.Connection ?? "—"));
            signal.Add(new InfoRow("Output technology", entry is null ? "—" : $"0x{entry.OutputTechnology:X}"));
            signal.Add(new InfoRow("HDR (Windows)", entry is null
                ? "—"
                : entry.HdrSupported
                    ? entry.HdrEnabled ? "Supported · enabled" : "Supported · off"
                    : "Not supported"));
            signal.Add(new InfoRow("Color depth", entry is null || entry.BitsPerColorChannel == 0
                ? edid.ColorDepth
                : $"{entry.BitsPerColorChannel}-bit"));
            signal.Add(new InfoRow("Color encoding", entry is null ? "—" : DescribeColorEncoding(entry.ColorEncoding)));
            signal.Add(new InfoRow("Adaptive sync", edid.FreeSync ? $"AMD FreeSync · {edid.FreeSyncRange}" : "Not reported"));
            signal.Add(new InfoRow("DDC/CI", _selected.SupportsDdc ? "Online · VCP" : "Unavailable"));
            signal.Add(new InfoRow("DDC caps", $"0x{_selected.Capabilities:X4}"));
            signal.Add(new InfoRow("Color temps", _selected.SupportedColorTemperatures != 0
                ? $"0x{_selected.SupportedColorTemperatures:X2}"
                : "Not reported"));
        }

        DisplayInfoList.ItemsSource = panel;
        AudioInfoList.ItemsSource = audio;
        SignalInfoList.ItemsSource = signal;
    }

    private static string DescribeColorEncoding(uint encoding) => encoding switch
    {
        0 => "RGB",
        1 => "YCbCr 4:4:4",
        2 => "YCbCr 4:2:2",
        3 => "YCbCr 4:2:0",
        4 => "Intensity",
        _ => "Not reported"
    };

    private void UpdateDisplayCards()
    {
        if (DisplaysList is null)
        {
            return;
        }

        var models = new List<DisplayCardModel>();
        var covered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (DisplayTopologyEntry entry in _topology)
        {
            MonitorDevice? monitor = _monitors.FirstOrDefault(item =>
                string.Equals(item.DeviceName, entry.DeviceName, StringComparison.OrdinalIgnoreCase));

            models.Add(CreateDisplayCard(entry, monitor));
            if (monitor is not null)
            {
                covered.Add(monitor.DeviceName);
            }
        }

        foreach (MonitorDevice monitor in _monitors.Where(item => !covered.Contains(item.DeviceName)))
        {
            models.Add(CreateDisplayCard(null, monitor));
        }

        _displayCards.Clear();
        foreach (DisplayCardModel model in models)
        {
            _displayCards.Add(model);
        }

        _ = RefreshDisplayCardVolumesAsync();
    }

    private static DisplayCardModel CreateDisplayCard(DisplayTopologyEntry? entry, MonitorDevice? monitor)
    {
        MonitorEdid? edid = entry?.Edid;
        string deviceName = entry?.DeviceName ?? monitor?.DeviceName ?? string.Empty;
        string name = entry?.DisplayName ?? monitor?.Description ?? "Display";
        string summary = entry is null
            ? monitor?.Summary ?? "—"
            : edid is null
                ? $"{entry.Connection} · mode not reported"
                : $"{entry.Connection} · native {edid.NativeMode}";

        return new DisplayCardModel
        {
            DeviceName = deviceName,
            Name = name,
            Summary = summary,
            SyncText = edid?.FreeSync == true ? $"FreeSync {edid.FreeSyncRange}" : "Sync not listed",
            HdrText = edid is null ? "HDR unknown" : edid.Hdr10 || edid.Hlg ? edid.HdrText : "SDR",
            AudioText = edid?.AudioBlock == true
                ? edid.AudioFormat
                : edid?.BasicAudio == true
                    ? "Basic audio"
                    : "No audio block",
            SpeakerText = edid?.SpeakerAllocation == true
                ? "Speaker allocation reported"
                : "No speaker allocation",
            VolumeSupported = monitor?.SupportsDdc == true
        };
    }

    private async Task RefreshDisplayCardVolumesAsync()
    {
        if (_displayCards.Count == 0 || _monitors.Count == 0)
        {
            return;
        }

        int version = ++_cardVolumeVersion;
        List<MonitorDevice> monitors = _monitors.ToList();

        var results = await Task.Run(() => monitors.Select(monitor =>
        {
            bool ok = monitor.TryGetVcp(0x62, out uint current, out uint max);
            return (Monitor: monitor, Ok: ok, Current: current, Max: max);
        }).ToList());

        if (version != _cardVolumeVersion)
        {
            return;
        }

        _suppressCardVolume = true;
        try
        {
            foreach (var result in results)
            {
                DisplayCardModel? card = _displayCards.FirstOrDefault(item =>
                    string.Equals(item.DeviceName, result.Monitor.DeviceName, StringComparison.OrdinalIgnoreCase));

                if (card is null)
                {
                    continue;
                }

                if (result.Ok && result.Max > 0)
                {
                    card.VolumeMax = result.Max;
                    card.Volume = Math.Min(result.Current, result.Max);
                    card.VolumeLabel = $"{result.Current} / {result.Max}";
                    card.VolumeSupported = true;
                }
                else
                {
                    card.VolumeSupported = false;
                    card.VolumeLabel = "—";
                }
            }
        }
        finally
        {
            _suppressCardVolume = false;
        }
    }

    private void UpdateCardVolume(MonitorDevice monitor, uint value)
    {
        DisplayCardModel? card = _displayCards.FirstOrDefault(item =>
            string.Equals(item.DeviceName, monitor.DeviceName, StringComparison.OrdinalIgnoreCase));
        if (card is null)
        {
            return;
        }

        _suppressCardVolume = true;
        try
        {
            double maximum = Math.Max(card.VolumeMax, value);
            card.VolumeMax = maximum;
            card.Volume = Math.Min(value, maximum);
            card.VolumeLabel = $"{value} / {maximum:0}";
            card.VolumeSupported = true;
        }
        finally
        {
            _suppressCardVolume = false;
        }
    }

    private void UpdateQuickInfo()
    {
        if (QuickGpu is null)
        {
            return;
        }

        QuickGpu.Text = _system?.Gpu.Name ?? "—";
        QuickDriver.Text = _system is null
            ? "Reading…"
            : string.IsNullOrWhiteSpace(_system.Gpu.DriverVersion) || _system.Gpu.DriverVersion == "—"
                ? "—"
                : $"v{_system.Gpu.DriverVersion}";

        DisplayTopologyEntry? entry = CurrentEntry;
        QuickMonitor.Text = _selected is null
            ? "—"
            : entry?.DisplayName ?? _selected.Description;

        string inputText = _currentInput is uint input ? VcpControls.InputLabel(input) : "Input unknown";
        QuickInput.Text = _currentMode is null
            ? inputText
            : $"{inputText} · {_currentMode.Width} × {_currentMode.Height} @ {_currentMode.Frequency} Hz";
    }

    private async Task RefreshSystemAsync()
    {
        try
        {
            _system = await Task.Run(SystemProbe.Read);
        }
        catch
        {
            _system = null;
        }

        UpdateSystemUi();
        UpdateGamingUi();
    }

    private async void SystemRefresh_Click(object sender, RoutedEventArgs e)
    {
        SetStatus("Re-checking system (read-only)…");
        await RefreshSystemAsync();
        await RefreshTopologyAsync();
        await RefreshDisplayCardVolumesAsync();
        SetStatus("System check complete. No drivers were changed.");
    }

    private void UpdateSystemUi()
    {
        if (GpuInfoList is null)
        {
            return;
        }

        if (_system is null)
        {
            FooterGpu.Text = "System information unavailable";
            GpuInfoList.ItemsSource = new List<InfoRow> { new("Adapter", "Reading…") };
            DriverCheckList.ItemsSource = new List<CheckRow>
            {
                new("warn", "System probe", "Unavailable")
            };
            UpdateQuickInfo();
            return;
        }

        GpuDetails gpu = _system.Gpu;
        DisplayDetails display = _system.Display;
        string monitorId = GetMonitorHardwareId(display.DeviceId);

        FooterGpu.Text = gpu.DriverVersion is "—" or ""
            ? $"{gpu.Name} · {gpu.VramText}"
            : $"{gpu.Name} · {gpu.VramText} · driver {gpu.DriverVersion}";

        GpuInfoList.ItemsSource = new List<InfoRow>
        {
            new("Adapter", gpu.Name),
            new("Chip", gpu.Chip),
            new("Vendor", gpu.Vendor),
            new("Device ID", gpu.DeviceId),
            new("Memory", gpu.VramText),
            new("Driver version", gpu.DriverVersion),
            new("Driver date", gpu.DriverDateText),
            new("Driver provider", gpu.Provider),
            new("Driver service", gpu.Service),
            new("Adapter status", gpu.AdapterStatus)
        };

        DriverCheckList.ItemsSource = new List<CheckRow>
        {
            new(gpu.DriverInstalled ? "ok" : "bad", "Display adapter driver",
                gpu.DriverInstalled ? $"Installed · {gpu.DriverVersion}" : "Not detected"),
            new(gpu.ServicePresent ? "ok" : "warn", "Driver service",
                gpu.Service is "—" or "" ? "Unknown" : $"{gpu.Service} · present"),
            new(gpu.AdapterWorking ? "ok" : "warn", "Adapter device", gpu.AdapterStatus),
            new(display.Present ? "ok" : "warn", "Monitor driver",
                display.Present ? $"Installed · {display.Driver}" : "Not detected"),
            new(display.Working ? "ok" : "warn", "Monitor device", display.Status),
            new(_selected?.SupportsDdc == true ? "ok" : "warn", "DDC/CI channel",
                _selected?.SupportsDdc == true ? "Hardware control available" : "Not detected"),
            new("ok", "Display output",
                $"{_currentMode?.ToString() ?? "—"} · {(_currentInput is uint currentInput ? VcpControls.InputLabel(currentInput) : "—")}")
        };

        UpdateQuickInfo();
    }

    private static string GetMonitorHardwareId(string deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId) || deviceId == "—")
        {
            return "—";
        }

        string[] parts = deviceId.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 1 ? parts[1] : deviceId;
    }

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        _ = RefreshAllAsync();
    }

    private async Task RefreshAllAsync()
    {
        await RefreshTopologyAsync();
        await ReloadMonitorsAsync();
        await RefreshSystemAsync();
        UpdateGamingUi();
    }

    // ------------------------------------------------------------------
    // Advanced VCP tools
    // ------------------------------------------------------------------

    private void EnsureScan()
    {
        if (_selected is null || _scanCts is not null || _vcpRows.Count > 0)
        {
            return;
        }

        StartScan(false);
    }

    private void ScanCommon_Click(object sender, RoutedEventArgs e) => StartScan(false);

    private void ScanFull_Click(object sender, RoutedEventArgs e) => StartScan(true);

    private void StopScan_Click(object sender, RoutedEventArgs e)
    {
        _scanCts?.Cancel();
        ScanStatus.Text = "Stopping scan…";
    }

    private void StartScan(bool full)
    {
        if (_selected is null || _scanCts is not null)
        {
            return;
        }

        _vcpRows.Clear();
        var cts = new CancellationTokenSource();
        _scanCts = cts;
        _scanTask = ScanCoreAsync(_selected, full, cts);
    }

    private async Task ScanCoreAsync(MonitorDevice monitor, bool full, CancellationTokenSource cts)
    {
        CancellationToken token = cts.Token;
        ScanProgress.Value = 0;
        ScanProgress.Maximum = full ? 256 : VcpControls.CommonCodes.Length;
        ScanStatus.Text = full ? "Deep scan · reading 0x00–0xFF…" : "Reading common VCP controls…";
        ScanCommonButton.IsEnabled = false;
        ScanFullButton.IsEnabled = false;
        StopScanButton.IsEnabled = true;

        var rowProgress = new Progress<VcpRow>(row =>
        {
            _vcpRows.Add(row);
            ScanStatus.Text = $"Found {_vcpRows.Count} supported control(s)…";
        });

        var countProgress = new Progress<int>(done => ScanProgress.Value = done);
        string? error = null;

        try
        {
            await Task.Run(() =>
            {
                IEnumerable<byte> codes = full
                    ? Enumerable.Range(0, 256).Select(value => (byte)value)
                    : VcpControls.CommonCodes;

                int done = 0;
                foreach (byte code in codes)
                {
                    if (token.IsCancellationRequested)
                    {
                        break;
                    }

                    if (monitor.TryGetVcp(code, out uint current, out uint max))
                    {
                        ((IProgress<VcpRow>)rowProgress).Report(
                            new VcpRow(code, VcpControls.NameFor(code), current, max, VcpControls.Describe(code, current)));
                    }

                    done++;
                    if ((done & 7) == 0)
                    {
                        ((IProgress<int>)countProgress).Report(done);
                    }
                }

                ((IProgress<int>)countProgress).Report(done);
            }, token);
        }
        catch (OperationCanceledException)
        {
            // User stopped the scan.
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }
        finally
        {
            if (ReferenceEquals(_scanCts, cts))
            {
                _scanCts = null;
                ScanCommonButton.IsEnabled = true;
                ScanFullButton.IsEnabled = true;
                StopScanButton.IsEnabled = false;
                ScanStatus.Text = error is not null
                    ? $"Scan failed · {error}"
                    : cts.IsCancellationRequested
                        ? $"Scan stopped · {_vcpRows.Count} control(s)"
                        : $"Scan complete · {_vcpRows.Count} supported control(s)";

                if (_vcpRows.Count > 0)
                {
                    VcpGrid.ScrollIntoView(_vcpRows[0]);
                }
            }

            cts.Dispose();
        }
    }

    private async Task StopScanAsync()
    {
        _scanCts?.Cancel();
        Task? task = _scanTask;
        if (task is not null)
        {
            try
            {
                await task;
            }
            catch
            {
                // Scan errors are already reported in the UI.
            }

            _scanTask = null;
        }

        _scanCts = null;
    }

    private async void ApplyVcp_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null || sender is not FrameworkElement { DataContext: VcpRow row })
        {
            return;
        }

        if (!uint.TryParse(row.NewValue.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out uint value))
        {
            SetStatus("Enter a decimal value.");
            return;
        }

        MonitorDevice monitor = _selected;
        bool ok = await Task.Run(() => monitor.SetVcp(row.Code, value));
        if (ok)
        {
            row.Current = value;
            SyncQuickControls(row.Code, value, false);
            SavePictureValue(row.Code, value, monitor);
            SetStatus($"Wrote 0x{row.Code:X2} = {value}");
        }
        else
        {
            SetStatus($"Write 0x{row.Code:X2} failed / unsupported.");
        }
    }

    private async void RawRead_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null)
        {
            return;
        }

        if (!TryParseCode(RawCodeBox.Text, out byte code))
        {
            RawResult.Text = "Invalid hex code.";
            return;
        }

        MonitorDevice monitor = _selected;
        var result = await Task.Run(() =>
        {
            bool ok = monitor.TryGetVcp(code, out uint current, out uint max);
            return (ok, current, max);
        });

        if (result.ok)
        {
            RawResult.Text = $"0x{code:X2} → {result.current} (max {result.max})";
            RawValueBox.Text = result.current.ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            RawResult.Text = $"0x{code:X2} → no reply / unsupported";
        }
    }

    private async void RawSet_Click(object sender, RoutedEventArgs e)
    {
        if (_selected is null)
        {
            return;
        }

        if (!TryParseCode(RawCodeBox.Text, out byte code))
        {
            RawResult.Text = "Invalid hex code.";
            return;
        }

        if (!uint.TryParse(RawValueBox.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out uint value))
        {
            RawResult.Text = "Invalid value (decimal).";
            return;
        }

        MonitorDevice monitor = _selected;
        bool ok = await Task.Run(() => monitor.SetVcp(code, value));
        if (ok)
        {
            SyncQuickControls(code, value, true);
            SavePictureValue(code, value, monitor);
        }

        RawResult.Text = ok
            ? $"Wrote 0x{code:X2} = {value}"
            : "Write failed / unsupported by this panel.";
    }

    private static bool TryParseCode(string text, out byte code)
    {
        code = 0;
        string value = text.Trim();
        if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            value = value[2..];
        }

        return byte.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code);
    }

    // ------------------------------------------------------------------
    // Tray and window lifecycle
    // ------------------------------------------------------------------

    private void InitTray()
    {
        if (_trayReady)
        {
            return;
        }

        _trayReady = true;

        Drawing.Icon icon = Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? string.Empty)
                            ?? Drawing.SystemIcons.Application;

        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("Brightness", null, (_, _) => ShowBrightnessFlyout());
        menu.Items.Add("Open MonitorDeck", null, (_, _) => RestoreFromTray());
        menu.Items.Add("Turn off display", null, async (_, _) =>
        {
            if (_selected is MonitorDevice monitor)
            {
                await Task.Run(() => monitor.SetVcp(0xD6, 4));
            }
        });
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => Close());

        _tray = new WinForms.NotifyIcon
        {
            Icon = icon,
            Text = "MonitorDeck",
            Visible = true,
            ContextMenuStrip = menu
        };

        _tray.MouseClick += (_, args) =>
        {
            if (args.Button == WinForms.MouseButtons.Left)
            {
                ShowBrightnessFlyout();
            }
        };
    }

    private void ShowBrightnessFlyout()
    {
        _brightnessFlyout ??= new BrightnessFlyout(
            () => _selected,
            OnFlyoutBrightness,
            RestoreFromTray,
            () => CurrentEntry is { } entry
                ? entry.Edid is { } edid
                    ? $"{edid.ManufacturerName} {edid.MonitorName} · {entry.Connection}"
                    : $"{entry.DisplayName} · {entry.Connection}"
                : null);
        _brightnessFlyout.Toggle();
    }

    private void OnFlyoutBrightness(uint value)
    {
        if (_selected is not null)
        {
            SyncQuickControls(0x10, value, true);
            SavePictureValue(0x10, value, _selected);
        }

        SetStatus($"Brightness {value}");
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        SaveSettings();

        _scanCts?.Cancel();
        try
        {
            _scanTask?.Wait(500);
        }
        catch
        {
            // Closing anyway.
        }

        _confirmTimer.Stop();
        _debounce.Stop();
        _settingsSaveTimer.Stop();

        if (_hwnd != IntPtr.Zero)
        {
            UnregisterHotKey(_hwnd, HotkeyBrightnessUp);
            UnregisterHotKey(_hwnd, HotkeyBrightnessDown);
        }

        _hwndSource?.RemoveHook(WndProc);

        _brightnessFlyout?.Close();
        _brightnessFlyout = null;

        if (_tray is not null)
        {
            _tray.Visible = false;
            _tray.Dispose();
            _tray = null;
        }

        foreach (MonitorDevice monitor in _monitors)
        {
            monitor.Dispose();
        }
    }

    private void SetStatus(string text) => StatusText.Text = text;

    private void SetDdcIndicator(bool available) => DdcDot.Fill = available ? DdcOkBrush : DdcIdleBrush;

    private static void TryEnableDarkTitleBar(IntPtr hwnd)
    {
        int enabled = 1;
        if (DwmSetWindowAttribute(hwnd, 20, ref enabled, sizeof(int)) != 0)
        {
            DwmSetWindowAttribute(hwnd, 19, ref enabled, sizeof(int));
        }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint virtualKey);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hwnd, int id);

    private readonly record struct Vcp(bool Ok, uint Value, uint Max);

    private sealed class ComboItem
    {
        public ComboItem(string label, uint value)
        {
            Label = label;
            Value = value;
        }

        public string Label { get; }
        public uint Value { get; }
    }

    private sealed class ResolutionOption
    {
        public ResolutionOption(int width, int height, List<int> frequencies)
        {
            Width = width;
            Height = height;
            Frequencies = frequencies;
        }

        public int Width { get; }
        public int Height { get; }
        public List<int> Frequencies { get; }

        public override string ToString() => $"{Width} × {Height}";
    }

    private sealed class Snapshot
    {
        public Vcp Brightness = default;
        public Vcp Contrast = default;
        public Vcp Sharpness = default;
        public Vcp Volume = default;
        public Vcp Input = default;
        public uint? ColorTemperature;
        public List<DisplayMode> Modes = new();
        public DisplayMode? CurrentMode;
    }

    private sealed class PresetBackupDoc
    {
        public uint? Brightness;
        public uint? Contrast;
        public uint? Sharpness;
        public uint? ColorTemperature;
        public bool GameMode;
        public bool Vrr;
    }
}

public sealed class VcpRow : INotifyPropertyChanged
{
    private uint _current;
    private string _newValue;

    public VcpRow(byte code, string name, uint current, uint max, string detail)
    {
        Code = code;
        Name = name;
        _current = current;
        _newValue = current.ToString(CultureInfo.InvariantCulture);
        Max = max;
        Detail = string.IsNullOrWhiteSpace(detail) ? $"VCP 0x{code:X2}" : $"{detail} · VCP 0x{code:X2}";
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public byte Code { get; }
    public string CodeText => $"0x{Code:X2}";
    public string Name { get; }
    public string Detail { get; }
    public uint Max { get; }

    public uint Current
    {
        get => _current;
        set
        {
            if (_current == value)
            {
                return;
            }

            _current = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Current)));
        }
    }

    public string NewValue
    {
        get => _newValue;
        set
        {
            if (_newValue == value)
            {
                return;
            }

            _newValue = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(NewValue)));
        }
    }
}

public sealed record InfoRow(string Label, string Value);

public sealed record CheckRow(string State, string Label, string Value);

public sealed class DisplayCardModel : INotifyPropertyChanged
{
    private double _volume;
    private double _volumeMax = 100;
    private string _volumeLabel = "—";
    private bool _volumeSupported;

    public event PropertyChangedEventHandler? PropertyChanged;

    public string DeviceName { get; init; } = string.Empty;
    public string Name { get; init; } = "Display";
    public string Summary { get; init; } = string.Empty;
    public string SyncText { get; init; } = string.Empty;
    public string HdrText { get; init; } = string.Empty;
    public string AudioText { get; init; } = string.Empty;
    public string SpeakerText { get; init; } = string.Empty;

    public double Volume
    {
        get => _volume;
        set
        {
            if (Math.Abs(_volume - value) < 0.001)
            {
                return;
            }

            _volume = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Volume)));
        }
    }

    public double VolumeMax
    {
        get => _volumeMax;
        set
        {
            if (Math.Abs(_volumeMax - value) < 0.001)
            {
                return;
            }

            _volumeMax = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(VolumeMax)));
        }
    }

    public string VolumeLabel
    {
        get => _volumeLabel;
        set
        {
            if (_volumeLabel == value)
            {
                return;
            }

            _volumeLabel = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(VolumeLabel)));
        }
    }

    public bool VolumeSupported
    {
        get => _volumeSupported;
        set
        {
            if (_volumeSupported == value)
            {
                return;
            }

            _volumeSupported = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(VolumeSupported)));
        }
    }

    public void SetUserVolume(uint value)
    {
        _suppressVolumeChange(() =>
        {
            Volume = Math.Min(value, VolumeMax);
            VolumeLabel = $"{value} / {VolumeMax:0}";
        });
    }

    private void _suppressVolumeChange(Action action) => action();
}
