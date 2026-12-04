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

/// <summary>Главное окно: автономный режим (локальный журнал, импорт, правка, поиск страны по позывному).</summary>
public partial class MainWindow
{
    // ---------- автономный режим (без Wavelog) ----------

    void FirstRun()
    {
        var w = new WelcomeWindow { Owner = this };
        if (w.ShowDialog() != true) return;

        var prev = _s.Standalone;
        _s.Standalone = w.Standalone;
        OpenSettings();
        if (!Configured) _s.Standalone = prev;   // настройки закрыли без сохранения — выбор не принимаем
    }

    /// <summary>Подписи и кнопки в зависимости от режима.</summary>
    void ApplyModeUi()
    {
        bool sa = _s.Standalone;
        Title = sa
            ? "WavelogDesk — " + (_s.MyCall == "" ? "автономный журнал" : _s.MyCall + " · автономный журнал")
            : "WavelogDesk — журнал связей";
        TabLog.Header = sa ? "Мой журнал" : "Журнал Wavelog";
        BtnFullSync.Visibility = sa ? Visibility.Collapsed : Visibility.Visible;
        BtnImport.Visibility = sa ? Visibility.Visible : Visibility.Collapsed;
        BtnBackups.Visibility = sa ? Visibility.Visible : Visibility.Collapsed;
        BtnFlush.Visibility = sa ? Visibility.Collapsed : Visibility.Visible;
        BtnSync.Content = sa ? "Перечитать" : "Обновить";
        BtnSync.ToolTip = sa ? "Перечитать журнал из базы" : "Подгрузить только новые записи";
        BtnEdit.ToolTip = sa ? "Изменить выбранную связь" : "Изменить выбранную связь в Wavelog (нужен токен API v2)";
        BtnDelete.ToolTip = sa ? "Удалить выбранную связь из журнала" : "Удалить выбранную связь в Wavelog (нужен токен API v2)";
        LblStatsHint.Text = sa
            ? "Журнал пока пуст. Статистика считается по вашему журналу."
            : "Журнал ещё не загружен. Статистика считается по локальной копии журнала Wavelog.";
        UpdateQueueLabel();
        FillStations();
    }

    async Task EnsureCtyAsync()
    {
        if (!_s.Standalone) return;

        var r = await CtyDb.EnsureAsync(_s.CtyUrl);
        if (!_s.Standalone) return;

        if (r.Changed)
        {
            RebuildLocalCache();   // страны у связей определяются по новой базе
            SetStatus($"База префиксов загружена: стран {CtyDb.EntityCount}");
        }
        else if (!r.Ok)
        {
            SetStatus("База префиксов недоступна: " + r.Message + " (Настройки → Станция)");
        }
        else if (r.Message != "")
        {
            SetStatus("База префиксов: " + r.Message);
        }
        RenderInfo();
    }

