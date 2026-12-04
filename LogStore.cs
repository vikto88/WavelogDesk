using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WavelogDesk;

/// <summary>Одна связь из журнала Wavelog (для отображения).</summary>
public class QsoRecord
{
    public string Utc { get; set; } = "";      // yyyy-MM-dd HH:mm
    public int Sec { get; set; }
    public string Call { get; set; } = "";
    public string Band { get; set; } = "";
    public string Freq { get; set; } = "";
    public string Mode { get; set; } = "";
    public string Rst { get; set; } = "";
    public string Name { get; set; } = "";
    public string Qth { get; set; } = "";
    public string Grid { get; set; } = "";
    public string Country { get; set; } = "";
    public string DxccId { get; set; } = "";
    public string Cqz { get; set; } = "";
    public string Ituz { get; set; } = "";
    public string Cont { get; set; } = "";
    public string Conf { get; set; } = "";   // что подтвердило связь: Q (бумажная QSL), L (LoTW), E (eQSL)
    public string Sent { get; set; } = "";   // что отправлено: Q, L, E
    public string Comment { get; set; } = "";
    public string Id { get; set; } = "";     // только автономный режим: внутренний идентификатор записи в базе
    public string RstS { get; set; } = "";
    public string RstR { get; set; } = "";
    public string ContestId { get; set; } = "";
    public string Stx { get; set; } = "";    // отправленный обмен (номер или текст)
    public string Srx { get; set; } = "";    // принятый обмен

    /// <summary>Настоящий номер DXCC (только цифры); в автономном режиме идентификатор страны — «P:префикс», и в экспорт он не попадает.</summary>
    [JsonIgnore]
    public string DxccNum => DxccId != "" && DxccId.All(char.IsAsciiDigit) ? DxccId : "";
}

/// <summary>Локальная копия журнала + id последней загруженной записи (для дельта-загрузки).</summary>
public class LogCache
{
    public const int CurrentVersion = 4;

    public int Version { get; set; }
    public long LastId { get; set; }
    public List<QsoRecord> Items { get; set; } = new();

    public static LogCache Create() => new LogCache { Version = CurrentVersion };

    static string PathFor(string url, string stationId)
    {
        var h = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(url.Trim().ToLowerInvariant())))[..8];
        var st = new string(stationId.Where(char.IsLetterOrDigit).ToArray());
        if (st == "") st = "0";
        return Path.Combine(AppSettings.Dir, $"log_{h}_{st}.json");
    }

    public static LogCache Load(string url, string stationId)
    {
        try
        {
            var p = PathFor(url, stationId);
            if (File.Exists(p))
            {
                var c = JsonSerializer.Deserialize<LogCache>(File.ReadAllText(p));
                // старый формат кэша (без DXCC) — загрузим журнал заново
                if (c != null && c.Version == CurrentVersion) return c;
            }
        }
        catch (Exception ex) { AppLog.Write("Не удалось прочитать кэш журнала", ex); }
        return Create();
    }

    public void Save(string url, string stationId)
    {
        try
        {
            Directory.CreateDirectory(AppSettings.Dir);
            File.WriteAllText(PathFor(url, stationId), JsonSerializer.Serialize(this));
        }
        catch (Exception ex) { AppLog.Write("Не удалось сохранить кэш журнала", ex); }
    }
}

