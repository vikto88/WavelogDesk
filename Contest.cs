using System.Text.Json;
using System.Text.Json.Serialization;

namespace WavelogDesk;

public class ContestEntry
{
    public string Utc { get; set; } = "";
    public string Call { get; set; } = "";
    public string Band { get; set; } = "";
    public string Mode { get; set; } = "";
    public string Stx { get; set; } = "";
    public string Srx { get; set; } = "";
    public int Points { get; set; }
    public string MultKey { get; set; } = "";
    public bool NewMult { get; set; }
    public bool Dupe { get; set; }
}

/// <summary>
/// Состояние контеста. Засчитанные связи, дубли, очки и множители не хранятся отдельно, а каждый раз
/// пересчитываются из журнала (поля CONTEST_ID, STX, SRX), поэтому правка или удаление связи сразу меняет счёт.
/// В файле хранятся только «ожидающие» записи (режим с Wavelog): связи, отправленные на сервер,
/// но ещё не вернувшиеся с ним в журнал.
/// </summary>
public class ContestState
{
    public string ContestId { get; set; } = "";
    public int NextSerial { get; set; } = 1;

    [JsonIgnore] public List<ContestEntry> Entries { get; set; } = new();

    /// <summary>Связи, записанные в Wavelog, но ещё не пришедшие обратно в журнал.</summary>
    public List<ContestEntry> Provisional { get; set; } = new();

    /// <summary>Режим к виду для сравнения дублей: USB/LSB = SSB, у цифровых берётся подрежим (MFSK/FT4 → FT4).</summary>
    public static string NormMode(string m)
    {
        m = (m ?? "").Trim().ToUpperInvariant();
        var i = m.IndexOf('/');
        if (i >= 0) m = m[(i + 1)..];
        return m is "USB" or "LSB" ? "SSB" : m;
    }

    static int? SerialOf(string s) => int.TryParse(s, out var n) ? n : null;

