using System.Globalization;
using System.Windows;

namespace WavelogDesk;

public partial class EditQsoWindow : Window
{
    readonly QsoRecord _r;
    readonly string _origMode;
    readonly string _origRstS;
    readonly string _origRstR;

    /// <summary>Только изменённые поля, в именах и форматах API v2.</summary>
    public Dictionary<string, object> Changes { get; } = new();

    static string ModeForEdit(string mode)
    {
        var parts = mode.Split('/');
        var main = parts[0];
        var sub = parts.Length > 1 ? parts[1] : "";
        if (main == "SSB") return "SSB";
        return sub != "" ? sub : main;
    }

    public EditQsoWindow(QsoRecord r)
    {
        InitializeComponent();
        _r = r;
        InputFilter.Attach(TxtFreq, true);
        CallsignInput.Attach(TxtCall);

        var rst = r.Rst.Split('/');
        _origRstS = rst.Length > 0 ? rst[0] : "";
        _origRstR = rst.Length > 1 ? rst[1] : "";
        _origMode = ModeForEdit(r.Mode);

        LblHead.Text = $"СВЯЗЬ {r.Call} · {r.Utc} UTC";
        TxtCall.Text = r.Call;
        TxtDate.Text = r.Utc.Length >= 10 ? r.Utc[..10] : r.Utc;
        TxtTime.Text = (r.Utc.Length >= 16 ? r.Utc[11..16] : "00:00") + ":" + r.Sec.ToString("00");
        TxtFreq.Text = r.Freq;
        TxtMode.Text = _origMode;
        TxtRstS.Text = _origRstS;
        TxtRstR.Text = _origRstR;
        TxtName.Text = r.Name;
        TxtQth.Text = r.Qth;
        TxtGrid.Text = r.Grid;
        TxtComment.Text = r.Comment;
    }

    void Diff(string field, string newValue, string oldValue)
    {
        if (newValue != oldValue) Changes[field] = newValue;
    }

    void BtnOk_Click(object sender, RoutedEventArgs e)
    {
        var inv = CultureInfo.InvariantCulture;

        var call = TxtCall.Text.Trim().ToUpperInvariant();
        if (call.Length < 3)
        {
            MessageBox.Show("Введите позывной.", "Изменить связь");
            return;
        }

        if (!DateTime.TryParseExact(TxtDate.Text.Trim() + " " + TxtTime.Text.Trim(),
                new[] { "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm" }, inv, DateTimeStyles.None, out var when))
        {
            MessageBox.Show("Неверные дата или время. Формат: 2026-11-30 и 14:05:00", "Изменить связь");
            return;
        }

        var freqText = TxtFreq.Text.Trim().Replace(',', '.');
        if (!double.TryParse(freqText, NumberStyles.Float, inv, out var mhz) || mhz <= 0)
        {
            MessageBox.Show("Укажите частоту в МГц, например 14.074", "Изменить связь");
            return;
        }

        Changes.Clear();

        var oldStamp = _r.Utc + ":" + _r.Sec.ToString("00");
        if (when.ToString("yyyy-MM-dd HH:mm:ss", inv) != oldStamp)
        {
            Changes["qso_date"] = when.ToString("yyyy-MM-dd", inv);
            Changes["time_on"] = when.ToString("HHmmss", inv);
        }

        double.TryParse(_r.Freq, NumberStyles.Float, inv, out var oldMhz);
        if (Math.Abs(mhz - oldMhz) > 0.0000005)
        {
            Changes["freq"] = (long)Math.Round(mhz * 1_000_000);
            var band = Bands.Find(mhz);
            if (band != "") Changes["band"] = band;
        }

        Diff("call", call, _r.Call);
        Diff("mode", TxtMode.Text.Trim().ToUpperInvariant(), _origMode);
        Diff("rst_sent", TxtRstS.Text.Trim(), _origRstS);
        Diff("rst_rcvd", TxtRstR.Text.Trim(), _origRstR);
        Diff("name", TxtName.Text.Trim(), _r.Name);
        Diff("qth", TxtQth.Text.Trim(), _r.Qth);
        Diff("gridsquare", TxtGrid.Text.Trim().ToUpperInvariant(), _r.Grid);
        Diff("comment", TxtComment.Text.Trim(), _r.Comment);

        DialogResult = true;
    }
}
