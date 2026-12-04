using System.Windows;

namespace WavelogDesk;

public partial class CabrilloWindow : Window
{
    readonly CabrilloInfo _info;
    readonly string _myCall, _grid;
    readonly int _score;
    readonly IList<QsoRecord> _qsos;

    static readonly string[] Operators = { "SINGLE-OP", "MULTI-OP", "CHECKLOG" };
    static readonly string[] Assisted = { "NON-ASSISTED", "ASSISTED" };
    static readonly string[] Bands = { "ALL", "160M", "80M", "40M", "20M", "15M", "10M", "6M", "2M", "70CM", "LOW", "HIGH" };
    static readonly string[] Modes = { "MIXED", "CW", "SSB", "FM", "RTTY", "DIGI" };
    static readonly string[] Powers = { "LOW", "HIGH", "QRP" };
    static readonly string[] Stations = { "FIXED", "MOBILE", "PORTABLE", "ROVER", "EXPEDITION", "HQ", "SCHOOL" };

    public CabrilloWindow(CabrilloInfo info, string contestId, string myCall, string grid, int claimedScore, IList<QsoRecord> qsos)
    {
        InitializeComponent();
        _info = info; _myCall = myCall; _grid = grid; _score = claimedScore; _qsos = qsos;

        LblSummary.Text = $"Позывной {myCall} · контест «{contestId}» · связей в отчёте: {qsos.Count} · заявленный счёт: {claimedScore:N0}";

        CmbOperator.ItemsSource = Operators; CmbOperator.SelectedItem = Pick(Operators, info.Operator);
        CmbAssisted.ItemsSource = Assisted; CmbAssisted.SelectedItem = Pick(Assisted, info.Assisted);
        CmbBand.ItemsSource = Bands; CmbBand.SelectedItem = Pick(Bands, info.Band);
        CmbMode.ItemsSource = Modes; CmbMode.SelectedItem = Pick(Modes, info.Mode);
        CmbPower.ItemsSource = Powers; CmbPower.SelectedItem = Pick(Powers, info.Power);
        CmbStation.ItemsSource = Stations; CmbStation.SelectedItem = Pick(Stations, info.Station);

        TxtCallsign.Text = info.Callsign != "" ? info.Callsign : myCall;
        TxtContest.Text = info.Contest != "" ? info.Contest : contestId;
        TxtOperators.Text = info.Operators;
        TxtName.Text = info.Name;
        TxtAddress.Text = info.Address;
        TxtEmail.Text = info.Email;
        TxtClub.Text = info.Club;
        TxtLocation.Text = info.Location;
        TxtSoapbox.Text = info.Soapbox;
    }

    static string Pick(string[] list, string v) =>
        list.FirstOrDefault(x => x.Equals(v, StringComparison.OrdinalIgnoreCase)) ?? list[0];

    void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        if (TxtCallsign.Text.Trim() == "")
        {
            MessageBox.Show(this, "Укажите позывной для отчёта.", "Cabrillo");
            return;
        }
        if (TxtContest.Text.Trim() == "")
        {
            MessageBox.Show(this, "Укажите код контеста (CONTEST).", "Cabrillo");
            return;
        }

        _info.Callsign = TxtCallsign.Text.Trim().ToUpperInvariant();
        _info.Contest = TxtContest.Text.Trim().ToUpperInvariant();
        _info.Operator = (string)CmbOperator.SelectedItem;
        _info.Assisted = (string)CmbAssisted.SelectedItem;
        _info.Band = (string)CmbBand.SelectedItem;
        _info.Mode = (string)CmbMode.SelectedItem;
        _info.Power = (string)CmbPower.SelectedItem;
        _info.Station = (string)CmbStation.SelectedItem;
        _info.Operators = TxtOperators.Text.Trim();
        _info.Name = TxtName.Text.Trim();
        _info.Address = TxtAddress.Text.Trim();
        _info.Email = TxtEmail.Text.Trim();
        _info.Club = TxtClub.Text.Trim();
        _info.Location = TxtLocation.Text.Trim();
        _info.Soapbox = TxtSoapbox.Text.Trim();

        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = Loc.T("Сохранить отчёт Cabrillo"),
            Filter = Loc.T("Cabrillo (*.log)|*.log|Все файлы (*.*)|*.*"),
            DefaultExt = "log",
            AddExtension = true,
            FileName = $"{_info.Callsign.Replace('/', '-')}-{_info.Contest}.log"
        };
        if (dlg.ShowDialog(this) != true) return;

        try
        {
            var text = Cabrillo.Build(_info, _info.Callsign, _grid, _score, _qsos);
            File.WriteAllText(dlg.FileName, text, new System.Text.UTF8Encoding(false));
            MessageBox.Show(this, $"Сохранено: {dlg.FileName}\nСвязей: {_qsos.Count}", "Cabrillo");
            DialogResult = true;
        }
        catch (Exception ex)
        {
            AppLog.Write("Не удалось сохранить Cabrillo", ex);
            MessageBox.Show(this, ex.Message, "Cabrillo", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    void BtnCancel_Click(object sender, RoutedEventArgs e) => Close();
}
