using System.Globalization;
using System.Text;

namespace WavelogDesk;

/// <summary>Индекс журнала: быстрые проверки на дубль, «новое» DXCC/локатор, данные для карты.</summary>
public class LogIndex
{
    public HashSet<string> Dxcc = new();
    public HashSet<string> DxccBand = new();
    public HashSet<string> Grids = new();
    public HashSet<string> GridBand = new();
    public Dictionary<string, List<QsoRecord>> ByCall = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, (int Count, bool Conf)> GridInfo = new();
    public Dictionary<string, List<QsoRecord>> ByGrid = new();   // связи по квадрату, от новых к старым
    public int Count;

    public static string Grid4(string g)
    {
        g = (g ?? "").Trim().ToUpperInvariant();
        return g.Length >= 4 ? g[..4] : "";
    }

    public static LogIndex Build(IEnumerable<QsoRecord> items)
    {
        var ix = new LogIndex();
        foreach (var r in items)
        {
            ix.Count++;
            var band = r.Band.ToLowerInvariant();
            bool conf = r.Conf != "";

            if (r.DxccId != "" && r.DxccId != "0")
            {
                ix.Dxcc.Add(r.DxccId);
                ix.DxccBand.Add(r.DxccId + "|" + band);
            }

            var g = Grid4(r.Grid);
            if (g != "")
            {
                ix.Grids.Add(g);
                ix.GridBand.Add(g + "|" + band);
                ix.GridInfo.TryGetValue(g, out var gi);
                ix.GridInfo[g] = (gi.Count + 1, gi.Conf || conf);
                if (!ix.ByGrid.TryGetValue(g, out var glist))
                {
                    glist = new List<QsoRecord>();
                    ix.ByGrid[g] = glist;
                }
                glist.Add(r);
            }

            if (r.Call != "")
            {
                if (!ix.ByCall.TryGetValue(r.Call, out var list))
                {
                    list = new List<QsoRecord>();
                    ix.ByCall[r.Call] = list;
                }
                list.Add(r); // журнал отсортирован от новых к старым — [0] самая свежая
            }
        }
        return ix;
    }

    /// <summary>Позывные, начинающиеся с введённых символов (но не равные им).</summary>
    public List<string> Similar(string typed, int max)
    {
        if (typed.Length < 3) return new List<string>();
        var found = new List<(string Call, string Utc)>();
        foreach (var kv in ByCall)
        {
            if (kv.Key.Length > typed.Length &&
                kv.Key.StartsWith(typed, StringComparison.OrdinalIgnoreCase))
                found.Add((kv.Key, kv.Value[0].Utc));
        }
        return found.OrderByDescending(x => x.Utc, StringComparer.Ordinal)
                    .Take(max).Select(x => x.Call).ToList();
    }
}

public class StatRow
{
    string _label = "";
    public string Label { get => _label; set => _label = Loc.T(value); }
    public int Count { get; set; }
    public int Max { get; set; } = 1;
    public string? TotalText { get; set; }
    public double BarHeight { get; set; }
    public string Tip { get; set; } = "";
    public string CountText => TotalText ?? Count.ToString();
}

public class LogStatsData
{
    public int Total, Today, Month, Year, Dxcc, Grids;
    public List<StatRow> Bands = new();
    public List<StatRow> Modes = new();
    public List<StatRow> Countries = new();
    public List<StatRow> Years = new();
    public List<StatRow> Progress = new();
    public List<StatRow> Hours = new();
    public List<StatRow> Months = new();

    public static string ModeLabel(string m)
    {
        var parts = (m ?? "").Split('/');
        var main = parts[0];
        var sub = parts.Length > 1 ? parts[1] : "";
        if (main == "SSB") return "SSB";
        return sub != "" ? sub : main;
    }

    static List<StatRow> Rows(IEnumerable<string> keys, int take, bool byKeyDesc = false)
    {
        var groups = keys.Where(k => k != "").GroupBy(k => k).Select(g => new { g.Key, C = g.Count() });
        var ordered = byKeyDesc
            ? groups.OrderByDescending(x => x.Key, StringComparer.Ordinal).ToList()
            : groups.OrderByDescending(x => x.C).ThenBy(x => x.Key, StringComparer.Ordinal).ToList();
        ordered = ordered.Take(take).ToList();
        int max = ordered.Count > 0 ? ordered.Max(x => x.C) : 1;
        return ordered.Select(x => new StatRow { Label = x.Key, Count = x.C, Max = max }).ToList();
    }

    static StatRow Prog(string label, int count, int max) =>
        new StatRow { Label = label, Count = count, Max = max, TotalText = $"{count} / {max}" };

    static StatRow Bar(string label, int count, int max, string unit) =>
        new StatRow
        {
            Label = label,
            Count = count,
            Max = Math.Max(1, max),
            BarHeight = count <= 0 ? 0 : Math.Max(2.0, 110.0 * count / Math.Max(1, max)),
            Tip = $"{label}: {count} {unit}"
        };