public static class AdifParser
{
    /// <summary>Разбор ADIF в список записей (поле → значение). Устойчив к длинам в символах/байтах.</summary>
    public static List<Dictionary<string, string>> Parse(string adif)
    {
        var result = new List<Dictionary<string, string>>();
        var cur = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var b = Encoding.UTF8.GetBytes(adif);
        int i = 0;

        while (i < b.Length)
        {
            while (i < b.Length && b[i] != (byte)'<') i++;
            if (i >= b.Length) break;
            int close = i + 1;
            while (close < b.Length && b[close] != (byte)'>') close++;
            if (close >= b.Length) break;

            var tag = Encoding.ASCII.GetString(b, i + 1, close - i - 1);
            var parts = tag.Split(':');
            var name = parts[0].Trim().ToLowerInvariant();
            i = close + 1;

            if (name == "eoh") { cur.Clear(); continue; }
            if (name == "eor")
            {
                if (cur.Count > 0) result.Add(cur);
                cur = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                continue;
            }
            if (parts.Length < 2 || !int.TryParse(parts[1], out var len) || len < 0) continue;

            int end = i + len;
            bool ok = end <= b.Length;
            if (ok)
            {
                int k = end;
                while (k < b.Length && (b[k] == ' ' || b[k] == '\r' || b[k] == '\n' || b[k] == '\t')) k++;
                ok = k >= b.Length || b[k] == (byte)'<';
            }
            if (!ok)
            {
                // длина не сошлась (например, посчитана в символах) — берём до следующего '<'
                end = i;
                while (end < b.Length && b[end] != (byte)'<') end++;
            }
            var value = Encoding.UTF8.GetString(b, i, end - i).Trim();
            cur[name.ToUpperInvariant()] = value;
            i = end;
        }
        return result;
    }

    static string Get(Dictionary<string, string> d, string key) => d.TryGetValue(key, out var v) ? v : "";

    static string First(string a, string b) => a != "" ? a : b;

    static bool Yes(string v) => v is "Y" or "y" or "V" or "v";

    static string Flags(Dictionary<string, string> d, string qsl, string lotw, string eqsl)
    {
        var parts = new List<string>();
        if (Yes(Get(d, qsl))) parts.Add("Q");
        if (Yes(Get(d, lotw))) parts.Add("L");
        if (Yes(Get(d, eqsl))) parts.Add("E");
        return string.Join(" ", parts);
    }

    public static QsoRecord ToRecord(Dictionary<string, string> d)
    {
        var date = Get(d, "QSO_DATE");
        var time = Get(d, "TIME_ON").PadRight(6, '0');
        time = time.Length > 6 ? time[..6] : time;

        string utc;
        int sec = 0;
        if (DateTime.TryParseExact(date + time, "yyyyMMddHHmmss", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var dt))
        {
            utc = dt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            sec = dt.Second;
        }
        else
        {
            utc = (date + " " + time).Trim();
        }

        var mode = Get(d, "MODE");
        var sub = Get(d, "SUBMODE");
        if (sub != "") mode = mode + "/" + sub;

        var sent = Get(d, "RST_SENT");
        var rcvd = Get(d, "RST_RCVD");

        return new QsoRecord
        {
            Utc = utc,
            Sec = sec,
            Call = Get(d, "CALL"),
            Band = Get(d, "BAND").Trim().ToLowerInvariant(),
            Freq = Get(d, "FREQ"),
            Mode = mode,
            Rst = sent == "" && rcvd == "" ? "" : $"{sent}/{rcvd}",
            Name = First(Get(d, "NAME_INTL"), Get(d, "NAME")),
            Qth = First(Get(d, "QTH_INTL"), Get(d, "QTH")),
            Grid = Get(d, "GRIDSQUARE"),
            Country = Get(d, "COUNTRY"),
            DxccId = Get(d, "DXCC"),
            Cqz = Get(d, "CQZ"),
            Ituz = Get(d, "ITUZ"),
            Cont = Get(d, "CONT").ToUpperInvariant(),
            Conf = Flags(d, "QSL_RCVD", "LOTW_QSL_RCVD", "EQSL_QSL_RCVD"),
            Sent = Flags(d, "QSL_SENT", "LOTW_QSL_SENT", "EQSL_QSL_SENT"),
            Comment = First(Get(d, "COMMENT_INTL"), Get(d, "COMMENT")),
            RstS = sent,
            RstR = rcvd,
            ContestId = Get(d, "CONTEST_ID"),
            Stx = First(Get(d, "STX_STRING"), Get(d, "STX")),
            Srx = First(Get(d, "SRX_STRING"), Get(d, "SRX"))
        };
    }
}
