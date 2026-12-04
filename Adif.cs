using System.Globalization;
using System.Text;

namespace WavelogDesk;

public static class Adif
{
    public static string F(string name, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        value = value.Trim();
        // длина считается в байтах UTF-8 (так делает разбор в PHP на стороне Wavelog)
        return $"<{name}:{Encoding.UTF8.GetByteCount(value)}>{value} ";
    }

    public static bool IsAscii(string s) => s.All(c => c < 128);

    /// <summary>
    /// Текстовое поле. При intl=true и не-ASCII значении в обычное поле пишется транслитерация,
    /// а оригинал уходит в «ИМЯ_INTL» (так требует стандарт ADIF: LoTW и ряд программ отвергают не-ASCII в обычных полях).
    /// </summary>
    public static string Text(string name, string? value, bool intl)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        value = value.Trim();
        if (!intl || IsAscii(value)) return F(name, value);
        return F(name, Translit.ToAscii(value)) + F(name + "_INTL", value);
    }

    // поля, у которых в ADIF есть вариант *_INTL
    static readonly HashSet<string> IntlFields = new(StringComparer.OrdinalIgnoreCase)
        { "NAME", "QTH", "COMMENT", "MY_NAME", "MY_CITY", "MY_RIG", "MY_ANTENNA", "ADDRESS", "NOTES" };

    /// <summary>Записывает значение в словарь записи так же, как Text: обычное поле — ASCII, оригинал — в *_INTL.</summary>
    public static void SetText(Dictionary<string, string> d, string key, string value)
    {
        key = key.ToUpperInvariant();
        value = (value ?? "").Trim();
        d.Remove(key + "_INTL");
        if (value == "") { d.Remove(key); return; }
        if (IsAscii(value)) { d[key] = value; return; }
        d[key] = Translit.ToAscii(value);
        d[key + "_INTL"] = value;
    }

    /// <summary>Приводит запись из чужого файла к виду «ASCII + *_INTL», диапазон — к нижнему регистру (20M → 20m).</summary>
    public static void Normalize(Dictionary<string, string> d)
    {
        foreach (var key in IntlFields)
        {
            var intlKey = key + "_INTL";
            d.TryGetValue(key, out var v);
            d.TryGetValue(intlKey, out var iv);
            v ??= ""; iv ??= "";

            if (iv != "")
            {
                if (v == "" || !IsAscii(v)) d[key] = Translit.ToAscii(iv);
            }
            else if (v != "" && !IsAscii(v))
            {
                d[intlKey] = v;
                d[key] = Translit.ToAscii(v);
            }
        }
        if (d.TryGetValue("BAND", out var b) && b != "") d["BAND"] = b.Trim().ToLowerInvariant();
    }

    /// <summary>Запись для Wavelog: он принимает UTF-8 в обычных полях, поэтому оригинал из *_INTL возвращается в основное поле.</summary>
    public static string FromDictUtf8(Dictionary<string, string> d)
    {
        var fields = new List<KeyValuePair<string, string>>();
        foreach (var kv in d)
        {
            var k = kv.Key.ToUpperInvariant();
            if (k.EndsWith("_INTL") || k.StartsWith("APP_WAVELOGDESK_")) continue;
            var v = d.TryGetValue(k + "_INTL", out var iv) && iv != "" ? iv : kv.Value;
            fields.Add(new(k, v));
        }
        return FromDict(fields);
    }

    public static string Build(QsoData q, bool intl = false)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.Append(F("CALL", q.Call));
        sb.Append(F("QSO_DATE", q.StartUtc.ToString("yyyyMMdd", inv)));
        sb.Append(F("TIME_ON", q.StartUtc.ToString("HHmmss", inv)));
        sb.Append(F("QSO_DATE_OFF", q.EndUtc.ToString("yyyyMMdd", inv)));
        sb.Append(F("TIME_OFF", q.EndUtc.ToString("HHmmss", inv)));
        sb.Append(F("BAND", q.Band));
        if (q.FreqMHz > 0) sb.Append(F("FREQ", q.FreqMHz.ToString("0.000000", inv)));
        sb.Append(F("MODE", q.Mode));
        sb.Append(F("SUBMODE", q.Submode));
        sb.Append(F("RST_SENT", q.RstSent));
        sb.Append(F("RST_RCVD", q.RstRcvd));
        sb.Append(F("CONTEST_ID", q.ContestId));
        sb.Append(F("STX", q.Stx));
        sb.Append(F("SRX", q.Srx));
        sb.Append(F("STX_STRING", q.StxString));
        sb.Append(F("SRX_STRING", q.SrxString));
        sb.Append(Text("NAME", q.Name, intl));
        sb.Append(Text("QTH", q.Qth, intl));
        sb.Append(F("GRIDSQUARE", q.Grid));
        sb.Append(Text("COMMENT", q.Comment, intl));
        if (q.Power > 0) sb.Append(F("TX_PWR", q.Power.ToString(inv)));
        foreach (var kv in q.Extra)
            sb.Append(IntlFields.Contains(kv.Key) ? Text(kv.Key, kv.Value, intl) : F(kv.Key, kv.Value));
        sb.Append("<EOR>");
        return sb.ToString();
    }

    /// <summary>Запись из набора «поле → значение» (порядок полей сохраняется).</summary>
    public static string FromDict(IEnumerable<KeyValuePair<string, string>> fields)
    {
        var sb = new StringBuilder();
        foreach (var kv in fields) sb.Append(F(kv.Key.ToUpperInvariant(), kv.Value));
        sb.Append("<EOR>");
        return sb.ToString();
    }

    /// <summary>Заголовок ADIF-файла.</summary>
    public static string Header()
    {
        var sb = new StringBuilder();
        sb.AppendLine("WavelogDesk ADIF log");
        sb.AppendLine(F("ADIF_VER", "3.1.4") + F("PROGRAMID", "WavelogDesk") + F("PROGRAMVERSION", Updater.CurrentText) + "<EOH>");
        sb.AppendLine();
        return sb.ToString();
    }

    /// <summary>Режим из списка программы → пара «MODE, SUBMODE» для ADIF.</summary>
    public static (string Mode, string Sub) SplitMode(string m) => m.ToUpperInvariant() switch
    {
        "FT4" => ("MFSK", "FT4"),
        "JS8" => ("MFSK", "JS8"),
        "PSK31" => ("PSK", "PSK31"),
        var x => (x, "")
    };
}

public static class Bands
{
    static readonly (double Lo, double Hi, string Name)[] Table =
    {
        (0.1357, 0.1378, "2190m"), (0.472, 0.479, "630m"), (1.8, 2.0, "160m"),
        (3.5, 4.0, "80m"), (5.06, 5.45, "60m"), (7.0, 7.3, "40m"),
        (10.1, 10.15, "30m"), (14.0, 14.35, "20m"), (18.068, 18.168, "17m"),
        (21.0, 21.45, "15m"), (24.89, 24.99, "12m"), (28.0, 29.7, "10m"),
        (50.0, 54.0, "6m"), (70.0, 71.0, "4m"), (144.0, 148.0, "2m"),
        (430.0, 440.0, "70cm"), (1240.0, 1300.0, "23cm")
    };

    public static string Find(double mhz)
    {
        foreach (var b in Table)
            if (mhz >= b.Lo && mhz <= b.Hi) return b.Name;
        return "";
    }
}
