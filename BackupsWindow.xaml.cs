using System.Diagnostics;
using System.Windows;

namespace WavelogDesk;

public class BackupRow
{
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    public string TimeText { get; set; } = "";
    public string CountText { get; set; } = "";
    public string SizeText { get; set; } = "";
}

public partial class BackupsWindow : Window
{
    readonly LocalLog _log;

    /// <summary>true, если журнал был восстановлен и главному окну нужно перечитать данные.</summary>
    public bool Restored { get; private set; }

    public BackupsWindow(LocalLog log)
    {
        InitializeComponent();
        _log = log;
        Reload();
    }

    void Reload()
    {
        var rows = LocalLog.ListBackups().Select(b => new BackupRow
        {
            Path = b.Path,
            Name = b.Name,
            TimeText = b.Time.ToString("yyyy-MM-dd HH:mm"),
            CountText = b.Count >= 0 ? b.Count.ToString() : "?",
            SizeText = b.Size < 1024 * 1024 ? $"{Math.Max(1, b.Size / 1024)} КБ" : $"{b.Size / 1024.0 / 1024.0:0.0} МБ"
        }).ToList();
        GridBackups.ItemsSource = rows;
        if (rows.Count > 0) GridBackups.SelectedIndex = 0;
        BtnRestore.IsEnabled = rows.Count > 0;
    }

    void BtnMakeNow_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(LocalLog.BackupDir);
            _log.MakeBackup(Path.Combine(LocalLog.BackupDir, $"mylog-manual-{DateTime.Now:yyyyMMdd-HHmmss}.db"));
            Reload();
        }
        catch (Exception ex)
        {
            AppLog.Write("Не удалось сделать копию журнала", ex);
            MessageBox.Show(this, ex.Message, "Копия не создана", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    void BtnOpenDir_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(LocalLog.BackupDir);
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + LocalLog.BackupDir + "\"") { UseShellExecute = true });
        }
        catch (Exception ex) { AppLog.Write("Не удалось открыть папку копий", ex); }
    }

    void GridBackups_DoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (GridBackups.SelectedItem != null) BtnRestore_Click(sender, e);
    }

    void BtnRestore_Click(object sender, RoutedEventArgs e)
    {
        if (GridBackups.SelectedItem is not BackupRow row) return;

        var ask = MessageBox.Show(this,
            $"Заменить текущий журнал копией «{row.Name}» ({row.CountText} связей)?\n\n" +
            "Текущий журнал будет сохранён в backup как «before-restore-…».",
            "Восстановление", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (ask != MessageBoxResult.Yes) return;

        try
        {
            _log.Restore(row.Path);
            Restored = true;
            MessageBox.Show(this, $"Журнал восстановлен: {_log.Count} связей.", "Готово",
                MessageBoxButton.OK, MessageBoxImage.Information);
            DialogResult = true;
        }
        catch (Exception ex)
        {
            AppLog.Write("Не удалось восстановить журнал", ex);
            MessageBox.Show(this, ex.Message, "Не удалось восстановить", MessageBoxButton.OK, MessageBoxImage.Warning);
            Reload();
        }
    }

    void BtnClose_Click(object sender, RoutedEventArgs e) => Close();
}
