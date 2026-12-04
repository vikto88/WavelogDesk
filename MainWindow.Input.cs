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

/// <summary>Главное окно: поля ввода, подсказки по позывному (дубли, азимут, новое DXCC), множители.</summary>
public partial class MainWindow
{
    // ---------- реакции на поля ----------

    void OnCallChanged()
    {
        if (TxtCall.Text.Length > 0 && _start == null) _start = DateTime.UtcNow;
        if (TxtCall.Text.Length == 0)
        {
            _start = null;
            _lastLookup = "";
            _info = null;
            _dupeSoundFor = "";
        }
        if (_s.Standalone && Configured)
        {
            // автономный режим: страна и прошлые связи определяются мгновенно, без сети
            var c = TxtCall.Text.Trim().ToUpperInvariant();
            if (c.Length >= 3) { _info = LocalLookup(c); _infoCall = c; }
        }
        _lookupStatus = _s.Standalone && !CtyDb.Loaded && TxtCall.Text.Trim().Length >= 3 ? NoCtyText : "";
        RenderInfo();
    }

    void UpdateBand()
    {
        TxtBand.Text = Bands.Find(ParseFreq(TxtFreq.Text));
        RenderInfo();
    }

    void OnModeChanged()
    {
        if (_fillingModes) return;
        var (s, r) = RstFor(CurMode);
        TxtRstS.Text = s;
        TxtRstR.Text = r;
        _lastLookup = "";
        RenderInfo();
    }

    void OnPresetChosen()
    {
        if (CmbPreset.SelectedItem is not FreqPreset p) return;

        TxtFreq.Text = p.FreqMHz;
        if (p.Mode != "")
        {
            var hit = (CmbMode.ItemsSource as IEnumerable<string>)?
                .FirstOrDefault(n => n.Equals(p.Mode, StringComparison.OrdinalIgnoreCase));
            if (hit != null) CmbMode.SelectedItem = hit;
        }
        if (_s.RigEnabled && ChkFollow.IsChecked == true)
        {
            ChkFollow.IsChecked = false;
            SetStatus("Пресет применён, «Следовать за трансивером» выключено");
        }
        CmbPreset.SelectedIndex = -1;
        TxtCall.Focus();
    }

    void OnStationChanged()
    {
        if (_fillingStations) return;
        if (_s.Standalone)
        {
            if (CmbStation.SelectedValue is string sid && sid != _s.ActiveLocalStationId)
            {
                _s.ActiveLocalStationId = sid;
                _s.ApplyActiveStation();
                SaveSettingsQuiet();
                _lastLookup = "";
                _lastPushKey = "";
                SetStatus($"Станция: {_s.ActiveLocalStation.Display}");
                RenderInfo();
            }
            return;
        }
        if (CmbStation.SelectedValue is string id && id != _s.StationProfileId)
        {
            _s.StationProfileId = id;
            SaveSettingsQuiet();
            LoadLogCache();
            _ = SyncLogAsync(false, false);
        }
    }

    void FillStations()
    {
        _fillingStations = true;
        _s.EnsureLocalStations();
        var list = _s.Standalone
            ? _s.LocalStations.Select(x => new StationItem { Id = x.Id, Display = x.Display, Grid = x.Grid }).ToList()
            : _s.Stations.Count > 0
                ? _s.Stations
                : new List<StationItem> { new() { Id = _s.StationProfileId, Display = "Профиль " + _s.StationProfileId } };
        CmbStation.ItemsSource = null;
        CmbStation.ItemsSource = list;
        CmbStation.SelectedValue = _s.Standalone ? _s.ActiveLocalStationId : _s.StationProfileId;
        if (CmbStation.SelectedIndex < 0 && list.Count > 0) CmbStation.SelectedIndex = 0;
        _fillingStations = false;
    }

