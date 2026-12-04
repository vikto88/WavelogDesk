using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace WavelogDesk;

/// <summary>Страна (единица DXCC) из файла cty.dat.</summary>
public class CtyEntity
{
    public string Name = "";
    public string Prefix = "";       // основной префикс без «*»
    public string Cont = "";
    public int Cqz, Ituz;
    public double Lat, Lon;          // долгота: восток положительный
    public bool Wae;                 // «*» в файле: единица WAE, а не DXCC
    public CtyEntity? Parent;        // для WAE-единицы — основная страна DXCC (Сицилия → Италия)

    /// <summary>Идентификатор страны в журнале. Не номер DXCC, а «P:» + основной префикс.</summary>
    public string Key => "P:" + (Parent ?? this).Prefix;
}

/// <summary>Результат поиска по позывному: страна и параметры именно этого префикса (зоны могут отличаться от страны).</summary>
public class CtyHit
{
    public CtyEntity Entity = null!;
    public int Cqz, Ituz;
    public string Cont = "";
    public double Lat, Lon;

    public string Name => (Entity.Parent ?? Entity).Name;
    public string Key => Entity.Key;
    public string Prefix => (Entity.Parent ?? Entity).Prefix;
}

/// <summary>
/// База префиксов country-files.com (cty.dat, AD1C): страна, зоны CQ/ITU, континент и координаты по позывному.
/// Нужна автономному режиму: без Wavelog некому определить страну. Кэш: %AppData%\WavelogDesk\cty.dat.
/// </summary>
public static class CtyDb
{
    class Alias
    {
        public CtyEntity E = null!;
        public int? Cqz, Ituz;
        public string? Cont;
        public double? Lat, Lon;
    }

    // Адреса перебираются по порядку; свой адрес из настроек проверяется первым.
    static readonly string[] DefaultUrls =
    {
        "https://www.country-files.com/bigcty/cty.dat",
        "https://www.country-files.com/cty/cty.dat",
        "https://www.country-files.com/bigcty/download/bigcty.zip",
    };

