using System.Globalization;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace WavelogDesk;

public partial class SettingsWindow : Window
{
    List<(string Code, string Name)> _langs = new();
    readonly AppSettings _s;
    List<StationItem> _stations;
    readonly (TextBox Box, string Id)[] _hk;
    bool _resetContest;

    static readonly string[] Scales = { "80%", "90%", "100%", "110%", "125%", "150%", "175%" };
    static readonly string[] Fonts = { "12", "13", "14", "15", "16", "18", "20" };

    static readonly KeyValuePair<string, string>[] WorkModes =
    {
        new(Loc.T("С Wavelog: связи уходят на сервер, журнал загружается оттуда"), "wavelog"),
        new(Loc.T("Автономный: журнал хранится на этом компьютере, Wavelog не нужен"), "standalone"),
    };

    static readonly KeyValuePair<string, string>[] Exchanges =
    {
        new(Loc.T("Серийный номер (001, 002…)"), "serial"),
        new(Loc.T("Текстовый обмен (зона, область…)"), "text"),
    };

    static readonly KeyValuePair<string, string>[] Mults =
    {
        new(Loc.T("Без множителей"), "none"),
        new("DXCC", "dxcc"),
        new(Loc.T("DXCC на каждом диапазоне"), "dxcc_band"),
        new(Loc.T("Зона CQ"), "cqz"),
        new(Loc.T("Зона CQ на каждом диапазоне"), "cqz_band"),
        new(Loc.T("Поле локатора (2 знака)"), "grid2"),
        new(Loc.T("Квадрат локатора (4 знака)"), "grid4"),
    };

    List<LocalStation> _stns = new();
    string _curStn = "1";
    bool _loadingStn;

    LocalStation CurStn => _stns.First(x => x.Id == _curStn);

    void BindLocalStations()
    {
        _loadingStn = true;
        CmbLocalStn.ItemsSource = null;
        CmbLocalStn.ItemsSource = _stns;
        CmbLocalStn.SelectedValue = _curStn;
        _loadingStn = false;
        LoadStnFields();
    }

    void LoadStnFields()
    {
        var st = CurStn;
        TxtStnTitle.Text = st.Title;
        TxtMyCall.Text = st.Call;
        TxtOwnGrid.Text = st.Grid;
        TxtMyName.Text = st.Name;
        TxtMyQth.Text = st.Qth;
        TxtMyRig.Text = st.Rig;
        TxtMyAnt.Text = st.Antenna;
    }

    void CommitStnFields()
    {
        var st = CurStn;
        st.Title = TxtStnTitle.Text.Trim();
        st.Call = TxtMyCall.Text.Trim().ToUpperInvariant();
        st.Grid = TxtOwnGrid.Text.Trim().ToUpperInvariant();
        st.Name = TxtMyName.Text.Trim();
        st.Qth = TxtMyQth.Text.Trim();
        st.Rig = TxtMyRig.Text.Trim();
        st.Antenna = TxtMyAnt.Text.Trim();
    }