    public static LogStatsData Compute(IReadOnlyList<QsoRecord> items)
    {
        var now = DateTime.UtcNow;
        var inv = CultureInfo.InvariantCulture;
        var day = now.ToString("yyyy-MM-dd", inv);
        var month = now.ToString("yyyy-MM", inv);
        var year = now.ToString("yyyy", inv);

        var s = new LogStatsData { Total = items.Count };

        var cqW = new HashSet<int>(); var cqC = new HashSet<int>();
        var ituW = new HashSet<int>(); var ituC = new HashSet<int>();
        var dxW = new HashSet<string>(); var dxC = new HashSet<string>();
        var fields = new HashSet<string>(); var conts = new HashSet<string>();
        var hours = new int[24];
        var monthCounts = new Dictionary<string, int>();
        var validConts = new HashSet<string> { "AF", "AS", "EU", "NA", "OC", "SA" };

        foreach (var r in items)
        {
            if (r.Utc.StartsWith(day, StringComparison.Ordinal)) s.Today++;
            if (r.Utc.StartsWith(month, StringComparison.Ordinal)) s.Month++;
            if (r.Utc.StartsWith(year, StringComparison.Ordinal)) s.Year++;

            bool conf = r.Conf != "";
            if (int.TryParse(r.Cqz, out var cz) && cz >= 1 && cz <= 40) { cqW.Add(cz); if (conf) cqC.Add(cz); }
            if (int.TryParse(r.Ituz, out var iz) && iz >= 1 && iz <= 90) { ituW.Add(iz); if (conf) ituC.Add(iz); }
            if (r.DxccId != "" && r.DxccId != "0") { dxW.Add(r.DxccId); if (conf) dxC.Add(r.DxccId); }
            var g4 = LogIndex.Grid4(r.Grid);
            if (g4 != "") fields.Add(g4[..2]);
            if (validConts.Contains(r.Cont)) conts.Add(r.Cont);

            if (r.Utc.Length >= 13 && int.TryParse(r.Utc.AsSpan(11, 2), out var h) && h >= 0 && h < 24) hours[h]++;
            if (r.Utc.Length >= 7)
            {
                var key = r.Utc[..7];
                monthCounts.TryGetValue(key, out var c);
                monthCounts[key] = c + 1;
            }
        }

        s.Dxcc = dxW.Count > 0
            ? dxW.Count
            : items.Select(r => r.Country).Where(x => x != "").Distinct(StringComparer.OrdinalIgnoreCase).Count();
        s.Grids = items.Select(r => LogIndex.Grid4(r.Grid)).Where(x => x != "").Distinct().Count();

        s.Bands = Rows(items.Select(r => r.Band), 20);
        s.Modes = Rows(items.Select(r => ModeLabel(r.Mode)), 12);
        s.Countries = Rows(items.Select(r => r.Country), 15);
        s.Years = Rows(items.Select(r => r.Utc.Length >= 4 ? r.Utc[..4] : ""), 10, true);

        s.Progress = new List<StatRow>
        {
            Prog("CQ отработано", cqW.Count, 40),
            Prog("CQ подтв.", cqC.Count, 40),
            Prog("ITU отработано", ituW.Count, 90),
            Prog("ITU подтв.", ituC.Count, 90),
            Prog("DXCC отработано", dxW.Count, 340),
            Prog("DXCC подтв.", dxC.Count, 340),
            Prog("Поля AA–RR", fields.Count, 324),
            Prog("WAC континенты", conts.Count, 6),
        };

        int maxHour = hours.Max();
        for (int h = 0; h < 24; h++)
            s.Hours.Add(Bar(h.ToString("00"), hours[h], maxHour, "QSO (UTC)"));

        var monthList = new List<(string Key, string Label)>();
        var first = new DateTime(now.Year, now.Month, 1).AddMonths(-23);
        for (int i = 0; i < 24; i++)
        {
            var d = first.AddMonths(i);
            monthList.Add((d.ToString("yyyy-MM", inv), d.ToString("MM.yy", inv)));
        }
        int maxMonth = monthList.Max(m => monthCounts.TryGetValue(m.Key, out var c) ? c : 0);
        foreach (var m in monthList)
            s.Months.Add(Bar(m.Label, monthCounts.TryGetValue(m.Key, out var c) ? c : 0, maxMonth, "QSO"));

        return s;
    }
}

/// <summary>Строка таблицы DXCC × диапазоны. Значение ячейки: "" / "W" (работали) / "C" (подтверждено).</summary>
public class DxccRow
{
    readonly Dictionary<string, string> _cells = new();
    public string Country { get; set; } = "";
    public int Worked { get; set; }
    public int Confirmed { get; set; }

    public void Set(string band, string value) => _cells[band] = value;
    public string this[string band] => _cells.TryGetValue(band, out var v) ? v : "";
}

public static class DxccMatrix
{
    public static readonly string[] Bands =
        { "160m", "80m", "40m", "30m", "20m", "17m", "15m", "12m", "10m", "6m", "2m", "70cm" };

    class Group
    {
        public string Country = "";
        public Dictionary<string, bool> Bands = new();
    }

