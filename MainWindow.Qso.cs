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

/// <summary>Главное окно: запись связи, очередь отправки, трансивер (rigctld).</summary>
public partial class MainWindow
{
    // ---------- запись QSO ----------

    bool TryParseManual(out DateTime utc)
    {
        var s = TxtDate.Text.Trim() + " " + TxtTime.Text.Trim();
        return DateTime.TryParseExact(s, new[] { "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm" },
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out utc);
    }

    static bool AllDigits(string s) => s != "" && s.All(char.IsAsciiDigit);

    async Task LogAsync()
    {
        var call = TxtCall.Text.Trim().ToUpperInvariant();
        if (call.Length < 3) { MessageBox.Show("Введите позывной.", "WavelogDesk"); return; }

        var mhz = ParseFreq(TxtFreq.Text);
        var band = Bands.Find(mhz);
        if (mhz <= 0 || band == "")
        {
            MessageBox.Show("Укажите корректную частоту в МГц (например 14.074).", "WavelogDesk");
            return;
        }
        if (!Configured)
        {
            OpenSettings();
            return;
        }

        DateTime start, end;
        if (ChkManual.IsChecked == true)
        {
            if (!TryParseManual(out start))
            {
                MessageBox.Show("Неверные дата/время. Формат: 2026-11-30 и 14:05:00", "WavelogDesk");
                return;
            }
            end = start;
        }
        else
        {
            end = DateTime.UtcNow;
            start = _start ?? end;
        }

        // --- контест: дубли, множители, обмен ---
        bool dupe = false, newMult = false;
        string multKey = "", stx = "", srx = "", stxS = "", srxS = "";
        int points = 0;
        if (_s.ContestMode)
        {
            if (!InfoMatches(call))
            {
                _lastLookup = "";
                await DoLookup();
            }

            dupe = _contest.IsDupe(call, band, CurMode, _s.ContestDupeByMode);
            if (dupe)
            {
                var ans = MessageBox.Show($"{call}: дубль на {band}. Записать всё равно (без очков)?",
                    "Дубль в контесте", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
                if (ans != MessageBoxResult.Yes) return;
            }
            else
            {
                multKey = CurrentMultKey();
                newMult = multKey != "" && !_contest.HasMult(multKey);
            }
            points = dupe ? 0 : _s.ContestPoints;

            var mine = TxtStx.Text.Trim();
            var theirs = TxtSrx.Text.Trim();
            if (_s.ContestExchange == "serial")
            {
                stx = mine;
                if (AllDigits(theirs)) srx = theirs; else srxS = theirs;
            }
            else
            {
                stxS = mine;
                srxS = theirs;
            }
        }

        int.TryParse(TxtPower.Text, out var power);
        var (mode, sub) = SplitMode(CurMode);
        if (mode == "SSB")
            sub = _sideband != "" ? _sideband : (mhz < 10 && band != "60m" ? "LSB" : "USB");

        var q = new QsoData
        {
            Call = call, Mode = mode, Submode = sub,
            RstSent = TxtRstS.Text, RstRcvd = TxtRstR.Text,
            Name = TxtName.Text, Qth = TxtQth.Text, Grid = TxtGrid.Text, Comment = TxtComment.Text,
            Band = band, FreqMHz = mhz, Power = power,
            StartUtc = start, EndUtc = end,
            ContestId = _s.ContestMode ? _s.ContestId : "",
            Stx = stx, Srx = srx, StxString = stxS, SrxString = srxS
        };
        if (_s.Standalone) AddStationExtras(q);
        var adif = Adif.Build(q, _s.Standalone);

        // локальная резервная копия в ADIF — на случай любых проблем с сервером
        // (в автономном режиме сам журнал и есть файл, отдельная копия не нужна)
        if (!_s.Standalone) try
        {
            Directory.CreateDirectory(AppSettings.Dir);
            File.AppendAllText(BackupPath, adif + Environment.NewLine);
        }
        catch (Exception ex) { AppLog.Write("Не удалось записать backup.adi", ex); }

        var row = new QsoRow
        {
            Time = end.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            Call = call,
            Freq = mhz.ToString("0.000###", CultureInfo.InvariantCulture),
            Mode = CurMode,
            Rst = $"{TxtRstS.Text}/{TxtRstR.Text}",
            Name = TxtName.Text,
            Status = "Отправка..."
        };
        _rows.Insert(0, row);

        BtnLog.IsEnabled = false;
        try
        {
            var res = _s.Standalone ? SaveToLocal(adif) : await _wl.SendQsoAsync(adif, _s.StationProfileId);
            switch (res.State)
            {
                case SendState.Ok:
                    row.Status = _s.Standalone ? "Сохранено" : "Отправлено";
                    SetStatus(_s.Standalone ? $"{call} записан в журнал" : $"{call} записан в Wavelog");
                    _ = SyncLogAsync(false, false);
                    break;
                case SendState.NetworkError:
                    _queue.Add(new QueuedQso
                    {
                        Id = row.Id, Adif = adif, StationProfileId = _s.StationProfileId,
                        Call = call, Time = row.Time
                    });
                    SaveQueue();
                    UpdateQueueLabel();
                    row.Status = "В очереди (нет связи)";
                    SetStatus($"Нет связи с Wavelog ({res.Message}): {call} сохранён в очередь и в backup.adi");
                    AppLog.Write($"Связь {call} в очереди: {res.Message}");
                    break;
                default:
                    row.Status = (_s.Standalone ? "Ошибка записи: " : "Отклонено: ") + res.Message;
                    SetStatus(_s.Standalone ? $"Не удалось записать {call}: {res.Message}" : $"Wavelog не принял {call}: {res.Message}");
                    AppLog.Write(_s.Standalone ? $"Не удалось записать {call} в журнал: {res.Message}" : $"Wavelog отклонил {call}: {res.Message}");
                    if (_s.Standalone)
                    {
                        // форму не очищаем: введённые данные не должны пропасть
                        MessageBox.Show(res.Message, "Связь не записана", MessageBoxButton.OK, MessageBoxImage.Error);
                        return;
                    }
                    break;
            }
        }
        finally
        {
            BtnLog.IsEnabled = true;
        }

        if (_s.ContestMode && !_s.Standalone)
        {
            // сервер вернёт связь в журнал только при следующей загрузке: пока учитываем её как «ожидающую»
            _contest.Provisional.Add(new ContestEntry
            {
                Utc = end.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                Call = call, Band = band, Mode = CurMode,
                Stx = stx != "" ? stx : stxS,
                Srx = srx != "" ? srx : srxS,
                MultKey = multKey
            });
            _contest.Save();
            RebuildContest();
        }

        ClearForm();
    }

    void ClearForm()
    {
        TxtCall.Text = "";
        TxtName.Text = "";
        TxtQth.Text = "";
        TxtGrid.Text = "";
        TxtComment.Text = "";
        TxtSrx.Text = "";
        if (_s.ContestMode && _s.ContestExchange == "serial") TxtStx.Text = _contest.NextSerial.ToString("000");
        var (s, r) = RstFor(CurMode);
        TxtRstS.Text = s;
        TxtRstR.Text = r;
        _info = null;
        _lookupStatus = "";
        _lastLookup = "";
        _dupeSoundFor = "";
        _start = null;
        RenderInfo();
        TxtCall.Focus();
    }

    // ---------- очередь отправки ----------

    void LoadQueue()
    {
        try
        {
            if (File.Exists(QueuePath))
                _queue = JsonSerializer.Deserialize<List<QueuedQso>>(File.ReadAllText(QueuePath)) ?? new();
        }
        catch (Exception ex)
        {
            AppLog.Write("Не удалось прочитать очередь отправки", ex);
            _queue = new();
        }

        foreach (var q in _queue)
            _rows.Insert(0, new QsoRow { Id = q.Id, Time = q.Time, Call = q.Call, Status = "В очереди" });
    }

    void SaveQueue()
    {
        try
        {
            Directory.CreateDirectory(AppSettings.Dir);
            File.WriteAllText(QueuePath, JsonSerializer.Serialize(_queue));
        }
        catch (Exception ex) { AppLog.Write("Не удалось сохранить очередь отправки", ex); }
    }

    void UpdateQueueLabel() =>
        LblQueue.Text = _queue.Count > 0 && !_s.Standalone ? $"В очереди на отправку: {_queue.Count}" : "";

    async Task FlushQueueAsync(bool manual)
    {
        if (_flushBusy || _queue.Count == 0 || _s.Standalone) return;
        if (!Configured) return;
        _flushBusy = true;
        try
        {
            foreach (var q in _queue.ToList())
            {
                var res = await _wl.SendQsoAsync(q.Adif, q.StationProfileId);
                if (res.State == SendState.NetworkError)
                {
                    if (manual) SetStatus("Нет связи с Wavelog: " + res.Message);
                    break;
                }
                _queue.Remove(q);
                var row = _rows.FirstOrDefault(r => r.Id == q.Id);
                if (row != null)
                    row.Status = res.State == SendState.Ok ? "Отправлено" : "Отклонено: " + res.Message;
                if (res.State != SendState.Ok) AppLog.Write($"Из очереди: Wavelog отклонил {q.Call}: {res.Message}");
            }
            SaveQueue();
            UpdateQueueLabel();
            if (manual && _queue.Count == 0) SetStatus("Очередь отправлена");
        }
        finally
        {
            _flushBusy = false;
        }
    }

    // ---------- трансивер (rigctld) ----------

    async Task RigTick()
    {
        if (!_s.RigEnabled) { LblRig.Text = ""; return; }
        if (_rigBusy) return;
        _rigBusy = true;
        try
        {
            var st = await _rig.PollAsync(_s.RigHost, _s.RigPort);
            if (st == null) { LblRig.Text = "TRX: нет связи с rigctld"; return; }

            var mhz = st.Hz / 1_000_000.0;
            LblRig.Text = $"TRX: {mhz.ToString("0.000###", CultureInfo.InvariantCulture)} МГц  {st.Mode}";

            if (ChkFollow.IsChecked == true)
            {
                if (!TxtFreq.IsKeyboardFocused)
                    TxtFreq.Text = mhz.ToString("0.000###", CultureInfo.InvariantCulture);

                if (st.Mode != _lastRigMode)
                {
                    _lastRigMode = st.Mode;
                    var mapped = MapRigMode(st.Mode);
                    var names = CmbMode.ItemsSource as IEnumerable<string>;
                    if (mapped != null && CurMode != mapped && names != null && names.Contains(mapped))
                        CmbMode.SelectedItem = mapped;
                }
            }

            if (st.Mode == "USB" || st.Mode == "LSB") _sideband = st.Mode;
            else if (st.Mode is "CW" or "CWR" or "AM" or "FM" or "RTTY") _sideband = "";

            if (_s.PushRadio && !_s.Standalone)
            {
                var key = $"{(long)st.Hz}|{st.Mode}";
                if (key != _lastPushKey || (DateTime.UtcNow - _lastPush).TotalSeconds >= 10)
                {
                    _lastPushKey = key;
                    _lastPush = DateTime.UtcNow;
                    _ = _wl.PushRadioAsync(_s.RadioName, (long)st.Hz, st.Mode);
                }
            }
        }
        finally
        {
            _rigBusy = false;
        }
    }

    /// <summary>Режим hamlib → пункт нашего списка. PKT* (цифра) не трогаем: там режим выбирает оператор.</summary>
    static string? MapRigMode(string rigMode) => rigMode.ToUpperInvariant() switch
    {
        "USB" or "LSB" => "SSB",
        "CW" or "CWR" => "CW",
        "AM" => "AM",
        "FM" or "WFM" or "FMN" => "FM",
        "RTTY" or "RTTYR" => "RTTY",
        _ => null
    };
}
