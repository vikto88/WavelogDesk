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

/// <summary>Главное окно: режим контеста (пересчёт счёта из журнала, обмен, подсчёт).</summary>
public partial class MainWindow
{
    // ---------- контест ----------

    void LoadContest()
    {
        _contest = ContestState.Load(_s.ContestId, _s.ContestStartSerial);
        RebuildContest();
    }

    /// <summary>Пересчитывает счёт контеста из журнала (вызывается при каждой перезагрузке журнала и при смене настроек).</summary>
    void RebuildContest()
    {
        var items = _cache?.Items ?? new List<QsoRecord>();
        _contest = ContestState.Rebuild(_s.ContestId, _s.ContestStartSerial, _s.ContestSince, _s.ContestMult,
            _s.ContestPoints, _s.ContestDupeByMode, items, _contest);
        if (_s.ContestMode && _s.ContestExchange == "serial" && TxtStx != null && TxtCall != null &&
            (TxtCall.Text.Trim() == "" || TxtStx.Text.Trim() == ""))
            TxtStx.Text = _contest.NextSerial.ToString("000");
        UpdateContestLabel();
    }

    void ApplyContestUi()
    {
        bool on = _s.ContestMode;
        ChkContest.IsChecked = on;
        SpStx.Visibility = SpSrx.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (on && _s.ContestExchange == "serial") TxtStx.Text = _contest.NextSerial.ToString("000");
        UpdateContestLabel();
        FitCompactWidth();
    }

    void UpdateContestLabel()
    {
        if (!_s.ContestMode) { LblContest.Text = ""; return; }
        LblContest.Text =
            $"QSO {_contest.QsoCount} · очки {_contest.Points} · множители {_contest.MultCount} · счёт {_contest.Score(_s.ContestMult):N0}";
    }

    void ChkContest_Click(object sender, RoutedEventArgs e)
    {
        _s.ContestMode = ChkContest.IsChecked == true;
        SaveSettingsQuiet();
        ApplyContestUi();
        RenderInfo();
        TxtCall.Focus();
    }

    void BtnCabrillo_Click(object sender, RoutedEventArgs e)
    {
        if (_s.ContestId.Trim() == "")
        {
            MessageBox.Show("Сначала укажите название контеста в Настройках → Контест и запишите в нём связи.", "Cabrillo");
            return;
        }
        var qsos = _cache.Items
            .Where(r => r.ContestId.Equals(_s.ContestId, StringComparison.OrdinalIgnoreCase) &&
                        (_s.ContestSince == "" || string.CompareOrdinal(r.Utc, _s.ContestSince) >= 0))
            .ToList();
        if (qsos.Count == 0)
        {
            MessageBox.Show($"В журнале нет связей контеста «{_s.ContestId}».", "Cabrillo");
            return;
        }
        var call = _s.MyCall;
        var w = new CabrilloWindow(_s.Cabrillo, _s.ContestId, call, _s.OwnGrid, _contest.Score(_s.ContestMult), qsos) { Owner = this };
        if (w.ShowDialog() == true) SaveSettingsQuiet();
    }
}
