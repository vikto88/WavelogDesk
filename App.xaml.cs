using System.Threading;
using System.Windows;

namespace WavelogDesk;

public partial class App : Application
{
    public App()
    {
        DispatcherUnhandledException += (_, e) =>
        {
            AppLog.Write("Необработанная ошибка интерфейса", e.Exception);
            MessageBox.Show(e.Exception.Message + "\n\nПодробности записаны в журнал ошибок (Настройки → Сервис).",
                "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
            e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            AppLog.Write("Критическая ошибка", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            AppLog.Write("Ошибка фоновой задачи", e.Exception);
            e.SetObserved();
        };
    }

    static Mutex? _single;

    protected override void OnStartup(StartupEventArgs e)
    {
        // единственный экземпляр: два окна с одним журналом затирали бы изменения друг друга
        _single = new Mutex(true, @"Local\WavelogDesk-single-instance", out bool first);
        if (!first)
        {
            MessageBox.Show("WavelogDesk уже запущен. Найдите его значок на панели задач или в области уведомлений.",
                "WavelogDesk", MessageBoxButton.OK, MessageBoxImage.Information);
            _single = null;
            Shutdown();
            return;
        }

        AppLog.Cleanup();
        AppLog.Write($"Запуск WavelogDesk {Updater.CurrentText}");

        // тема и размер шрифта применяются до создания окон
        var s = AppSettings.Load();
        Loc.Init(s.Language);
        ThemeManager.Apply(s.Theme, s.FontSize);
        base.OnStartup(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _single?.ReleaseMutex(); } catch { }
        _single?.Dispose();
        base.OnExit(e);
    }
}
