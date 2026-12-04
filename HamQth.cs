using System.Net.Http;
using System.Xml.Linq;

namespace WavelogDesk;

public record HamQthInfo(string Name, string Qth, string Grid, string Country);

/// <summary>Поиск позывных в базе HamQTH (бесплатная регистрация на hamqth.com). Нужен логин и пароль.</summary>
public static class HamQth
{
    const string Endpoint = "https://www.hamqth.com/xml.php";
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(12) };

    static string _session = "";
    static DateTime _sessionAt;
    static string _sessionUser = "";

    static string Esc(string s) => Uri.EscapeDataString(s);

    static XElement? Parse(string xml)
    {
        try
        {
            var doc = XDocument.Parse(xml);
            return doc.Root;
        }
        catch { return null; }
    }

    // у HamQTH элементы лежат в пространстве имён http://www.hamqth.com; сравниваем по локальному имени
    static string Val(XElement? parent, string name) =>
        parent?.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim() ?? "";

    static XElement? Child(XElement? parent, string name) =>
        parent?.Elements().FirstOrDefault(e => e.Name.LocalName == name);

    /// <summary>Вход. Возвращает (успех, сообщение). Идентификатор сессии живёт около часа и запоминается.</summary>
    public static async Task<(bool Ok, string Message)> LoginAsync(string user, string pass)
    {
        try
        {
            var body = await Http.GetStringAsync($"{Endpoint}?u={Esc(user)}&p={Esc(pass)}");
            var root = Parse(body);
            var session = Child(root, "session");
            var id = Val(session, "session_id");
            if (id != "")
            {
                _session = id; _sessionAt = DateTime.UtcNow; _sessionUser = user;
                return (true, "Вход выполнен");
            }
            var err = Val(session, "error");
            return (false, err != "" ? err : "HamQTH не вернул идентификатор сессии");
        }
        catch (Exception ex)
        {
            return (false, "Нет связи с HamQTH: " + ex.Message);
        }
    }

    /// <summary>Данные позывного или null, если не найден / HamQTH недоступен / не заданы логин и пароль.</summary>
    public static async Task<HamQthInfo?> LookupAsync(string call, string user, string pass)
    {
        if (user == "" || pass == "" || call.Length < 3) return null;

        for (int attempt = 0; attempt < 2; attempt++)
        {
            if (_session == "" || _sessionUser != user || (DateTime.UtcNow - _sessionAt).TotalMinutes > 50)
            {
                var (ok, _) = await LoginAsync(user, pass);
                if (!ok) return null;
            }

            try
            {
                var body = await Http.GetStringAsync($"{Endpoint}?id={Esc(_session)}&callsign={Esc(call)}&prg=WavelogDesk");
                var root = Parse(body);
                var search = Child(root, "search");
                if (search != null)
                {
                    var name = Val(search, "nick");
                    if (name == "") name = Val(search, "adr_name").Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
                    return new HamQthInfo(name, Val(search, "qth"), Val(search, "grid").ToUpperInvariant(), Val(search, "country"));
                }

                var session = Child(root, "session");
                var err = Val(session, "error");
                if (err.Contains("expired", StringComparison.OrdinalIgnoreCase) || err.Contains("does not exist", StringComparison.OrdinalIgnoreCase))
                {
                    _session = "";   // сессия устарела — войдём заново и повторим
                    continue;
                }
                return null;         // «Callsign not found» и прочее
            }
            catch (Exception ex)
            {
                AppLog.Write("Ошибка запроса к HamQTH", ex);
                return null;
            }
        }
        return null;
    }
}
