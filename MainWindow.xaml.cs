using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Media;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Navigation;
using System.Windows.Threading;
using Microsoft.Win32;
using Ellipse = System.Windows.Shapes.Ellipse;
using Line = System.Windows.Shapes.Line;
using Rectangle = System.Windows.Shapes.Rectangle;
using Shape = System.Windows.Shapes.Shape;
using ShapePath = System.Windows.Shapes.Path;

namespace WavelogDesk;

public partial class MainWindow : Window
{
    readonly AppSettings _s = AppSettings.Load();
    readonly WavelogClient _wl;
    readonly LocalLog _local = new();
    readonly RigctldClient _rig = new();
    readonly ObservableCollection<QsoRow> _rows = new();
    readonly DispatcherTimer _autoSync = new();
    List<QueuedQso> _queue = new();

    LogCache _cache = LogCache.Create();
    LogIndex _index = new();
    ICollectionView? _logView;
    List<DxccRow> _dxccRows = new();
    ContestState _contest = ContestState.Load("", 1);

    LookupInfo? _info;
    string _infoCall = "";
    string _lookupStatus = "";

    DateTime? _start;
    string _lastLookup = "";
    string _sideband = "";
    string _lastRigMode = "";
    string _lastPushKey = "";
    string _dupeSoundFor = "";
    string _dxccSoundFor = "";
    DateTime _lastPush = DateTime.MinValue;
    bool _rigBusy, _flushBusy, _syncBusy, _fillingStations, _fillingModes, _mapDirty = true, _compact;
    Rect _normalBounds;
    WindowState _normalState = WindowState.Normal;

    static string QueuePath => Path.Combine(AppSettings.Dir, "queue.json");
    static string BackupPath => Path.Combine(AppSettings.Dir, "backup.adi");

    string CurMode => CmbMode.SelectedItem as string ?? "SSB";

    const string NoCtyText = "База префиксов не загружена: страна не определяется (Настройки → Станция)";

    /// <summary>Программа настроена: для Wavelog — адрес и ключ, для автономного режима — позывной.</summary>
    bool Configured => _s.Standalone
        ? !string.IsNullOrWhiteSpace(_s.MyCall)
        : !string.IsNullOrWhiteSpace(_s.Url) && !string.IsNullOrWhiteSpace(_s.ApiKey);

    public MainWindow()
    {
        InitializeComponent();
        _wl = new WavelogClient(_s);

        ApplyAppearance();
        RestoreWindow();
        ApplyModesList();
        ApplyPresets();
        GridQso.ItemsSource = _rows;
        TxtPower.Text = _s.DefaultPower.ToString();
        RunVersion.Text = $"WavelogDesk v{Updater.CurrentText} by ";
        BuildDxccColumns();

        LoadQueue();
        UpdateQueueLabel();
        ApplyModeUi();
        LoadContest();
        LoadLogCache();
        ApplyContestUi();
        UpdateClock();
        UpdateThemeButton();
        if (_s.AutoStart) AutoStart.Set(true);

        // Обработчики подключаем после InitializeComponent, чтобы не ловить события во время загрузки XAML
        InputFilter.Attach(TxtFreq, true);
        InputFilter.Attach(TxtPower, false);
        CallsignInput.Attach(TxtCall);
        TxtCall.TextChanged += (_, _) => OnCallChanged();
        TxtCall.PreviewKeyDown += TxtCall_PreviewKeyDown;
        TxtCall.LostFocus += async (_, _) => await DoLookup();
        TxtSrx.PreviewKeyDown += TxtSrx_PreviewKeyDown;
        TxtFreq.TextChanged += (_, _) => UpdateBand();
        TxtGrid.TextChanged += (_, _) => RenderInfo();
        TxtSearch.TextChanged += (_, _) => { _logView?.Refresh(); UpdateLogInfo(); };
        TxtDxccSearch.TextChanged += (_, _) => ApplyDxccFilter();
        ChkDxccUnconf.Click += (_, _) => ApplyDxccFilter();
        CmbMode.SelectionChanged += (_, _) => OnModeChanged();
        CmbStation.SelectionChanged += (_, _) => OnStationChanged();
        CmbPreset.SelectionChanged += (_, _) => OnPresetChosen();
        ChkManual.Click += (_, _) => TxtDate.IsEnabled = TxtTime.IsEnabled = ChkManual.IsChecked == true;
        ChkContest.Click += ChkContest_Click;
        ChkCompact.Click += (_, _) => SetCompact(ChkCompact.IsChecked == true);
        MainTabs.SelectionChanged += MainTabs_SelectionChanged;
        GridLog.PreviewKeyDown += GridLog_PreviewKeyDown;
        ChkMapCountries.IsChecked = _s.MapCountries;
        ChkMapCountries.Click += (_, _) =>
        {
            _s.MapCountries = ChkMapCountries.IsChecked == true;
            if (_bordersPath != null)
                _bordersPath.Visibility = _s.MapCountries ? Visibility.Visible : Visibility.Collapsed;
            SaveSettingsQuiet();
            MapRequestDetail();
        };
        MapHost.MouseWheel += MapHost_MouseWheel;
        MapHost.MouseLeftButtonDown += MapHost_MouseDown;
        MapHost.MouseLeftButtonUp += MapHost_MouseUp;
        MapHost.MouseMove += MapHost_MouseMove;
        MapHost.MouseLeave += MapHost_MouseLeave;
        MapHost.SizeChanged += MapHost_SizeChanged;
        PreviewKeyDown += Window_PreviewKeyDown;

        var clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        clock.Tick += (_, _) => UpdateClock();
        clock.Start();

        var rigTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        rigTimer.Tick += async (_, _) => await RigTick();
        rigTimer.Start();

        var retry = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
        retry.Tick += async (_, _) => await FlushQueueAsync(false);
        retry.Start();

        _autoSync.Tick += async (_, _) => await SyncLogAsync(false, false);
        ConfigureAutoSync();

        Loaded += async (_, _) =>
        {
            if (_s.RememberWindow && _s.CompactMode)
            {
                SetCompact(true);
                RestoreCompactPosition();
            }
            TxtCall.Focus();
            _ = EnsureCitiesAsync();
            if (!Configured) FirstRun();
            _ = EnsureCtyAsync();
            await FlushQueueAsync(false);
            await SyncLogAsync(false, false);
            await CheckUpdatesAsync(false);
        };
    }