    void CmbLocalStn_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingStn || CmbLocalStn.SelectedValue is not string id || id == _curStn) return;
        CommitStnFields();
        _curStn = id;
        LoadStnFields();
    }

    void BtnStnNew_Click(object sender, RoutedEventArgs e)
    {
        CommitStnFields();
        var copy = CurStn.Clone();
        int next = _stns.Select(x => int.TryParse(x.Id, out var n) ? n : 0).DefaultIfEmpty(0).Max() + 1;
        copy.Id = next.ToString();
        copy.Title = (copy.Call + " #" + next).Trim();   // своё имя, чтобы профили в списке различались
        _stns.Add(copy);
        _curStn = copy.Id;
        BindLocalStations();
        TxtStnTitle.Focus();
        TxtStnTitle.SelectAll();
    }

    void BtnStnDel_Click(object sender, RoutedEventArgs e)
    {
        if (_stns.Count <= 1)
        {
            MessageBox.Show("Нельзя удалить единственный профиль.", "Настройки");
            return;
        }
        var st = CurStn;
        if (MessageBox.Show($"Удалить профиль «{st.Display}»?\nСвязи, сделанные на нём, останутся в журнале.",
                "Профиль станции", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        _stns.Remove(st);
        _curStn = _stns[0].Id;
        BindLocalStations();
    }

    public SettingsWindow(AppSettings s)
    {
        InitializeComponent();
        _s = s;
        _stations = new List<StationItem>(s.Stations);

        InputFilter.Attach(TxtTimeout, false);
        InputFilter.Attach(TxtRefresh, false);
        InputFilter.Attach(TxtPower, false);
        InputFilter.Attach(TxtPort, false);
        InputFilter.Attach(TxtContestPoints, false);
        InputFilter.Attach(TxtContestSerial, false);
        CallsignInput.Attach(TxtMyCall);

        // Режим и станция
        CtyDb.LoadCached();
        CmbWorkMode.ItemsSource = WorkModes;
        CmbWorkMode.SelectedValue = s.Standalone ? "standalone" : "wavelog";
        s.EnsureLocalStations();
        _stns = s.LocalStations.Select(x => x.Clone()).ToList();
        _curStn = s.ActiveLocalStationId;
        BindLocalStations();
        TxtLogPath.Text = s.LogPath;
        TxtHqUser.Text = s.HamQthUser;
        PwdHq.Password = s.HamQthPass;
        TxtCtyUrl.Text = s.CtyUrl;
        LblCty.Text = CtyDb.StatusText;
        ApplyWorkMode();

        // Wavelog
        TxtUrl.Text = s.Url;
        TxtKey.Text = s.ApiKey;
        TxtV2.Text = s.ApiV2Token;
        TxtTimeout.Text = s.TimeoutSec.ToString();
        TxtRefresh.Text = s.LogRefreshMinutes.ToString();
        TxtPower.Text = s.DefaultPower.ToString();
        BindStations(s.StationProfileId);
        TxtUrl.TextChanged += (_, _) => UpdateUploadPanel();
        TxtKey.TextChanged += (_, _) => UpdateUploadPanel();
        UpdateUploadPanel();

        // Вид
        CmbTheme.ItemsSource = new[] { Loc.T("Светлая"), Loc.T("Тёмная") };
        _langs = new List<(string Code, string Name)> { ("auto", "Auto / Авто"), ("ru", "Русский") };
        _langs.AddRange(Loc.Available().Where(l => l.Code != "ru"));
        CmbLang.ItemsSource = _langs.Select(l => l.Name).ToList();
        var li = _langs.FindIndex(l => l.Code == s.Language);
        CmbLang.SelectedIndex = li >= 0 ? li : 0;
        CmbTheme.SelectedIndex = s.Theme == "dark" ? 1 : 0;

        CmbScale.ItemsSource = Scales;
        var pct = ((int)Math.Round(s.UiScale * 100)).ToString() + "%";
        CmbScale.SelectedItem = Scales.Contains(pct) ? pct : "100%";

        CmbFont.ItemsSource = Fonts;
        CmbFont.SelectedItem = Fonts.Contains(s.FontSize.ToString()) ? s.FontSize.ToString() : "14";

        // Режимы и частоты
        FillLists(s.Modes, s.Presets);

        // Горячие клавиши
        _hk = new[]
        {
            (HkLog, "log"), (HkClear, "clear"), (HkFocus, "focus"), (HkSync, "sync"),
            (HkExport, "export"), (HkSettings, "settings"), (HkTheme, "theme"), (HkCompact, "compact")
        };
        foreach (var (box, id) in _hk)
        {
            box.Text = s.Hk(id);
            box.PreviewKeyDown += Hk_PreviewKeyDown;
        }

        // Шаблоны и звук
        TxtTemplates.Text = string.Join(Environment.NewLine, s.Templates.Select(t =>
            $"{t.Key} | {(t.RstSent == "" ? "-" : t.RstSent)} | {(t.RstRcvd == "" ? "-" : t.RstRcvd)} | {t.Comment}"));
        ChkSoundDxcc.IsChecked = s.SoundNewDxcc;
        ChkSoundDupe.IsChecked = s.SoundDupe;

        // Контест
        TxtContestId.Text = s.ContestId;
        CmbExchange.ItemsSource = Exchanges;
        CmbExchange.SelectedValue = s.ContestExchange;
        if (CmbExchange.SelectedIndex < 0) CmbExchange.SelectedIndex = 0;
        CmbMult.ItemsSource = Mults;
        CmbMult.SelectedValue = s.ContestMult;
        if (CmbMult.SelectedIndex < 0) CmbMult.SelectedIndex = 2;
        TxtContestPoints.Text = s.ContestPoints.ToString();
        TxtContestSerial.Text = s.ContestStartSerial.ToString();
        ChkContestDupeMode.IsChecked = s.ContestDupeByMode;

        // Система
        ChkRig.IsChecked = s.RigEnabled;
        TxtHost.Text = s.RigHost;
        TxtPort.Text = s.RigPort.ToString();
        ChkPush.IsChecked = s.PushRadio;
        TxtRadio.Text = s.RadioName;
        ChkAuto.IsChecked = s.AutoStart;
        ChkRemember.IsChecked = s.RememberWindow;

        // Сервис
        ChkCityLookup.IsChecked = s.CityLookup;
        TxtUpdateUrl.Text = s.UpdateUrl;
        LblVersion.Text = $"WavelogDesk {Updater.CurrentText}. Данные программы: {AppSettings.Dir}";
    }

    // ---------- режим работы ----------

    bool IsStandalone => CmbWorkMode.SelectedValue as string == "standalone";

    void ApplyWorkMode()
    {
        bool sa = IsStandalone;
        PnlSa1.Visibility = PnlSa2.Visibility = sa ? Visibility.Visible : Visibility.Collapsed;
        TabWavelog.Visibility = sa ? Visibility.Collapsed : Visibility.Visible;
        if (PnlUpload != null && TxtUrl != null && TxtKey != null) UpdateUploadPanel();
        LblModeHint.Text = sa
            ? "Журнал ведётся в локальной базе на этом компьютере. Адрес Wavelog и ключи не нужны; позже его можно выгрузить кнопкой «Экспорт» или перенести в Wavelog кнопкой на этой вкладке (в режиме «С Wavelog»)."
            : "Связи отправляются на сервер Wavelog (вкладка «Wavelog»), журнал подгружается оттуда.";
    }

    void CmbWorkMode_SelectionChanged(object sender, SelectionChangedEventArgs e) => ApplyWorkMode();

    async void BtnHqTest_Click(object sender, RoutedEventArgs e)
    {
        var u = TxtHqUser.Text.Trim();
        if (u == "" || PwdHq.Password == "")
        {
            LblHq.Text = "Введите логин и пароль HamQTH.";
            return;
        }
        BtnHqTest.IsEnabled = false;
        LblHq.Text = "Проверяю…";
        var (ok, msg) = await HamQth.LoginAsync(u, PwdHq.Password);
        LblHq.Text = ok ? "Подключение работает." : msg;
        BtnHqTest.IsEnabled = true;
    }

    // ---------- перенос локального журнала в Wavelog ----------

    bool _uploading;

    void UpdateUploadPanel()
    {
        bool connected = !IsStandalone && TxtUrl.Text.Trim() != "" && TxtKey.Text.Trim() != "";
        int n = connected ? LocalLog.CountIn(LocalLog.Resolve(TxtLogPath.Text)) : 0;
        PnlUpload.Visibility = connected && n > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (PnlUpload.Visibility == Visibility.Visible && !_uploading)
            LblUpload.Text = $"В локальном журнале {n} связей. Кнопка отправит их на сервер Wavelog в выбранный профиль станции (вкладка «Wavelog»). " +
                             "Связи, которые уже есть на сервере, Wavelog пропустит сам; отправленные ранее программа запоминает и повторно не шлёт.";
    }

    async void BtnUpload_Click(object sender, RoutedEventArgs e)
    {
        if (_uploading) return;
        var path = LocalLog.Resolve(TxtLogPath.Text);
        var tmp = new AppSettings
        {
            Url = TxtUrl.Text.Trim(),
            ApiKey = TxtKey.Text.Trim(),
            TimeoutSec = ParseInt(TxtTimeout.Text, 30, 5, 300)
        };
        var stationId = CmbStation.SelectedValue as string ?? _s.StationProfileId;
        bool all = ChkUploadAll.IsChecked == true;

        var log = new LocalLog();
        List<(string Id, string Adif)> items;
        try
        {
            log.Open(path);
            items = log.ForUpload("", !all);
        }
        catch (Exception ex)
        {
            AppLog.Write("Не удалось открыть локальный журнал для загрузки", ex);
            MessageBox.Show(this, ex.Message, "Загрузка в Wavelog", MessageBoxButton.OK, MessageBoxImage.Warning);
            log.Close();
            return;
        }
        if (items.Count == 0)
        {
            log.Close();
            MessageBox.Show(this, "Все связи уже отправлены. Отметьте «Отправить заново…», если нужно повторить.", "Загрузка в Wavelog");
            return;
        }

        var ask = MessageBox.Show(this,
            $"Отправить {items.Count} связей на {tmp.Url} (профиль станции {stationId})?",
            "Загрузка в Wavelog", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (ask != MessageBoxResult.Yes) { log.Close(); return; }

        _uploading = true;
        BtnUpload.IsEnabled = false;
        var client = new WavelogClient(tmp);
        int sent = 0, dup = 0, failed = 0, done = 0;
        string lastError = "";
        bool stop = false;
        const int batch = 25;

        try
        {
            for (int i = 0; i < items.Count && !stop; i += batch)
            {
                var chunk = items.Skip(i).Take(batch).ToList();
                LblUploadState.Text = $"Отправляю… {done} из {items.Count}";

                var res = await client.SendQsoAsync(Adif.Header() + string.Concat(chunk.Select(x => x.Adif + "\n")), stationId);
                if (res.State == SendState.Ok)
                {
                    sent += chunk.Count;
                    log.SetFlag(chunk.Select(x => x.Id), "APP_WAVELOGDESK_UP", "1");
                }
                else if (res.State == SendState.NetworkError)
                {
                    lastError = res.Message; stop = true;
                    break;
                }
                else
                {
                    // пачку отклонили (например, в ней есть дубли): отправляем по одной, чтобы понять, какая именно связь не прошла
                    foreach (var one in chunk)
                    {
                        var r1 = await client.SendQsoAsync(Adif.Header() + one.Adif + "\n", stationId);
                        if (r1.State == SendState.Ok)
                        {
                            sent++;
                            log.SetFlag(new[] { one.Id }, "APP_WAVELOGDESK_UP", "1");
                        }
                        else if (r1.State == SendState.Rejected && r1.Message.Contains("uplicate", StringComparison.OrdinalIgnoreCase))
                        {
                            dup++;
                            log.SetFlag(new[] { one.Id }, "APP_WAVELOGDESK_UP", "1");
                        }
                        else if (r1.State == SendState.NetworkError)
                        {
                            lastError = r1.Message; stop = true;
                            break;
                        }
                        else
                        {
                            failed++;
                            lastError = r1.Message;
                        }
                    }
                }
                done = Math.Min(items.Count, i + chunk.Count);
            }
        }
        catch (Exception ex)
        {
            AppLog.Write("Ошибка загрузки журнала в Wavelog", ex);
            lastError = ex.Message;
        }
        finally
        {
            log.Close();
            _uploading = false;
            BtnUpload.IsEnabled = true;
        }

        var msg = $"Отправлено: {sent}. Уже было на сервере: {dup}. Не принято: {failed}.";
        if (stop) msg += $"\nЗагрузка прервана: нет связи с Wavelog ({lastError}). Повторите позже — отправленные связи повторно не уйдут.";
        else if (failed > 0) msg += $"\nПоследняя ошибка: {lastError}";
        LblUploadState.Text = msg.Replace("\n", " ");
        MessageBox.Show(this, msg, "Загрузка в Wavelog");
    }

    void BtnLogBrowse_Click(object sender, RoutedEventArgs e)
    {
        var cur = LocalLog.Resolve(TxtLogPath.Text);
        var dlg = new SaveFileDialog
        {
            Title = Loc.T("Файл базы журнала (выберите существующий или введите имя нового)"),
            Filter = Loc.T("База журнала (*.db)|*.db|Все файлы (*.*)|*.*"),
            DefaultExt = "db",
            AddExtension = true,
            OverwritePrompt = false,
            CheckPathExists = true,
            FileName = Path.GetFileName(cur),
            InitialDirectory = Path.GetDirectoryName(cur) ?? ""
        };
        if (dlg.ShowDialog(this) == true) TxtLogPath.Text = dlg.FileName;
    }

    async void BtnCtyUpdate_Click(object sender, RoutedEventArgs e)
    {
        BtnCtyUpdate.IsEnabled = false;
        LblCty.Text = "Скачиваю…";
        var r = await CtyDb.EnsureAsync(TxtCtyUrl.Text.Trim(), force: true);
        LblCty.Text = r.Ok
            ? (r.Message != "" ? r.Message + "\n" : "") + CtyDb.StatusText
            : "Не удалось скачать: " + r.Message + ". Скачайте cty.dat вручную и выберите файл кнопкой «Выбрать файл».";
        BtnCtyUpdate.IsEnabled = true;
    }

    void BtnCtyFile_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = Loc.T("Файл cty.dat (или zip с ним)"),
            Filter = Loc.T("cty.dat и архивы (*.dat;*.zip)|*.dat;*.zip|Все файлы (*.*)|*.*")
        };
        if (dlg.ShowDialog(this) != true) return;

        var r = CtyDb.ImportFile(dlg.FileName);
        LblCty.Text = r.Ok ? CtyDb.StatusText : r.Message;
    }

    // ---------- станции ----------

    void BindStations(string selectedId)
    {
        if (_stations.Count == 0)
            _stations.Add(new StationItem { Id = selectedId, Display = "Профиль " + selectedId });
        CmbStation.ItemsSource = null;
        CmbStation.ItemsSource = _stations;
        CmbStation.SelectedValue = selectedId;
        if (CmbStation.SelectedIndex < 0) CmbStation.SelectedIndex = 0;
    }

    async void BtnTest_Click(object sender, RoutedEventArgs e)
    {
        var tmp = new AppSettings
        {
            Url = TxtUrl.Text,
            ApiKey = TxtKey.Text.Trim(),
            TimeoutSec = ParseInt(TxtTimeout.Text, 30, 5, 300)
        };
        if (tmp.Url.Trim() == "" || tmp.ApiKey == "")
        {
            LblTest.Text = "Укажите адрес и API-ключ.";
            return;
        }

        BtnTest.IsEnabled = false;
        LblTest.Text = "Проверяю...";
        var (ok, msg, list) = await new WavelogClient(tmp).StationsAsync();
        LblTest.Text = msg;
        BtnTest.IsEnabled = true;

        if (ok)
        {
            var cur = CmbStation.SelectedValue as string ?? _s.StationProfileId;
            if (!list.Any(x => x.Id == cur))
                cur = (list.FirstOrDefault(x => x.Active) ?? list[0]).Id;
            _stations = list;
            BindStations(cur);
        }
    }

    async void BtnTestV2_Click(object sender, RoutedEventArgs e)
    {
        var tmp = new AppSettings
        {
            Url = TxtUrl.Text,
            ApiV2Token = TxtV2.Text.Trim(),
            TimeoutSec = ParseInt(TxtTimeout.Text, 30, 5, 300)
        };
        if (tmp.Url.Trim() == "") { LblTestV2.Text = "Сначала укажите адрес Wavelog."; return; }

        BtnTestV2.IsEnabled = false;
        LblTestV2.Text = "Проверяю...";
        var (_, msg) = await new WavelogClient(tmp).TestV2Async();
        LblTestV2.Text = msg;
        BtnTestV2.IsEnabled = true;
    }

    // ---------- режимы и частоты ----------

    void FillLists(List<ModeItem> modes, List<FreqPreset> presets)
    {
        TxtModes.Text = string.Join(Environment.NewLine,
            modes.Select(m => $"{m.Name} {m.RstSent} {m.RstRcvd}"));
        TxtPresets.Text = string.Join(Environment.NewLine,
            presets.Select(p => $"{p.FreqMHz} {(p.Mode == "" ? "-" : p.Mode)} {p.Name}".Trim()));
    }

    void BtnResetLists_Click(object sender, RoutedEventArgs e) =>
        FillLists(AppSettings.DefaultModes(), AppSettings.DefaultPresets());

    static List<ModeItem> ParseModes(string text)
    {
        var list = new List<ModeItem>();
        foreach (var line in text.Split('\n'))
        {
            var p = line.Trim().Split(new[] { ' ', '\t', ';' }, StringSplitOptions.RemoveEmptyEntries);
            if (p.Length == 0) continue;
            var sent = p.Length > 1 ? p[1] : "59";
            list.Add(new ModeItem
            {
                Name = p[0].ToUpperInvariant(),
                RstSent = sent,
                RstRcvd = p.Length > 2 ? p[2] : sent
            });
        }
        return list;
    }

    static List<FreqPreset> ParsePresets(string text)
    {
        var list = new List<FreqPreset>();
        foreach (var line in text.Split('\n'))
        {
            var t = line.Trim();
            if (t == "") continue;
            var p = t.Split(new[] { ' ', '\t' }, 3, StringSplitOptions.RemoveEmptyEntries);
            var freq = p[0].Replace(',', '.');
            if (!double.TryParse(freq, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) || f <= 0) continue;
            list.Add(new FreqPreset
            {
                FreqMHz = freq,
                Mode = p.Length > 1 && p[1] != "-" ? p[1].ToUpperInvariant() : "",
                Name = p.Length > 2 ? p[2].Trim() : ""
            });
        }
        return list;
    }

    // ---------- шаблоны ----------

    static string Dash(string s) => s == "-" ? "" : s;

    static List<TemplateItem> ParseTemplates(string text)
    {
        var list = new List<TemplateItem>();
        foreach (var line in text.Split('\n'))
        {
            var t = line.Trim();
            if (t == "") continue;
            var p = t.Split('|', 4);
            if (!HotkeyUtil.TryParse(p[0].Trim(), out var mods, out var key)) continue;
            list.Add(new TemplateItem
            {
                Key = HotkeyUtil.Format(mods, key),
                RstSent = p.Length > 1 ? Dash(p[1].Trim()) : "",
                RstRcvd = p.Length > 2 ? Dash(p[2].Trim()) : "",
                Comment = p.Length > 3 ? p[3].Trim() : ""
            });
        }
        return list;
    }

    // ---------- горячие клавиши ----------

    void Hk_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Tab) return; // Tab оставляем для перехода по полям

        e.Handled = true;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or
            Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin or
            Key.None or Key.DeadCharProcessed or Key.ImeProcessed)
            return;

        var tb = (TextBox)sender;
        if (key == Key.Back && Keyboard.Modifiers == ModifierKeys.None)
        {
            tb.Text = "";
            return;
        }
        tb.Text = HotkeyUtil.Format(Keyboard.Modifiers, key);
    }

    void BtnResetHk_Click(object sender, RoutedEventArgs e)
    {
        var def = AppSettings.DefaultHotkeys();
        foreach (var (box, id) in _hk) box.Text = def.TryGetValue(id, out var v) ? v : "";
    }

    // ---------- контест ----------

    void BtnContestReset_Click(object sender, RoutedEventArgs e)
    {
        var ask = MessageBox.Show(
            "Начать счёт контеста заново (счёт, множители и номера считаются только по связям, сделанным с этого момента)?\n\nСвязи в журнале не удаляются.",
            "Новый контест", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (ask != MessageBoxResult.Yes) return;
        _resetContest = true;
        LblContestReset.Text = "Сброс будет выполнен после нажатия «Сохранить».";
    }

    // ---------- сервис ----------

    async void BtnCheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        var url = TxtUpdateUrl.Text.Trim();
        if (url == "") { LblUpdate.Text = "Укажите адрес для проверки."; return; }

        BtnCheckUpdate.IsEnabled = false;
        LblUpdate.Text = "Проверяю...";
        var r = await Updater.CheckAsync(url);
        BtnCheckUpdate.IsEnabled = true;
        LblUpdate.Text = r.Message;

        if (r.Ok && r.Info != null && r.Info.Url != "")
        {
            var ask = MessageBox.Show($"Доступна версия {r.Info.Version}. Открыть страницу загрузки?",
                "Обновление", MessageBoxButton.YesNo, MessageBoxImage.Information);
            if (ask == MessageBoxResult.Yes) Shell.Open(r.Info.Url);
        }
    }

    void BtnOpenLogs_Click(object sender, RoutedEventArgs e) => Shell.OpenFolder(AppLog.DirPath);
    void BtnOpenData_Click(object sender, RoutedEventArgs e) => Shell.OpenFolder(AppSettings.Dir);

    // ---------- сохранение ----------

    static int ParseInt(string text, int fallback, int min, int max) =>
        int.TryParse(text.Trim(), out var v) ? Math.Clamp(v, min, max) : fallback;

    void BtnOk_Click(object sender, RoutedEventArgs e)
    {
        bool sa = IsStandalone;
        var own = TxtOwnGrid.Text.Trim();
        var myCall = TxtMyCall.Text.Trim().ToUpperInvariant();

        if (sa)
        {
            if (myCall.Length < 3 || !myCall.All(c => char.IsAsciiLetterOrDigit(c) || c == '/') ||
                !myCall.Any(char.IsAsciiDigit) || !myCall.Any(char.IsAsciiLetter))
            {
                MessageBox.Show("Укажите свой позывной латиницей, например UK8APK.", "Настройки");
                return;
            }
            if (own.Length < 4 || !Geo.TryGrid(own, out _, out _))
            {
                MessageBox.Show("Укажите свой локатор (4 или 6 знаков), например MN41 или MN41ab. Без него не считаются азимут, расстояние и карта.", "Настройки");
                return;
            }
        }
        else if (TxtUrl.Text.Trim() == "" || TxtKey.Text.Trim() == "")
        {
            MessageBox.Show("Укажите адрес Wavelog и API-ключ.", "Настройки");
            return;
        }

        if (own != "" && !Geo.TryGrid(own, out _, out _))
        {
            MessageBox.Show("Неверный локатор. Пример: MM41 или MM41ab.", "Настройки");
            return;
        }

        var modes = ParseModes(TxtModes.Text);
        if (modes.Count == 0)
        {
            MessageBox.Show("В списке режимов должен быть хотя бы один режим.", "Режимы");
            return;
        }

        var templates = ParseTemplates(TxtTemplates.Text);

        // горячие клавиши и клавиши шаблонов: без повторов
        var used = new Dictionary<string, string>();
        foreach (var (box, id) in _hk)
        {
            var spec = box.Text.Trim();
            if (spec == "") continue;
            if (used.ContainsKey(spec))
            {
                MessageBox.Show($"Сочетание {spec} назначено сразу на два действия. Выберите разные.", "Горячие клавиши");
                return;
            }
            used[spec] = id;
        }
        foreach (var t in templates)
        {
            if (used.ContainsKey(t.Key))
            {
                MessageBox.Show($"Клавиша шаблона {t.Key} уже занята другим действием или шаблоном.", "Шаблоны");
                return;
            }
            used[t.Key] = "template";
        }

        _s.Standalone = sa;
        CommitStnFields();
        _s.LocalStations = _stns;
        _s.ActiveLocalStationId = _curStn;
        _s.ApplyActiveStation();
        _s.LogPath = TxtLogPath.Text.Trim();
        _s.HamQthUser = TxtHqUser.Text.Trim();
        _s.HamQthPass = PwdHq.Password;
        _s.CtyUrl = TxtCtyUrl.Text.Trim();

        _s.Url = TxtUrl.Text.Trim();
        _s.ApiKey = TxtKey.Text.Trim();
        _s.ApiV2Token = TxtV2.Text.Trim();
        _s.Stations = _stations;
        _s.StationProfileId = CmbStation.SelectedValue as string ?? "1";
        _s.TimeoutSec = ParseInt(TxtTimeout.Text, 30, 5, 300);
        _s.LogRefreshMinutes = ParseInt(TxtRefresh.Text, 10, 0, 720);
        _s.DefaultPower = ParseInt(TxtPower.Text, 100, 0, 10000);

        _s.Theme = CmbTheme.SelectedIndex == 1 ? "dark" : "light";
        var newLang = CmbLang.SelectedIndex >= 0 && CmbLang.SelectedIndex < _langs.Count ? _langs[CmbLang.SelectedIndex].Code : "auto";
        if (newLang != _s.Language)
        {
            _s.Language = newLang;
            System.Windows.MessageBox.Show(this, "Язык интерфейса изменится после перезапуска программы.\nThe interface language will change after the program is restarted.",
                "WavelogDesk", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        var scaleText = (CmbScale.SelectedItem as string ?? "100%").TrimEnd('%');
        _s.UiScale = double.TryParse(scaleText, NumberStyles.Float, CultureInfo.InvariantCulture, out var sc)
            ? Math.Clamp(sc / 100.0, 0.7, 2.0) : 1.0;
        _s.FontSize = int.TryParse(CmbFont.SelectedItem as string, out var fs) ? Math.Clamp(fs, 10, 22) : 14;

        _s.Modes = modes;
        _s.Presets = ParsePresets(TxtPresets.Text);
        _s.Templates = templates;
        _s.SoundNewDxcc = ChkSoundDxcc.IsChecked == true;
        _s.SoundDupe = ChkSoundDupe.IsChecked == true;

        var hk = new Dictionary<string, string>();
        foreach (var (box, id) in _hk) hk[id] = box.Text.Trim();
        _s.Hotkeys = hk;

        _s.ContestId = TxtContestId.Text.Trim().Replace(" ", "").ToUpperInvariant();
        _s.ContestExchange = CmbExchange.SelectedValue as string ?? "serial";
        _s.ContestMult = CmbMult.SelectedValue as string ?? "dxcc_band";
        _s.ContestPoints = ParseInt(TxtContestPoints.Text, 1, 0, 1000);
        _s.ContestStartSerial = ParseInt(TxtContestSerial.Text, 1, 1, 99999);
        _s.ContestDupeByMode = ChkContestDupeMode.IsChecked == true;
        if (_resetContest)
        {
            ContestState.Delete();
            _s.ContestSince = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        }

        _s.RigEnabled = ChkRig.IsChecked == true;
        _s.RigHost = TxtHost.Text.Trim() == "" ? "127.0.0.1" : TxtHost.Text.Trim();
        _s.RigPort = ParseInt(TxtPort.Text, 4532, 1, 65535);
        _s.PushRadio = ChkPush.IsChecked == true;
        _s.RadioName = TxtRadio.Text.Trim() == "" ? "WavelogDesk" : TxtRadio.Text.Trim();
        _s.AutoStart = ChkAuto.IsChecked == true;
        _s.RememberWindow = ChkRemember.IsChecked == true;

        _s.OwnGrid = own.ToUpperInvariant();
        _s.CityLookup = ChkCityLookup.IsChecked == true;
        _s.UpdateUrl = TxtUpdateUrl.Text.Trim();

        DialogResult = true;
    }
}
