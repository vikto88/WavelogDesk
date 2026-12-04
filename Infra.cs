using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace WavelogDesk;

/// <summary>Шифрование секретов средствами Windows (DPAPI, привязка к текущему пользователю).</summary>
public static class Secret
{
    public static string Protect(string plain)
    {
        if (string.IsNullOrEmpty(plain)) return "";
        var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), null, DataProtectionScope.CurrentUser);
        return Convert.ToBase64String(bytes);
    }

    public static string Unprotect(string enc)
    {
        if (string.IsNullOrEmpty(enc)) return "";
        try
        {
            var bytes = ProtectedData.Unprotect(Convert.FromBase64String(enc), null, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(bytes);
        }
        catch (Exception ex)
        {
            // например, файл настроек скопирован под другой учётной записью Windows
            AppLog.Write("Не удалось расшифровать ключ (другая учётная запись Windows?)", ex);
            return "";
        }
    }
}

/// <summary>Простой журнал ошибок: %AppData%\WavelogDesk\logs\app-ГГГГММДД.log</summary>
public static class AppLog
{
    static readonly object Gate = new();

    public static string DirPath => Path.Combine(AppSettings.Dir, "logs");

    public static void Write(string message, Exception? ex = null)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(DirPath);
                var file = Path.Combine(DirPath, $"app-{DateTime.Now:yyyyMMdd}.log");
                var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {message}";
                if (ex != null) line += Environment.NewLine + ex;
                File.AppendAllText(file, line + Environment.NewLine);
            }
        }
        catch { }
    }

    public static void Cleanup(int keepDays = 14)
    {
        try
        {
            if (!Directory.Exists(DirPath)) return;
            foreach (var f in Directory.GetFiles(DirPath, "app-*.log"))
                if (File.GetLastWriteTime(f) < DateTime.Now.AddDays(-keepDays)) File.Delete(f);
        }
        catch { }
    }
}

public record UpdateInfo(string Version, string Url, string Notes);

/// <summary>Проверка обновлений по JSON: {"version":"1.1.4","url":"...","notes":"..."} или ответ GitHub Releases API.</summary>
public static class Updater
{
    static readonly HttpClient Http = CreateHttp();

    static HttpClient CreateHttp()
    {
        var h = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("WavelogDesk");
        return h;
    }

    public static Version Current => Assembly.GetExecutingAssembly().GetName().Version ?? new Version(1, 0, 0);

    public static string CurrentText => $"{Current.Major}.{Current.Minor}.{Math.Max(0, Current.Build)}";

    public static async Task<(bool Ok, string Message, UpdateInfo? Info)> CheckAsync(string url)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            using var resp = await Http.GetAsync(url, cts.Token);
            var body = await resp.Content.ReadAsStringAsync(cts.Token);
            if (!resp.IsSuccessStatusCode) return (false, $"HTTP {(int)resp.StatusCode}", null);

            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;

            string S(params string[] names)
            {
                if (root.ValueKind != JsonValueKind.Object) return "";
                foreach (var n in names)
                    if (root.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String)
                        return v.GetString() ?? "";
                return "";
            }

            var ver = S("version", "tag_name").Trim().TrimStart('v', 'V');
            var link = S("url", "html_url", "download_url");
            var notes = S("notes", "body");

            if (!Version.TryParse(ver, out var remote))
                return (false, "Не удалось разобрать номер версии: «" + ver + "»", null);

            var cur = Current;
            var curV = new Version(cur.Major, cur.Minor, Math.Max(0, cur.Build));
            var remV = new Version(remote.Major, remote.Minor, Math.Max(0, remote.Build));
            if (remV > curV) return (true, "Доступна версия " + ver, new UpdateInfo(ver, link, notes));
            return (true, "У вас последняя версия (" + CurrentText + ")", null);
        }
        catch (JsonException)
        {
            return (false, "Ответ сервера не похож на JSON с версией.", null);
        }
        catch (Exception ex)
        {
            return (false, ex is OperationCanceledException ? "таймаут 15 с" : ex.Message, null);
        }
    }
}

public static class Shell
{
    public static void Open(string target)
    {
        try
        {
            if (!Uri.TryCreate(target, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https")) return;
            Process.Start(new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex) { AppLog.Write("Не удалось открыть ссылку", ex); }
    }

    public static void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + path + "\"") { UseShellExecute = true });
        }
        catch (Exception ex) { AppLog.Write("Не удалось открыть папку", ex); }
    }
}