    // WAE-единицы cty.dat → страна DXCC, в которую они входят
    static readonly Dictionary<string, string> WaeParents = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Sicily"] = "Italy",
        ["Balearic Islands"] = "Spain",
        ["Shetland Islands"] = "Scotland",
        ["Bear Island"] = "Svalbard",
        ["European Turkey"] = "Asiatic Turkey",
    };

    // Суффиксы, которые страну не меняют
    static readonly HashSet<string> NeutralSuffixes = new(StringComparer.OrdinalIgnoreCase)
        { "P", "M", "QRP", "QRPP", "LH", "T", "R", "MOBILE", "PORTABLE" };

    static readonly Regex AliasRx = new(
        @"^(=?)([A-Z0-9/]+?)(?:\((\d+)\))?(?:\[(\d+)\])?(?:<(-?[\d.]+)/(-?[\d.]+)>)?(?:\{([A-Z]{2})\})?(?:~(-?[\d.]+)~)?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    static readonly HttpClient Http = CreateHttp();
    static readonly object Sync = new();

    static Dictionary<string, Alias> _prefixes = new();
    static Dictionary<string, Alias> _calls = new();
    static int _maxLen = 1;
    static bool _busy;

    public static bool Loaded { get; private set; }
    public static int EntityCount { get; private set; }
    public static int PrefixCount { get; private set; }
    public static string Version { get; private set; } = "";

    public static string CachePath => Path.Combine(AppSettings.Dir, "cty.dat");

    static HttpClient CreateHttp()
    {
        var h = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("WavelogDesk");
        return h;
    }

    public static string StatusText
    {
        get
        {
            if (!Loaded) return "База префиксов не загружена: страна и зоны по позывному не определяются.";
            var when = File.Exists(CachePath) ? File.GetLastWriteTime(CachePath).ToString("yyyy-MM-dd") : "—";
            return $"Загружено: стран {EntityCount}, префиксов {PrefixCount:N0}" +
                   (Version != "" ? $", версия {Version}" : "") + $". Файл от {when}.";
        }
    }

    // ---------- загрузка ----------

    /// <summary>Быстро (без сети) подгружает сохранённый файл. Безопасно вызывать много раз.</summary>
    public static bool LoadCached()
    {
        if (Loaded) return true;
        try
        {
            if (!File.Exists(CachePath)) return false;
            return Apply(File.ReadAllText(CachePath, Encoding.UTF8));
        }
        catch (Exception ex)
        {
            AppLog.Write("Не удалось прочитать cty.dat", ex);
            return false;
        }
    }

    static bool IsStale() =>
        !File.Exists(CachePath) || File.GetLastWriteTime(CachePath) < DateTime.Now.AddDays(-45);

    /// <summary>
    /// Гарантирует наличие базы: берёт сохранённую, при её отсутствии или старости (45 дней) скачивает свежую.
    /// Changed = true, если загружены новые данные (журнал стоит пересчитать).
    /// </summary>
    public static async Task<(bool Ok, string Message, bool Changed)> EnsureAsync(string customUrl = "", bool force = false)
    {
        lock (Sync)
        {
            if (_busy) return (true, "", false);   // загрузка уже идёт, её результат покажет тот, кто запустил
            _busy = true;
        }

        try
        {
            if (!Loaded) LoadCached();
            if (!force && Loaded && !IsStale()) return (true, "", false);

            var urls = new List<string>();
            if (!string.IsNullOrWhiteSpace(customUrl)) urls.Add(customUrl.Trim());
            urls.AddRange(DefaultUrls);

            string lastError = "";
            foreach (var url in urls)
            {
                try
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                    var bytes = await Http.GetByteArrayAsync(url, cts.Token);
                    var text = await Task.Run(() => ExtractText(bytes));
                    if (!Apply(text))
                    {
                        lastError = "файл по адресу " + url + " не похож на cty.dat";
                        continue;
                    }
                    Save(text);
                    return (true, "", true);
                }
                catch (Exception ex)
                {
                    lastError = ex is HttpRequestException || ex is TaskCanceledException || ex is OperationCanceledException
                        ? "нет доступа к country-files.com (проверьте интернет)"
                        : ex.Message;
                    AppLog.Write("cty.dat: не удалось скачать " + url, ex);
                }
            }

            if (Loaded) return (true, "не удалось обновить (" + lastError + "), используется сохранённая база", false);
            return (false, lastError, false);
        }
        finally
        {
            lock (Sync) _busy = false;
        }
    }

    /// <summary>Берёт cty.dat (или zip с ним), скачанный пользователем вручную.</summary>
    public static (bool Ok, string Message) ImportFile(string path)
    {
        try
        {
            var text = ExtractText(File.ReadAllBytes(path));
            if (!Apply(text)) return (false, "Файл не похож на cty.dat (не найдено достаточно стран и префиксов).");
            Save(text);
            return (true, "");
        }
        catch (Exception ex)
        {
            AppLog.Write("cty.dat: не удалось импортировать файл", ex);
            return (false, ex.Message);
        }
    }

    static void Save(string text)
    {
        try
        {
            Directory.CreateDirectory(AppSettings.Dir);
            File.WriteAllText(CachePath, text, new UTF8Encoding(false));
        }
        catch (Exception ex) { AppLog.Write("Не удалось сохранить cty.dat", ex); }
    }

    /// <summary>Из скачанных байтов получает текст cty.dat: файл как есть или первый cty.dat из zip.</summary>
    static string ExtractText(byte[] bytes)
    {
        if (bytes.Length > 4 && bytes[0] == (byte)'P' && bytes[1] == (byte)'K')
        {
            using var ms = new MemoryStream(bytes);
            using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
            var entry = zip.Entries.FirstOrDefault(e => e.Name.Equals("cty.dat", StringComparison.OrdinalIgnoreCase))
                        ?? zip.Entries.FirstOrDefault(e => e.Name.EndsWith(".dat", StringComparison.OrdinalIgnoreCase))
                        ?? throw new InvalidDataException("в архиве нет файла cty.dat");
            using var s = entry.Open();
            using var r = new StreamReader(s, Encoding.Latin1);
            return r.ReadToEnd();
        }
        return Encoding.Latin1.GetString(bytes);
    }

    // ---------- разбор ----------

    static bool Apply(string text)
    {
        var parsed = Parse(text, out var entities, out var prefixes, out var calls, out var ver);
        if (!parsed || entities < 100 || prefixes.Count < 500) return false;

        _prefixes = prefixes;
        _calls = calls;
        _maxLen = prefixes.Keys.Max(k => k.Length);
        EntityCount = entities;
        PrefixCount = prefixes.Count + calls.Count;
        Version = ver;
        Loaded = true;
        return true;
    }

    static double D(string s) => double.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);

    /// <summary>
    /// Формат cty.dat: запись = «Страна: CQ: ITU: Континент: Широта: Долгота(запад +): Часовой пояс: Префикс:»,
    /// затем алиасы через запятую до «;». У алиаса возможны (CQ) [ITU] &lt;шир/долг&gt; {континент} ~пояс~; «=» — точный позывной.
    /// </summary>
    static bool Parse(string text, out int entityCount, out Dictionary<string, Alias> prefixes,
                      out Dictionary<string, Alias> calls, out string version)
    {
        prefixes = new Dictionary<string, Alias>(StringComparer.Ordinal);
        calls = new Dictionary<string, Alias>(StringComparer.Ordinal);
        version = "";
        entityCount = 0;

        var all = new List<CtyEntity>();
        var records = text.Replace("\r", "").Split(';');

        foreach (var rec in records)
        {
            var parts = rec.Split(':', 9);
            if (parts.Length < 9) continue;

            CtyEntity e;
            try
            {
                var prefix = parts[7].Trim();
                bool wae = prefix.StartsWith('*');
                if (wae) prefix = prefix[1..];
                e = new CtyEntity
                {
                    Name = parts[0].Trim(),
                    Cqz = int.Parse(parts[1].Trim(), CultureInfo.InvariantCulture),
                    Ituz = int.Parse(parts[2].Trim(), CultureInfo.InvariantCulture),
                    Cont = parts[3].Trim().ToUpperInvariant(),
                    Lat = D(parts[4].Trim()),
                    Lon = -D(parts[5].Trim()),       // в файле запад положителен
                    Prefix = prefix,
                    Wae = wae
                };
            }
            catch { continue; }
            if (e.Name == "" || e.Prefix == "") continue;

            all.Add(e);

            var baseAlias = new Alias { E = e };
            prefixes.TryAdd(e.Prefix, baseAlias);

            foreach (var raw in parts[8].Split(','))
            {
                var tok = new string(raw.Where(c => !char.IsWhiteSpace(c)).ToArray()).ToUpperInvariant();
                if (tok == "") continue;

                if (tok.Length == 11 && tok.StartsWith("VER") && tok[3..].All(char.IsAsciiDigit))
                {
                    version = tok[3..];
                    continue;
                }

                var m = AliasRx.Match(tok);
                if (!m.Success) continue;

                var a = new Alias { E = e };
                if (m.Groups[3].Success) a.Cqz = int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
                if (m.Groups[4].Success) a.Ituz = int.Parse(m.Groups[4].Value, CultureInfo.InvariantCulture);
                if (m.Groups[5].Success && m.Groups[6].Success)
                {
                    try { a.Lat = D(m.Groups[5].Value); a.Lon = -D(m.Groups[6].Value); } catch { }
                }
                if (m.Groups[7].Success) a.Cont = m.Groups[7].Value;

                var key = m.Groups[2].Value;
                if (m.Groups[1].Value == "=") calls[key] = a;
                else prefixes[key] = a;
            }
        }

        // WAE-единицы приравниваем к их стране DXCC
        var byName = all.Where(x => !x.Wae).GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        foreach (var e in all.Where(x => x.Wae))
            if (WaeParents.TryGetValue(e.Name, out var pn) && byName.TryGetValue(pn, out var parent))
                e.Parent = parent;

        entityCount = all.Count;
        return all.Count > 0;
    }

    // ---------- поиск ----------

    static CtyHit Hit(Alias a)
    {
        var e = a.E;
        return new CtyHit
        {
            Entity = e,
            Cqz = a.Cqz ?? e.Cqz,
            Ituz = a.Ituz ?? e.Ituz,
            Cont = a.Cont ?? e.Cont,
            Lat = a.Lat ?? e.Lat,
            Lon = a.Lon ?? e.Lon
        };
    }

    static Alias? ByPrefix(string s)
    {
        for (int len = Math.Min(s.Length, _maxLen); len >= 1; len--)
            if (_prefixes.TryGetValue(s[..len], out var a)) return a;
        return null;
    }

    static string ReplaceAreaDigit(string call, char digit)
    {
        int i = call.Length - 1;
        while (i >= 0 && !char.IsAsciiDigit(call[i])) i--;
        if (i < 0) return call;
        return call[..i] + digit + call[(i + 1)..];
    }

    /// <summary>Страна, зоны и континент по позывному (в том числе с «/»: DL/UK8APK, UK8APK/P, UK8APK/9). null — не определить.</summary>
    public static CtyHit? Lookup(string callsign)
    {
        if (!Loaded || string.IsNullOrWhiteSpace(callsign)) return null;
        var call = callsign.Trim().ToUpperInvariant();

        if (_calls.TryGetValue(call, out var exact)) return Hit(exact);

        var parts = call.Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (parts.Count == 0) return null;
        if (parts.Count > 1 && parts[^1] is "MM" or "AM") return null;   // море и воздух: страны нет

        // служебные суффиксы (/P, /M, /QRP…) страну не меняют; префикс-обозначение в начале («MM/DL1ABC» — Шотландия) не трогаем
        while (parts.Count > 1 && NeutralSuffixes.Contains(parts[^1])) parts.RemoveAt(parts.Count - 1);

        string baseCall;
        string? designator = null;

        if (parts.Count == 1)
        {
            baseCall = parts[0];
        }
        else
        {
            var a = parts[0];
            var b = parts[1];
            if (b.Length == 1 && char.IsAsciiDigit(b[0])) { baseCall = ReplaceAreaDigit(a, b[0]); }
            else if (a.Length == 1 && char.IsAsciiDigit(a[0])) { baseCall = ReplaceAreaDigit(b, a[0]); }
            else if (a.Length <= b.Length) { designator = a; baseCall = b; }
            else { designator = b; baseCall = a; }
        }

        if (_calls.TryGetValue(baseCall, out var ex2) && designator == null) return Hit(ex2);

        Alias? found = null;
        if (designator != null) found = ByPrefix(designator);
        found ??= ByPrefix(baseCall);
        return found == null ? null : Hit(found);
    }
}