    // ---------- оформление, окно, автообновление ----------

    void ApplyAppearance()
    {
        ThemeManager.Apply(_s.Theme, _s.FontSize);
        var sc = Math.Clamp(_s.UiScale, 0.7, 2.0);
        RootGrid.LayoutTransform = new ScaleTransform(sc, sc);
    }

    void UpdateThemeButton() => BtnTheme.Content = _s.Theme == "dark" ? "☀" : "🌙";

    void SaveSettingsQuiet()
    {
        try { _s.Save(); }
        catch (Exception ex) { AppLog.Write("Не удалось сохранить настройки", ex); }
    }

    void ToggleTheme()
    {
        _s.Theme = _s.Theme == "dark" ? "light" : "dark";
        ThemeManager.Apply(_s.Theme, _s.FontSize);
        UpdateThemeButton();
        RenderInfo();
        SaveSettingsQuiet();
    }

    void RestoreWindow()
    {
        if (!_s.RememberWindow || _s.WinWidth < 300 || _s.WinHeight < 300) return;

        double vl = SystemParameters.VirtualScreenLeft, vt = SystemParameters.VirtualScreenTop;
        double vw = SystemParameters.VirtualScreenWidth, vh = SystemParameters.VirtualScreenHeight;
        bool fits = _s.WinLeft > vl - 100 && _s.WinTop > vt - 10 &&
                    _s.WinLeft < vl + vw - 150 && _s.WinTop < vt + vh - 100;

        Width = Math.Min(_s.WinWidth, vw);
        Height = Math.Min(_s.WinHeight, vh);
        if (fits)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = _s.WinLeft;
            Top = _s.WinTop;
        }
        if (_s.WinMaximized) WindowState = WindowState.Maximized;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_s.RememberWindow)
        {
            Rect b;
            bool maximized;
            if (_compact)
            {
                b = _normalBounds;
                maximized = _normalState == WindowState.Maximized;
            }
            else
            {
                b = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
                maximized = WindowState == WindowState.Maximized;
            }
            _s.CompactMode = _compact;
            if (_compact)
            {
                _s.CompactLeft = Left;
                _s.CompactTop = Top;
                _s.CompactPosSaved = true;
            }
            if (b.Width >= 300 && b.Height >= 300)
            {
                _s.WinLeft = b.Left;
                _s.WinTop = b.Top;
                _s.WinWidth = b.Width;
                _s.WinHeight = b.Height;
                _s.WinMaximized = maximized;
            }
        }
        SaveSettingsQuiet();
        _rig.Dispose();
    }

    void ConfigureAutoSync()
    {
        _autoSync.Stop();
        if (_s.LogRefreshMinutes > 0 && !_s.Standalone)
        {
            _autoSync.Interval = TimeSpan.FromMinutes(Math.Clamp(_s.LogRefreshMinutes, 1, 720));
            _autoSync.Start();
        }
    }

    void RestoreCompactPosition()
    {
        if (!_s.CompactPosSaved) return;
        double vl = SystemParameters.VirtualScreenLeft, vt = SystemParameters.VirtualScreenTop;
        double vw = SystemParameters.VirtualScreenWidth, vh = SystemParameters.VirtualScreenHeight;
        bool fits = _s.CompactLeft > vl - 100 && _s.CompactTop > vt - 10 &&
                    _s.CompactLeft < vl + vw - 150 && _s.CompactTop < vt + vh - 60;
        if (!fits) return;

        Left = _s.CompactLeft;
        Top = _s.CompactTop;
        if (Left + Width > vl + vw) Left = Math.Max(vl, vl + vw - Width);
    }

    // ---------- компактный режим ----------

    void SetCompact(bool on)
    {
        if (on == _compact) return;
        var hide = new UIElement[] { SpPreset, SpQth, SpGrid, SpPower, SpComment, SpStation, SpManual, SpFollow };

        if (on)
        {
            _normalState = WindowState;
            _normalBounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
            WindowState = WindowState.Normal;
            HeaderBorder.Visibility = Visibility.Collapsed;
            ListsCard.Visibility = Visibility.Collapsed;
            foreach (var el in hide) el.Visibility = Visibility.Collapsed;
            LblCompactClock.Visibility = Visibility.Visible;
            MinWidth = 400;
            MinHeight = 0;
            _compact = true;
            SizeToContent = SizeToContent.Height;
            FitCompactWidth();
            Topmost = true;
        }
        else
        {
            SizeToContent = SizeToContent.Manual;
            HeaderBorder.Visibility = Visibility.Visible;
            ListsCard.Visibility = Visibility.Visible;
            foreach (var el in hide) el.Visibility = Visibility.Visible;
            LblCompactClock.Visibility = Visibility.Collapsed;
            MinWidth = 940;
            MinHeight = 640;
            Topmost = false;
            Left = _normalBounds.Left;
            Top = _normalBounds.Top;
            Width = _normalBounds.Width;
            Height = _normalBounds.Height;
            WindowState = _normalState;
        }
        _compact = on;
        ChkCompact.IsChecked = on;
        TxtCall.Focus();
    }

    /// <summary>Ширина компактного окна считается по ширине элементов в строке полей.</summary>
    void FitCompactWidth()
    {
        if (!_compact) return;
        FieldsPanel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double w = FieldsPanel.DesiredSize.Width
                   + 32    // поля внутри карточки
                   + 32    // отступы вокруг карточки
                   + 16;   // рамка окна
        w *= Math.Clamp(_s.UiScale, 0.7, 2.0);
        Width = Math.Clamp(w, 520, SystemParameters.WorkArea.Width);
    }

    // ---------- вспомогательное ----------

    void SetStatus(string msg) => LblStatus.Text = $"{DateTime.Now:HH:mm:ss}   {Loc.T(msg)}";

    void UpdateClock()
    {
        var now = DateTime.UtcNow;
        LblClock.Text = now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        LblCompactClock.Text = "UTC " + LblClock.Text;
        LblDate.Text = now.ToString("dddd, d MMMM yyyy", Loc.Culture);

        var local = DateTime.Now;
        var off = TimeZoneInfo.Local.GetUtcOffset(local);
        LblLocal.Text = local.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        var sign = off < TimeSpan.Zero ? "-" : "+";
        var offText = off.Duration().ToString(@"hh\:mm");
        var dayText = local.ToString("d MMMM", Loc.Culture);
        LblLocalInfo.Text = dayText + ", UTC" + sign + offText;

        if (ChkManual.IsChecked != true)
        {
            TxtDate.Text = now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            TxtTime.Text = now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        }

        // раз в минуту обновляем подсказки (положение Солнца, местное время корреспондента)
        if (now.Second == 0 && TxtCall.Text.Length >= 3) RenderInfo();
    }

    static double ParseFreq(string text)
    {
        text = text.Trim().Replace(',', '.');
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v))
        {
            if (v >= 1_000_000) v /= 1_000_000; // введено в Гц
            return v;
        }
        return 0;
    }

    (string Sent, string Rcvd) RstFor(string mode)
    {
        var m = _s.Modes.FirstOrDefault(x => x.Name.Equals(mode, StringComparison.OrdinalIgnoreCase));
        return m == null ? ("59", "59") : (m.RstSent, m.RstRcvd);
    }

    static (string Mode, string Sub) SplitMode(string m) => m switch
    {
        "FT4" => ("MFSK", "FT4"),
        "JS8" => ("MFSK", "JS8"),
        "PSK31" => ("PSK", "PSK31"),
        _ => (m, "")
    };

    void ApplyModesList()
    {
        var cur = CmbMode.SelectedItem as string;
        var names = _s.Modes.Select(m => m.Name).Where(n => n != "").ToList();
        if (names.Count == 0)
        {
            _s.Modes = AppSettings.DefaultModes();
            names = _s.Modes.Select(m => m.Name).ToList();
        }
        _fillingModes = true;
        CmbMode.ItemsSource = names;
        CmbMode.SelectedItem = cur != null && names.Contains(cur) ? cur : names[0];
        _fillingModes = false;
    }

    void ApplyPresets()
    {
        CmbPreset.ItemsSource = _s.Presets.Where(p => p.FreqMHz != "").ToList();
        CmbPreset.SelectedIndex = -1;
    }

    // ---------- обновления программы ----------

    async Task CheckUpdatesAsync(bool manual)
    {
        if (string.IsNullOrWhiteSpace(_s.UpdateUrl)) return;
        var today = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (!manual && _s.LastUpdateCheckDay == today) return;

        var r = await Updater.CheckAsync(_s.UpdateUrl.Trim());
        _s.LastUpdateCheckDay = today;
        SaveSettingsQuiet();

        if (!r.Ok)
        {
            AppLog.Write("Проверка обновлений: " + r.Message);
            return;
        }
        if (r.Info == null) return;

        SetStatus($"Доступна новая версия {r.Info.Version}");
        var notes = r.Info.Notes.Length > 600 ? r.Info.Notes[..600] + "…" : r.Info.Notes;
        var ask = MessageBox.Show(
            $"Доступна версия {r.Info.Version} (у вас {Updater.CurrentText}).\n\n{notes}\n\nОткрыть страницу загрузки?",
            "Обновление WavelogDesk", MessageBoxButton.YesNo, MessageBoxImage.Information);
        if (ask == MessageBoxResult.Yes && r.Info.Url != "") Shell.Open(r.Info.Url);
    }

    void Hyperlink_RequestNavigate(object sender, RequestNavigateEventArgs e)
    {
        Shell.Open(e.Uri.AbsoluteUri);
        e.Handled = true;
    }

    // ---------- кнопки / настройки ----------

    void BtnSettings_Click(object sender, RoutedEventArgs e) => OpenSettings();
    void BtnTheme_Click(object sender, RoutedEventArgs e) => ToggleTheme();
    async void BtnLog_Click(object sender, RoutedEventArgs e) => await LogAsync();
    void BtnClear_Click(object sender, RoutedEventArgs e) => ClearForm();
    async void BtnFlush_Click(object sender, RoutedEventArgs e) => await FlushQueueAsync(true);
    async void BtnSync_Click(object sender, RoutedEventArgs e) => await SyncLogAsync(false, true);
    async void BtnFullSync_Click(object sender, RoutedEventArgs e) => await SyncLogAsync(true, true);
    void BtnExport_Click(object sender, RoutedEventArgs e) => ExportLog();
    async void BtnEdit_Click(object sender, RoutedEventArgs e) => await EditSelectedAsync();
    async void BtnDelete_Click(object sender, RoutedEventArgs e) => await DeleteSelectedAsync();

    void OpenSettings()
    {
        var w = new SettingsWindow(_s) { Owner = this };
        if (w.ShowDialog() != true) return;

        try { _s.Save(); }
        catch (Exception ex)
        {
            AppLog.Write("Не удалось сохранить настройки", ex);
            MessageBox.Show("Не удалось сохранить настройки: " + ex.Message, "Настройки");
        }

        AutoStart.Set(_s.AutoStart);
        _ = EnsureCitiesAsync();
        ApplyAppearance();
        UpdateThemeButton();
        ApplyModesList();
        ApplyPresets();
        ConfigureAutoSync();
        ApplyModeUi();
        LoadContest();
        ApplyContestUi();
        LoadLogCache();
        _ = EnsureCtyAsync();
        _lastLookup = "";
        _lastPushKey = "";
        SetStatus("Настройки сохранены");
        _ = SyncLogAsync(false, false);
    }
}
