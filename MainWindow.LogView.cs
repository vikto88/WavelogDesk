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

/// <summary>Главное окно: журнал, DXCC, статистика, экспорт, правка и удаление через API v2.</summary>
public partial class MainWindow
{
    // ---------- журнал Wavelog, DXCC, карта, статистика ----------

    void LoadLogCache()
    {
        if (_s.Standalone)
        {
            CtyDb.LoadCached();
            OpenLocalLog();
            return;
        }
        _cache = LogCache.Load(_s.Url, _s.StationProfileId);
        BindLog();
    }

    void BindLog()
    {
        GridLog.ItemsSource = _cache.Items;
        _logView = CollectionViewSource.GetDefaultView(_cache.Items);
        _logView.Filter = FilterLog;
        _index = LogIndex.Build(_cache.Items);
        UpdateLogInfo();
        RenderStats();
        RenderDxcc();
        _mapDirty = true;
        if (ReferenceEquals(MainTabs.SelectedItem, TabMap)) RenderMap();
        RebuildContest();
        RenderInfo();
    }

    bool FilterLog(object o)
    {
        var s = TxtSearch.Text.Trim();
        if (s == "") return true;
        var r = (QsoRecord)o;
        bool Has(string v) => v.Contains(s, StringComparison.OrdinalIgnoreCase);
        return Has(r.Call) || Has(r.Name) || Has(r.Qth) || Has(r.Grid) || Has(r.Country)
            || Has(r.Band) || Has(r.Mode) || Has(r.Comment) || Has(r.Utc);
    }

    void UpdateLogInfo()
    {
        int shown = _logView == null ? 0 : _logView.Cast<object>().Count();
        LblLogInfo.Text = TxtSearch.Text.Trim() == ""
            ? $"Всего QSO: {_cache.Items.Count}"
            : $"Найдено: {shown} из {_cache.Items.Count}";
    }

    void RenderStats()
    {
        var s = LogStatsData.Compute(_cache.Items);
        StTotal.Text = s.Total.ToString();
        StToday.Text = s.Today.ToString();
        StMonth.Text = s.Month.ToString();
        StYear.Text = s.Year.ToString();
        StDxcc.Text = s.Dxcc.ToString();
        StGrids.Text = s.Grids.ToString();
        ListProgress.ItemsSource = s.Progress;
        ListBands.ItemsSource = s.Bands;
        ListModes.ItemsSource = s.Modes;
        ListCountries.ItemsSource = s.Countries;
        ListYears.ItemsSource = s.Years;
        ListHours.ItemsSource = s.Hours;
        ListMonths.ItemsSource = s.Months;
        LblStatsHint.Visibility = s.Total == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    void BuildDxccColumns()
    {
        GridDxcc.Columns.Add(new DataGridTextColumn
        {
            Header = "Страна",
            Binding = new Binding("Country"),
            Width = new DataGridLength(230)
        });

        foreach (var b in DxccMatrix.Bands)
        {
            var path = "[" + b + "]";
            var col = new DataGridTextColumn
            {
                Header = b,
                Binding = new Binding(path),
                Width = new DataGridLength(58)
            };

            var st = new Style(typeof(TextBlock));
            st.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Center));
            st.Setters.Add(new Setter(TextBlock.FontWeightProperty, FontWeights.Bold));

            var tc = new DataTrigger { Binding = new Binding(path), Value = "C" };
            tc.Setters.Add(new Setter(TextBlock.ForegroundProperty, Hex("#16A34A")));
            var tw = new DataTrigger { Binding = new Binding(path), Value = "W" };
            tw.Setters.Add(new Setter(TextBlock.ForegroundProperty, Hex("#D97706")));
            st.Triggers.Add(tc);
            st.Triggers.Add(tw);

            col.ElementStyle = st;
            GridDxcc.Columns.Add(col);
        }