    /// <summary>Читает файл журнала с диска и обновляет все вкладки.</summary>
    void OpenLocalLog()
    {
        var path = LocalLog.Resolve(_s.LogPath);
        try
        {
            _local.Open(path, LocalLog.LegacyAdifPath(_s.LogPath));
            _local.DailyBackup();
            if (_local.MigrationNote != "") SetStatus(_local.MigrationNote);
        }
        catch (Exception ex)
        {
            AppLog.Write("Не удалось прочитать локальный журнал " + path, ex);
            SetStatus("Не удалось прочитать журнал: " + ex.Message);
            MessageBox.Show(
                $"Не удалось открыть базу журнала:\n{path}\n\n{ex.Message}\n\n" +
                "Запись связей отключена, чтобы не затереть файл. Проверьте путь в Настройках → Станция.",
                "Журнал недоступен", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        RebuildLocalCache();
    }

    void RebuildLocalCache()
    {
        _cache = _local.ToCache();
        BindLog();
    }

    SendResult SaveToLocal(string adif)
    {
        try
        {
            var d = AdifParser.Parse(adif).FirstOrDefault();
            if (d == null) return new SendResult(SendState.Rejected, "пустая запись");
            _local.Add(d);
            RebuildLocalCache();
            return new SendResult(SendState.Ok, "");
        }
        catch (Exception ex)
        {
            AppLog.Write("Не удалось записать связь в локальный журнал", ex);
            return new SendResult(SendState.Rejected, ex.Message);
        }
    }

    /// <summary>Данные своей станции и страна корреспондента: записываются в ADIF каждой связи.</summary>
    void AddStationExtras(QsoData q)
    {
        var ex = q.Extra;
        var inv = CultureInfo.InvariantCulture;

        ex[LocalLog.StationKey] = _s.ActiveLocalStationId;
        ex["STATION_CALLSIGN"] = _s.MyCall;
        ex["OPERATOR"] = _s.MyCall;
        if (_s.OwnGrid != "") ex["MY_GRIDSQUARE"] = _s.OwnGrid;
        if (_s.MyQth != "") ex["MY_CITY"] = _s.MyQth;
        if (_s.MyName != "") ex["MY_NAME"] = _s.MyName;
        if (_s.MyRig != "") ex["MY_RIG"] = _s.MyRig;
        if (_s.MyAntenna != "") ex["MY_ANTENNA"] = _s.MyAntenna;

        var me = CtyDb.Lookup(_s.MyCall);
        if (me != null)
        {
            ex["MY_COUNTRY"] = me.Name;
            ex["MY_CQ_ZONE"] = me.Cqz.ToString(inv);
            ex["MY_ITU_ZONE"] = me.Ituz.ToString(inv);
        }

        var hit = CtyDb.Lookup(q.Call);
        if (hit != null)
        {
            ex["COUNTRY"] = hit.Name;
            ex["CQZ"] = hit.Cqz.ToString(inv);
            ex["ITUZ"] = hit.Ituz.ToString(inv);
            ex["CONT"] = hit.Cont;
            ex[LocalLog.PfxKey] = hit.Prefix;
        }
    }

    /// <summary>Аналог запроса к Wavelog: страна и зоны по базе префиксов, прошлые связи — по собственному журналу.</summary>
    LookupInfo LocalLookup(string call)
    {
        var info = new LookupInfo();

        var hit = CtyDb.Lookup(call);
        if (hit != null)
        {
            info.Dxcc = hit.Name;
            info.DxccId = hit.Key;
            info.Cqz = hit.Cqz.ToString(CultureInfo.InvariantCulture);
            info.Cont = hit.Cont;
            info.DxccLat = hit.Lat;
            info.DxccLon = hit.Lon;
        }

        var band = TxtBand.Text.Trim();
        if (_index.ByCall.TryGetValue(call, out var list) && list.Count > 0)
        {
            info.Worked = true;
            info.WorkedBand = band != "" && list.Any(r => r.Band.Equals(band, StringComparison.OrdinalIgnoreCase));
            info.CallConfirmed = list.Any(r => r.Conf != "");
            // имя, QTH и локатор берём из самой свежей связи, где они заполнены
            info.Name = list.Select(r => r.Name).FirstOrDefault(x => x != "") ?? "";
            info.Qth = list.Select(r => r.Qth).FirstOrDefault(x => x != "") ?? "";
            info.Grid = list.Select(r => r.Grid).FirstOrDefault(x => x != "") ?? "";
        }
        else
        {
            info.Worked = false;
        }
        return info;
    }

    void EditLocal(QsoRecord r)
    {
        var w = new EditQsoWindow(r) { Owner = this };
        if (w.ShowDialog() != true || w.Changes.Count == 0) return;

        try
        {
            if (!_local.Update(r.Id, w.Changes))
            {
                MessageBox.Show("Эта связь не найдена в файле журнала. Нажмите «Перечитать» и повторите.", "Изменить");
                return;
            }
            RebuildLocalCache();
            SetStatus($"Связь {r.Call} изменена");
        }
        catch (Exception ex)
        {
            AppLog.Write("Не удалось изменить связь в локальном журнале", ex);
            MessageBox.Show(ex.Message, "Не удалось изменить связь");
        }
    }

    void DeleteLocal(QsoRecord r)
    {
        var ask = MessageBox.Show(
            $"Удалить связь {r.Call} ({r.Utc} UTC, {r.Band}, {r.Mode}) из журнала?\n\n" +
            "Связь будет удалена из базы. Вернуть её можно из резервной копии («Копии…»).",
            "Удаление связи", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (ask != MessageBoxResult.Yes) return;

        try
        {
            if (!_local.Remove(r.Id))
            {
                MessageBox.Show("Эта связь не найдена в файле журнала. Нажмите «Перечитать» и повторите.", "Удалить");
                return;
            }
            RemoveSessionRow(r);
            RebuildLocalCache();
            SetStatus($"Связь {r.Call} удалена");
        }
        catch (Exception ex)
        {
            AppLog.Write("Не удалось удалить связь из локального журнала", ex);
            MessageBox.Show(ex.Message, "Не удалось удалить связь");
        }
    }

    void ImportAdif()
    {
        var dlg = new OpenFileDialog
        {
            Title = Loc.T("Импорт ADIF в журнал"),
            Filter = Loc.T("ADIF (*.adi;*.adif)|*.adi;*.adif|Все файлы (*.*)|*.*")
        };
        if (dlg.ShowDialog(this) != true) return;

        try
        {
            var r = _local.Import(dlg.FileName);
            RebuildLocalCache();
            var msg = $"Добавлено связей: {r.Added}\nПропущено дублей: {r.Dupes}";
            if (r.Skipped > 0) msg += $"\nПропущено без позывного или даты: {r.Skipped}";
            SetStatus($"Импорт ADIF: добавлено {r.Added}, дублей {r.Dupes}");
            MessageBox.Show(msg, "Импорт ADIF");
        }
        catch (Exception ex)
        {
            AppLog.Write("Ошибка импорта ADIF", ex);
            MessageBox.Show(ex.Message, "Ошибка импорта ADIF");
        }
    }

    void BtnImport_Click(object sender, RoutedEventArgs e) => ImportAdif();

    void BtnBackups_Click(object sender, RoutedEventArgs e)
    {
        var w = new BackupsWindow(_local) { Owner = this };
        w.ShowDialog();
        if (w.Restored) RebuildLocalCache();
    }
}