    public static List<DxccRow> Build(IEnumerable<QsoRecord> items)
    {
        var groups = new Dictionary<string, Group>();
        foreach (var r in items)
        {
            if (r.DxccId == "" || r.DxccId == "0") continue;
            if (!groups.TryGetValue(r.DxccId, out var g))
            {
                g = new Group();
                groups[r.DxccId] = g;
            }
            if (g.Country == "") g.Country = r.Country;

            var band = r.Band.ToLowerInvariant();
            bool conf = r.Conf != "";
            g.Bands[band] = g.Bands.TryGetValue(band, out var prev) ? (prev || conf) : conf;
        }

        var rows = new List<DxccRow>();
        foreach (var g in groups.Values)
        {
            var row = new DxccRow
            {
                Country = g.Country == "" ? "(без названия)" : g.Country,
                Worked = g.Bands.Count,
                Confirmed = g.Bands.Count(b => b.Value)
            };
            foreach (var b in Bands)
                if (g.Bands.TryGetValue(b, out var c)) row.Set(b, c ? "C" : "W");
            rows.Add(row);
        }
        return rows.OrderBy(r => r.Country, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}

public static class Exporter
{
    static string One(QsoRecord r)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();

        sb.Append(Adif.F("CALL", r.Call));
        if (DateTime.TryParseExact(r.Utc, "yyyy-MM-dd HH:mm", inv, DateTimeStyles.None, out var dt))
        {
            dt = dt.AddSeconds(r.Sec);
            sb.Append(Adif.F("QSO_DATE", dt.ToString("yyyyMMdd", inv)));
            sb.Append(Adif.F("TIME_ON", dt.ToString("HHmmss", inv)));
        }

        var modeParts = r.Mode.Split('/');
        var rstParts = r.Rst.Split('/');

        sb.Append(Adif.F("BAND", r.Band));
        sb.Append(Adif.F("FREQ", r.Freq));
        sb.Append(Adif.F("MODE", modeParts[0]));
        if (modeParts.Length > 1) sb.Append(Adif.F("SUBMODE", modeParts[1]));
        sb.Append(Adif.F("RST_SENT", rstParts.Length > 0 ? rstParts[0] : ""));
        sb.Append(Adif.F("RST_RCVD", rstParts.Length > 1 ? rstParts[1] : ""));
        sb.Append(Adif.Text("NAME", r.Name, true));
        sb.Append(Adif.Text("QTH", r.Qth, true));
        sb.Append(Adif.F("GRIDSQUARE", r.Grid));
        sb.Append(Adif.F("COUNTRY", r.Country));
        sb.Append(Adif.F("DXCC", r.DxccNum));
        sb.Append(Adif.F("CQZ", r.Cqz));
        sb.Append(Adif.F("ITUZ", r.Ituz));
        sb.Append(Adif.F("CONT", r.Cont));
        if (r.Conf.Contains('Q')) sb.Append(Adif.F("QSL_RCVD", "Y"));
        if (r.Conf.Contains('L')) sb.Append(Adif.F("LOTW_QSL_RCVD", "Y"));
        if (r.Conf.Contains('E')) sb.Append(Adif.F("EQSL_QSL_RCVD", "Y"));
        if (r.Sent.Contains('Q')) sb.Append(Adif.F("QSL_SENT", "Y"));
        if (r.Sent.Contains('L')) sb.Append(Adif.F("LOTW_QSL_SENT", "Y"));
        if (r.Sent.Contains('E')) sb.Append(Adif.F("EQSL_QSL_SENT", "Y"));
        sb.Append(Adif.Text("COMMENT", r.Comment, true));
        sb.Append("<EOR>");
        return sb.ToString();
    }

    public static string ToAdif(IEnumerable<QsoRecord> items)
    {
        var sb = new StringBuilder();
        sb.Append(Adif.Header());
        foreach (var r in items) sb.AppendLine(One(r));
        return sb.ToString();
    }

    static string Csv(string v)
    {
        v ??= "";
        if (v.IndexOfAny(new[] { ';', '"', '\n', '\r' }) >= 0)
            return "\"" + v.Replace("\"", "\"\"") + "\"";
        return v;
    }

    public static string ToCsv(IEnumerable<QsoRecord> items)
    {
        var sb = new StringBuilder();
        sb.AppendLine(Loc.T("UTC;Позывной;Диапазон;МГц;Режим;RST отпр.;RST прин.;Имя;QTH;Локатор;Страна;DXCC;CQ;ITU;Подтв.;Отпр.;Комментарий"));
        foreach (var r in items)
        {
            var rst = r.Rst.Split('/');
            var cols = new[]
            {
                r.Utc, r.Call, r.Band, r.Freq, r.Mode,
                rst.Length > 0 ? rst[0] : "", rst.Length > 1 ? rst[1] : "",
                r.Name, r.Qth, r.Grid, r.Country, r.DxccNum, r.Cqz, r.Ituz, r.Conf, r.Sent, r.Comment
            };
            sb.AppendLine(string.Join(";", cols.Select(Csv)));
        }
        return sb.ToString();
    }
}