    async void TxtCall_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            await DoLookup();
            if (_s.ContestMode) TxtSrx.Focus();
            else TxtName.Focus();
        }
    }

    async void TxtSrx_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            await LogAsync();
        }
    }

    async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (HotkeyUtil.Matches(e, _s.Hk("log")))
        {
            e.Handled = true;
            await LogAsync();
        }
        else if (HotkeyUtil.Matches(e, _s.Hk("clear")))
        {
            e.Handled = true;
            ClearForm();
        }
        else if (HotkeyUtil.Matches(e, _s.Hk("focus")))
        {
            e.Handled = true;
            TxtCall.Focus();
            TxtCall.SelectAll();
        }
        else if (HotkeyUtil.Matches(e, _s.Hk("sync")))
        {
            e.Handled = true;
            await SyncLogAsync(false, true);
        }
        else if (HotkeyUtil.Matches(e, _s.Hk("export")))
        {
            e.Handled = true;
            ExportLog();
        }
        else if (HotkeyUtil.Matches(e, _s.Hk("settings")))
        {
            e.Handled = true;
            OpenSettings();
        }
        else if (HotkeyUtil.Matches(e, _s.Hk("theme")))
        {
            e.Handled = true;
            ToggleTheme();
        }
        else if (HotkeyUtil.Matches(e, _s.Hk("compact")))
        {
            e.Handled = true;
            SetCompact(!_compact);
        }
        else
        {
            foreach (var t in _s.Templates)
            {
                if (t.Key != "" && HotkeyUtil.Matches(e, t.Key))
                {
                    e.Handled = true;
                    ApplyTemplateItem(t);
                    break;
                }
            }
        }
    }

    void ApplyTemplateItem(TemplateItem t)
    {
        if (t.RstSent != "" && t.RstSent != "-") TxtRstS.Text = t.RstSent;
        if (t.RstRcvd != "" && t.RstRcvd != "-") TxtRstR.Text = t.RstRcvd;
        if (t.Comment != "") TxtComment.Text = t.Comment;
        SetStatus($"Шаблон {t.Key} применён");
    }

    // ---------- подсказки: дубли, азимут, новое DXCC/локатор, множители ----------

    static SolidColorBrush Hex(string h) => new((Color)ColorConverter.ConvertFromString(h));

    void SetLookup(List<(string Text, string Kind)> items)
    {
        LookupPanel.Children.Clear();
        if (items.Count == 0)
        {
            LookupStrip.Background = Brushes.Transparent;
            return;
        }
        LookupStrip.SetResourceReference(Border.BackgroundProperty, "InfoBg");

        foreach (var (text, kind) in items)
        {
            var tb = new TextBlock
            {
                Text = Loc.T(text),
                FontWeight = FontWeights.SemiBold,
                FontSize = 14,
                VerticalAlignment = VerticalAlignment.Center
            };

            if (kind == "plain")
            {
                tb.Margin = new Thickness(2, 3, 12, 3);
                tb.SetResourceReference(TextBlock.ForegroundProperty, "InfoInk");
                LookupPanel.Children.Add(tb);
                continue;
            }

            tb.Foreground = Brushes.White;
            var b = new Border
            {
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(11, 3, 11, 4),
                Margin = new Thickness(0, 2, 8, 2),
                Child = tb,
                Background = kind switch
                {
                    "new" => Hex("#16A34A"),
                    "warn" => Hex("#D97706"),
                    "info" => Hex("#2563EB"),
                    "dupe" => Hex("#DC2626"),
                    _ => Hex("#64748B")
                }
            };
            LookupPanel.Children.Add(b);
        }
    }

    bool InfoMatches(string call) =>
        _info != null && string.Equals(_infoCall, call, StringComparison.OrdinalIgnoreCase);

    void RenderInfo()
    {
        var call = TxtCall.Text.Trim().ToUpperInvariant();
        var items = new List<(string Text, string Kind)>();
        bool dupe = false;

        if (call.Length >= 3)
        {
            dupe = AddDupeBadges(call, items);
            AddGeoBadges(call, items);
            AddCityBadge(call, items);
            AddContestBadges(call, items);
        }
        if (_lookupStatus != "") items.Add((_lookupStatus, "plain"));
        if (call.Length >= 3 && InfoMatches(call)) AddLookupBadges(items);

        SetLookup(items);

        if (dupe && _s.SoundDupe && _dupeSoundFor != call)
        {
            _dupeSoundFor = call;
            SystemSounds.Exclamation.Play();
        }
    }

    bool AddDupeBadges(string call, List<(string Text, string Kind)> items)
    {
        var band = TxtBand.Text.Trim();
        var mode = CurMode;

        if (_s.ContestMode)
        {
            if (_contest.IsDupe(call, band, mode, _s.ContestDupeByMode))
            {
                items.Add(("ДУБЛЬ В КОНТЕСТЕ", "dupe"));
                return true;
            }
            return false;
        }

        if (_index.ByCall.TryGetValue(call, out var list) && list.Count > 0)
        {
            var same = list.FirstOrDefault(r =>
                r.Band.Equals(band, StringComparison.OrdinalIgnoreCase) &&
                LogStatsData.ModeLabel(r.Mode).Equals(mode, StringComparison.OrdinalIgnoreCase));
            if (same != null)
            {
                var day = same.Utc.Length >= 10 ? same.Utc[..10] : same.Utc;
                items.Add(($"ДУБЛЬ · работали {day} на {same.Band} {mode}", "dupe"));
                return true;
            }
            var others = list.Select(r => $"{r.Band} {LogStatsData.ModeLabel(r.Mode)}").Distinct().Take(6);
            items.Add(("Уже работали: " + string.Join(", ", others), "info"));
            return false;
        }

        var sim = _index.Similar(call, 5);
        if (sim.Count > 0) items.Add(("Похожие в журнале: " + string.Join(", ", sim), "gray"));
        return false;
    }

    bool TryOwn(out double lat, out double lon)
    {
        var g = _s.OwnGrid.Trim();
        if (g == "") g = _s.Stations.FirstOrDefault(x => x.Id == _s.StationProfileId)?.Grid ?? "";
        return Geo.TryGrid(g, out lat, out lon);
    }

    bool TryTarget(string call, out double lat, out double lon, out bool approx)
    {
        lat = 0;
        lon = 0;
        approx = false;

        var g = TxtGrid.Text.Trim();
        if (g.Length >= 4 && Geo.TryGrid(g, out lat, out lon)) return true;

        if (InfoMatches(call) && _info != null)
        {
            if (_info.Grid.Length >= 4 && Geo.TryGrid(_info.Grid, out lat, out lon)) return true;
            if (_info.DxccLat.HasValue && _info.DxccLon.HasValue)
            {
                lat = _info.DxccLat.Value;
                lon = _info.DxccLon.Value;
                approx = true;
                return true;
            }
        }
        return false;
    }

    static (string Text, string Kind) SunBadge(string who, double elevation)
    {
        if (elevation > 6) return ($"☀ {who}: день", "gray");
        if (elevation < -6) return ($"🌙 {who}: ночь", "gray");
        return ($"🌅 {who}: серая линия", "warn");
    }

    async Task EnsureCitiesAsync()
    {
        if (!_s.CityLookup || CityDb.Loaded) { RenderInfo(); return; }

        SetStatus("Загрузка базы городов (GeoNames)…");
        var r = await CityDb.EnsureAsync();
        if (r.Ok)
        {
            SetStatus($"База городов загружена: {CityDb.Count:N0} населённых пунктов");
            RenderInfo();
        }
        else
        {
            SetStatus("База городов недоступна: " + r.Message);
        }
    }

    /// <summary>Город по локатору: для 6 знаков — ближайший, для 4 знаков — крупнейшие в квадрате.</summary>
    void AddCityBadge(string call, List<(string Text, string Kind)> items)
    {
        if (!_s.CityLookup || !CityDb.Loaded) return;

        var grid = TxtGrid.Text.Trim();
        if (grid.Length < 4 && InfoMatches(call) && _info != null) grid = _info.Grid;
        grid = grid.ToUpperInvariant();
        if (grid.Length < 4) return;

        if (grid.Length >= 6 && Geo.TryGrid(grid, out var lat, out var lon))
        {
            var (city, km) = CityDb.Nearest(lat, lon, 40);
            if (city != null)
            {
                items.Add(($"🏙 {city.Name}" + (km >= 1 ? $" · ≈{km:0} км от центра {grid}" : ""), "gray"));
                return;
            }
        }

        var list = CityDb.InSquare(grid, 3);
        if (list.Count > 0)
            items.Add(($"🏙 {grid[..4]}: " + string.Join(", ", list.Select(c => c.Name)), "gray"));
    }

    void AddGeoBadges(string call, List<(string Text, string Kind)> items)
    {
        if (!TryOwn(out var olat, out var olon)) return;
        if (!TryTarget(call, out var tlat, out var tlon, out var approx)) return;

        var dist = Geo.DistanceKm(olat, olon, tlat, tlon);
        var brg = Geo.BearingDeg(olat, olon, tlat, tlon);
        items.Add(($"🧭 {brg:0}° · {dist:N0} км" + (approx ? " (по центру страны)" : ""), "info"));

        var now = DateTime.UtcNow;
        var theirTime = now.AddHours(tlon / 15.0);
        items.Add(($"🕒 у него ≈{theirTime:HH:mm}", "gray"));
        items.Add(SunBadge("у него", Geo.SunElevation(tlat, tlon, now)));
        items.Add(SunBadge("у вас", Geo.SunElevation(olat, olon, now)));
    }

    bool IsNewDxcc(LookupInfo info) =>
        _index.Count > 0 && info.DxccId != "" && !_index.Dxcc.Contains(info.DxccId);

    void AddLookupBadges(List<(string Text, string Kind)> items)
    {
        var info = _info;
        if (info == null) return;

        var bandText = TxtBand.Text.Trim();
        var band = bandText.ToLowerInvariant();
        bool haveLog = _index.Count > 0;

        if (info.Dxcc != "") items.Add(("🌍 " + info.Dxcc, "gray"));

        if (haveLog && info.DxccId != "")
        {
            if (IsNewDxcc(info))
                items.Add(("НОВЫЙ DXCC", "new"));
            else if (band != "" && !_index.DxccBand.Contains(info.DxccId + "|" + band))
                items.Add(("Новый DXCC на " + bandText, "warn"));
        }

        if (!_s.ContestMode)
        {
            if (info.Worked == true)
            {
                if (info.WorkedBand == true) items.Add(("Позывной уже в журнале на этом диапазоне", "gray"));
                else items.Add(("Позывной в журнале, но не на этом диапазоне", "info"));
                if (info.CallConfirmed == true) items.Add(("✔ связь подтверждена", "gray"));
            }
            else if (info.Worked == false)
            {
                items.Add(("Новый позывной", "info"));
            }
        }

        var g4 = LogIndex.Grid4(TxtGrid.Text != "" ? TxtGrid.Text : info.Grid);
        if (haveLog && g4 != "")
        {
            if (!_index.Grids.Contains(g4))
                items.Add(("Новый локатор " + g4, "new"));
            else if (band != "" && !_index.GridBand.Contains(g4 + "|" + band))
                items.Add(("Локатор " + g4 + " новый на " + bandText, "warn"));
        }

        if (info.DxccConfirmed == false) items.Add(("DXCC не подтверждён", "gray"));
        if (!haveLog)
            items.Add((_s.Standalone
                ? "Журнал пока пуст — все страны и локаторы будут новыми"
                : "Журнал ещё не загружен — новые DXCC и локаторы не определяются", "plain"));
    }

    string CurrentMultKey()
    {
        if (_info == null) return "";
        var grid = TxtGrid.Text.Trim() != "" ? TxtGrid.Text.Trim() : _info.Grid;
        return ContestState.MultKey(_s.ContestMult, TxtBand.Text.Trim(), _info.DxccId, _info.Cqz, grid);
    }

    void AddContestBadges(string call, List<(string Text, string Kind)> items)
    {
        if (!_s.ContestMode || _s.ContestMult == "none") return;
        if (!InfoMatches(call)) return;
        var key = CurrentMultKey();
        if (key == "" || _contest.HasMult(key)) return;
        items.Add(("НОВЫЙ МНОЖИТЕЛЬ · " + key.Replace("|", " "), "new"));
    }

    async Task DoLookup()
    {
        var call = TxtCall.Text.Trim();
        if (call.Length < 3 || call == _lastLookup) return;
        if (!Configured) return;

        _lastLookup = call;

        if (_s.Standalone)
        {
            var up = call.ToUpperInvariant();
            var li = LocalLookup(up);
            _lookupStatus = CtyDb.Loaded ? "" : NoCtyText;
            if (TxtName.Text == "" && li.Name != "") TxtName.Text = li.Name;
            if (TxtQth.Text == "" && li.Qth != "") TxtQth.Text = li.Qth;
            if (TxtGrid.Text == "" && li.Grid != "") TxtGrid.Text = li.Grid;
            _info = li;
            _infoCall = up;
            RenderInfo();

            // данные из HamQTH: только в пустые поля, и только если в своём журнале этого позывного нет или в нём не хватает сведений
            if (_s.HamQthUser != "" && _s.HamQthPass != "" && (li.Name == "" || li.Qth == "" || li.Grid == ""))
            {
                var hq = await HamQth.LookupAsync(up, _s.HamQthUser, _s.HamQthPass);
                if (hq == null)
                {
                    // «DL1ABC/P» часто нет в базе, а «DL1ABC» есть
                    var baseCall = up.Split('/').OrderByDescending(x => x.Length).First();
                    if (baseCall != up) hq = await HamQth.LookupAsync(baseCall, _s.HamQthUser, _s.HamQthPass);
                }
                if (hq != null && TxtCall.Text.Trim() == call)
                {
                    if (TxtName.Text == "" && hq.Name != "") TxtName.Text = hq.Name;
                    if (TxtQth.Text == "" && hq.Qth != "") TxtQth.Text = hq.Qth;
                    if (TxtGrid.Text == "" && hq.Grid != "") TxtGrid.Text = hq.Grid;
                    if (li.Name == "") li.Name = hq.Name;
                    if (li.Qth == "") li.Qth = hq.Qth;
                    if (li.Grid == "") li.Grid = hq.Grid;
                    RenderInfo();
                }
            }
            if (_s.SoundNewDxcc && IsNewDxcc(li) && _dxccSoundFor != call)
            {
                _dxccSoundFor = call;
                SystemSounds.Asterisk.Play();
            }
            return;
        }

        _lookupStatus = "Поиск...";
        RenderInfo();

        var info = await _wl.LookupAsync(call, TxtBand.Text, CurMode);
        if (TxtCall.Text.Trim() != call) return; // позывной уже изменили

        if (info == null)
        {
            _info = null;
            _lookupStatus = "Нет ответа от Wavelog на запрос позывного";
            RenderInfo();
            return;
        }

        _lookupStatus = "";
        if (TxtName.Text == "" && info.Name != "") TxtName.Text = info.Name;
        if (TxtQth.Text == "" && info.Qth != "") TxtQth.Text = info.Qth;
        if (TxtGrid.Text == "" && info.Grid != "") TxtGrid.Text = info.Grid;

        _info = info;
        _infoCall = call;
        RenderInfo();

        if (_s.SoundNewDxcc && IsNewDxcc(info) && _dxccSoundFor != call)
        {
            _dxccSoundFor = call;
            SystemSounds.Asterisk.Play();
        }
    }
}