    /// <summary>
    /// Пересчитывает состояние из журнала. Берутся связи с нужным CONTEST_ID не раньше since
    /// (метка «начало контеста», UTC, «yyyy-MM-dd HH:mm»; пусто — все).
    /// </summary>
    public static ContestState Rebuild(string contestId, int startSerial, string since, string multType, int points,
        bool byMode, IEnumerable<QsoRecord> log, ContestState? prev)
    {
        var st = new ContestState { ContestId = contestId };
        var recs = log
            .Where(r => contestId != "" && r.ContestId.Equals(contestId, StringComparison.OrdinalIgnoreCase) &&
                        (since == "" || string.CompareOrdinal(r.Utc, since) >= 0))
            .OrderBy(r => r.Utc, StringComparer.Ordinal).ThenBy(r => r.Sec)
            .ToList();

        var items = recs.Select(r => new ContestEntry
        {
            Utc = r.Utc + ":" + r.Sec.ToString("00"),
            Call = r.Call, Band = r.Band, Mode = r.Mode,
            Stx = r.Stx, Srx = r.Srx,
            MultKey = MultKey(multType, r.Band, r.DxccId, r.Cqz, r.Grid)
        }).ToList();

        // «ожидающие» связи: если сервер вернул такую же (позывной + диапазон, в пределах 10 минут), запись удаляется
        if (prev != null && prev.ContestId == contestId)
        {
            var now = DateTime.UtcNow;
            foreach (var p in prev.Provisional)
            {
                if (!DateTime.TryParseExact(p.Utc, "yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var pt))
                    continue;
                if (since != "" && string.CompareOrdinal(p.Utc, since) < 0) continue;
                if ((now - pt).TotalHours > 48) continue;

                bool arrived = recs.Any(r => r.Call.Equals(p.Call, StringComparison.OrdinalIgnoreCase) &&
                                             r.Band.Equals(p.Band, StringComparison.OrdinalIgnoreCase) &&
                                             DateTime.TryParseExact(r.Utc + ":" + r.Sec.ToString("00"), "yyyy-MM-dd HH:mm:ss",
                                                 System.Globalization.CultureInfo.InvariantCulture,
                                                 System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var rt) &&
                                             Math.Abs((rt - pt).TotalMinutes) <= 10);
                if (arrived) continue;
                st.Provisional.Add(p);
                items.Add(new ContestEntry
                {
                    Utc = p.Utc, Call = p.Call, Band = p.Band, Mode = p.Mode, Stx = p.Stx, Srx = p.Srx, MultKey = p.MultKey
                });
            }
            items = items.OrderBy(x => x.Utc, StringComparer.Ordinal).ToList();
        }

        var seen = new HashSet<string>();
        var mults = new HashSet<string>();
        foreach (var e in items)
        {
            var key = e.Call.ToUpperInvariant() + "|" + e.Band.ToLowerInvariant() + (byMode ? "|" + NormMode(e.Mode) : "");
            e.Dupe = !seen.Add(key);
            e.Points = e.Dupe ? 0 : points;
            e.NewMult = !e.Dupe && e.MultKey != "" && mults.Add(e.MultKey);
        }
        st.Entries = items;

        int max = 0;
        foreach (var e in items)
            if (SerialOf(e.Stx) is int n && n > max) max = n;
        st.NextSerial = max > 0 ? max + 1 : Math.Max(1, startSerial);
        return st;
    }

    static string FilePath => Path.Combine(AppSettings.Dir, "contest_state.json");

    public static ContestState Load(string contestId, int startSerial)
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var s = JsonSerializer.Deserialize<ContestState>(File.ReadAllText(FilePath));
                if (s != null && s.ContestId == contestId) return s;
            }
        }
        catch (Exception ex) { AppLog.Write("Не удалось прочитать состояние контеста", ex); }
        return new ContestState { ContestId = contestId, NextSerial = Math.Max(1, startSerial) };
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppSettings.Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
        }
        catch (Exception ex) { AppLog.Write("Не удалось сохранить состояние контеста", ex); }
    }

    public static void Delete()
    {
        try { if (File.Exists(FilePath)) File.Delete(FilePath); }
        catch (Exception ex) { AppLog.Write("Не удалось удалить состояние контеста", ex); }
    }

    [JsonIgnore] public int QsoCount => Entries.Count(e => !e.Dupe);
    [JsonIgnore] public int Points => Entries.Where(e => !e.Dupe).Sum(e => e.Points);
    [JsonIgnore] public int DupeCount => Entries.Count(e => e.Dupe);

    public int MultCount =>
        Entries.Where(e => !e.Dupe && e.MultKey != "").Select(e => e.MultKey).Distinct().Count();

    public int Score(string multType) =>
        multType == "none" ? Points : Points * Math.Max(1, MultCount);

    public bool IsDupe(string call, string band, string mode, bool byMode) =>
        Entries.Any(e => e.Call.Equals(call, StringComparison.OrdinalIgnoreCase) &&
                         e.Band.Equals(band, StringComparison.OrdinalIgnoreCase) &&
                         (!byMode || e.Mode.Equals(mode, StringComparison.OrdinalIgnoreCase)));

    public bool HasMult(string key) => Entries.Any(e => !e.Dupe && e.MultKey == key);

    /// <summary>Ключ множителя для выбранного типа ("" — множителя нет).</summary>
    public static string MultKey(string multType, string band, string dxccId, string cqz, string grid)
    {
        band = band.ToLowerInvariant();
        grid = (grid ?? "").Trim().ToUpperInvariant();
        switch (multType)
        {
            case "dxcc": return dxccId;
            case "dxcc_band": return dxccId == "" ? "" : dxccId + "|" + band;
            case "cqz": return cqz;
            case "cqz_band": return cqz == "" ? "" : cqz + "|" + band;
            case "grid2": return grid.Length >= 2 ? grid[..2] : "";
            case "grid4": return grid.Length >= 4 ? grid[..4] : "";
            default: return "";
        }
    }
}