        GridDxcc.Columns.Add(new DataGridTextColumn
        {
            Header = "Раб.",
            Binding = new Binding("Worked"),
            Width = new DataGridLength(55)
        });
        GridDxcc.Columns.Add(new DataGridTextColumn
        {
            Header = "Подтв.",
            Binding = new Binding("Confirmed"),
            Width = new DataGridLength(65)
        });
    }

    void RenderDxcc()
    {
        _dxccRows = DxccMatrix.Build(_cache.Items);
        ApplyDxccFilter();
    }

    void ApplyDxccFilter()
    {
        IEnumerable<DxccRow> q = _dxccRows;
        var s = TxtDxccSearch.Text.Trim();
        if (s != "") q = q.Where(r => r.Country.Contains(s, StringComparison.OrdinalIgnoreCase));
        if (ChkDxccUnconf.IsChecked == true) q = q.Where(r => r.Confirmed == 0);
        var list = q.ToList();
        GridDxcc.ItemsSource = list;

        int conf = _dxccRows.Count(r => r.Confirmed > 0);
        LblDxccInfo.Text = $"DXCC: {_dxccRows.Count}, подтверждено: {conf} · показано {list.Count}   ·   W — работали, C — подтверждено";
    }

    // ---------- экспорт ----------

    void ExportLog()
    {
        var list = _logView == null ? new List<QsoRecord>() : _logView.Cast<QsoRecord>().ToList();
        if (list.Count == 0)
        {
            MessageBox.Show("Нечего экспортировать: журнал пуст или фильтр ничего не нашёл.", "Экспорт");
            return;
        }

        var dlg = new SaveFileDialog
        {
            Title = Loc.T("Экспорт журнала"),
            Filter = Loc.T("ADIF (*.adi)|*.adi|CSV для Excel (*.csv)|*.csv"),
            FileName = (_s.Standalone ? "log_" : "wavelog_") + DateTime.Now.ToString("yyyyMMdd_HHmm", CultureInfo.InvariantCulture),
            AddExtension = true
        };
        if (dlg.ShowDialog(this) != true) return;

        try
        {
            bool csv = dlg.FilterIndex == 2 || dlg.FileName.EndsWith(".csv", StringComparison.OrdinalIgnoreCase);
            if (csv) File.WriteAllText(dlg.FileName, Exporter.ToCsv(list), new UTF8Encoding(true));
            else File.WriteAllText(dlg.FileName,
                _s.Standalone ? _local.ExportAdif(list.Select(r => r.Id)) : Exporter.ToAdif(list),
                new UTF8Encoding(false));
            SetStatus($"Экспортировано QSO: {list.Count} → {dlg.FileName}");
        }
        catch (Exception ex)
        {
            AppLog.Write("Ошибка экспорта", ex);
            MessageBox.Show(ex.Message, "Ошибка экспорта");
        }
    }

    // ---------- правка и удаление (API v2) ----------

    bool HasV2()
    {
        if (!string.IsNullOrWhiteSpace(_s.ApiV2Token)) return true;
        MessageBox.Show(
            "Для изменения и удаления связей нужен токен API v2 (Wavelog 3.1 и новее).\n\n" +
            "Создайте его в Wavelog (меню пользователя → API) с правами qso:read, qso:write, qso:delete " +
            "и вставьте в Настройках.",
            "Нужен токен API v2");
        return false;
    }

    void SaveCacheInBackground()
    {
        var snap = _cache;
        var url = _s.Url;
        var st = _s.StationProfileId;
        Task.Run(() => snap.Save(url, st));
    }

    void ReplaceRecord(QsoRecord old, QsoRecord upd)
    {
        var items = _cache.Items.Select(x => ReferenceEquals(x, old) ? upd : x)
            .OrderByDescending(x => x.Utc, StringComparer.Ordinal).ToList();
        _cache.Items = items;
        SaveCacheInBackground();
        BindLog();
    }

    async Task EditSelectedAsync()
    {
        if (GridLog.SelectedItem is not QsoRecord r)
        {
            MessageBox.Show("Выберите связь в таблице.", "Изменить");
            return;
        }
        if (_s.Standalone) { EditLocal(r); return; }
        if (!HasV2()) return;

        var w = new EditQsoWindow(r) { Owner = this };
        if (w.ShowDialog() != true || w.Changes.Count == 0) return;

        SetStatus("Ищу запись в Wavelog...");
        var f = await _wl.FindQsoIdAsync(r, _s.StationProfileId);
        if (f.Id == 0)
        {
            SetStatus("Не удалось найти запись");
            MessageBox.Show(f.Error, "Изменить");
            return;
        }

        var res = await _wl.PatchQsoAsync(f.Id, w.Changes, r);
        if (!res.Ok || res.Updated == null)
        {
            SetStatus("Wavelog не принял изменения");
            AppLog.Write("Не удалось изменить QSO: " + res.Message);
            MessageBox.Show(res.Message, "Wavelog не принял изменения");
            return;
        }

        ReplaceRecord(r, res.Updated);
        SetStatus($"Связь {res.Updated.Call} изменена");
    }

    async Task DeleteSelectedAsync()
    {
        if (GridLog.SelectedItem is not QsoRecord r)
        {
            MessageBox.Show("Выберите связь в таблице.", "Удалить");
            return;
        }
        if (_s.Standalone) { DeleteLocal(r); return; }
        if (!HasV2()) return;

        var ask = MessageBox.Show(
            $"Удалить связь {r.Call} ({r.Utc} UTC, {r.Band}, {r.Mode}) из Wavelog?\n\nЭто действие необратимо.",
            "Удаление связи", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (ask != MessageBoxResult.Yes) return;

        SetStatus("Ищу запись в Wavelog...");
        var f = await _wl.FindQsoIdAsync(r, _s.StationProfileId);
        if (f.Id == 0)
        {
            SetStatus("Не удалось найти запись");
            MessageBox.Show(f.Error, "Удалить");
            return;
        }

        var res = await _wl.DeleteQsoAsync(f.Id);
        if (!res.Ok)
        {
            SetStatus("Не удалось удалить");
            AppLog.Write("Не удалось удалить QSO: " + res.Message);
            MessageBox.Show(res.Message, "Не удалось удалить");
            return;
        }

        _cache.Items = _cache.Items.Where(x => !ReferenceEquals(x, r)).ToList();
        RemoveSessionRow(r);
        SaveCacheInBackground();
        BindLog();
        SetStatus($"Связь {r.Call} удалена");
    }

    /// <summary>Убирает удалённую связь из вкладки «Эта сессия»: ищется строка с тем же позывным и ближайшим временем (не дальше 10 минут).</summary>
    void RemoveSessionRow(QsoRecord r)
    {
        if (!DateTime.TryParse(r.Utc, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)) t = DateTime.MinValue;
        QsoRow? best = null;
        var bestDiff = TimeSpan.MaxValue;
        foreach (var row in _rows)
        {
            if (!string.Equals(row.Call, r.Call, StringComparison.OrdinalIgnoreCase)) continue;
            var diff = DateTime.TryParse(row.Time, CultureInfo.InvariantCulture, DateTimeStyles.None, out var rt) && t != DateTime.MinValue
                ? (rt - t).Duration() : TimeSpan.Zero;
            if (diff <= TimeSpan.FromMinutes(10) && diff < bestDiff) { best = row; bestDiff = diff; }
        }
        if (best != null) _rows.Remove(best);
    }
}
