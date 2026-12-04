using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;

namespace WavelogDesk;

/// <summary>
/// Локальный журнал автономного режима в базе SQLite (mylog.db).
/// Каждая связь хранится как полная ADIF-запись плюс несколько индексируемых полей.
/// Изменения пишутся сразу в базу (журнал WAL), поэтому сбой питания не портит файл.
/// Копии делаются командой VACUUM INTO; ADIF остаётся форматом импорта и экспорта.
/// </summary>
public class LocalLog
{
    public const string IdKey = "APP_WAVELOGDESK_ID";
    public const string PfxKey = "APP_WAVELOGDESK_PFX";
    public const string StationKey = "APP_WAVELOGDESK_STN";

    readonly List<Dictionary<string, string>> _entries = new();
    SqliteConnection? _db;
    long _dataVersion;

    public string FilePath { get; private set; } = "";
    public int Count => _entries.Count;

    /// <summary>true, если базу не удалось открыть: запись отключена.</summary>
    public bool Failed { get; private set; }

    /// <summary>Сообщение о миграции из ADIF при последнем открытии (пусто, если миграции не было).</summary>
    public string MigrationNote { get; private set; } = "";

    public static string DefaultPath => Path.Combine(AppSettings.Dir, "mylog.db");

    /// <summary>Путь к базе. Если в настройках остался путь к .adi (прежняя версия), база создаётся рядом с тем же именем и расширением .db.</summary>
    public static string Resolve(string configured)
    {
        if (string.IsNullOrWhiteSpace(configured)) return DefaultPath;
        var p = configured.Trim();
        return p.EndsWith(".adi", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".adif", StringComparison.OrdinalIgnoreCase)
            ? Path.ChangeExtension(p, ".db")
            : p;
    }

    /// <summary>Старый ADIF-журнал прежней версии, из которого нужно перенести данные (если он есть).</summary>
    public static string LegacyAdifPath(string configured)
    {
        if (string.IsNullOrWhiteSpace(configured)) return Path.Combine(AppSettings.Dir, "mylog.adi");
        var p = configured.Trim();
        return p.EndsWith(".adi", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".adif", StringComparison.OrdinalIgnoreCase)
            ? p
            : Path.ChangeExtension(p, ".adi");
    }

    static string NewId() => Guid.NewGuid().ToString("N")[..16];

    static Dictionary<string, string> NewEntry() => new(StringComparer.OrdinalIgnoreCase);

    // ---------- чтение ADIF ----------

    /// <summary>Читает файл: сначала как UTF-8, а если в нём не UTF-8 (старые программы), то как Windows-1251.</summary>
    public static string ReadText(string path)
    {
        var bytes = File.ReadAllBytes(path);
        try { return new UTF8Encoding(false, true).GetString(bytes); }
        catch (DecoderFallbackException)
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(1251).GetString(bytes);
        }
    }

    /// <summary>Приводит запись к единому виду: идентификатор, позывной в верхнем регистре, диапазон в нижнем, ASCII + *_INTL.</summary>
    static void Prepare(Dictionary<string, string> d)
    {
        if (!d.TryGetValue(IdKey, out var id) || id == "") d[IdKey] = NewId();
        if (!d.TryGetValue(StationKey, out var st) || st == "") d[StationKey] = "1";
        if (d.TryGetValue("CALL", out var c)) d["CALL"] = c.Trim().ToUpperInvariant();

        Adif.Normalize(d);

        if ((!d.TryGetValue("BAND", out var b) || b == "") &&
            d.TryGetValue("FREQ", out var f) &&
            double.TryParse(f, NumberStyles.Float, CultureInfo.InvariantCulture, out var mhz))
        {
            var band = Bands.Find(mhz);
            if (band != "") d["BAND"] = band;
        }
    }

    // ---------- база ----------

    static string Get(Dictionary<string, string> d, string k) => d.TryGetValue(k, out var v) ? v : "";

    string Utc(Dictionary<string, string> d)
    {
        var t = Get(d, "TIME_ON").PadRight(6, '0');
        return Get(d, "QSO_DATE") + t[..6];
    }

    static SqliteConnection Connect(string path, bool create)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = create ? SqliteOpenMode.ReadWriteCreate : SqliteOpenMode.ReadWrite,
            Pooling = false
        }.ToString();
        var c = new SqliteConnection(cs);
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; PRAGMA busy_timeout=5000;";
        cmd.ExecuteNonQuery();
        return c;
    }

    static void CreateSchema(SqliteConnection c)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = @"
CREATE TABLE IF NOT EXISTS qso (
    id TEXT PRIMARY KEY,
    station_id TEXT NOT NULL DEFAULT '1',
    call TEXT NOT NULL,
    utc TEXT NOT NULL,
    band TEXT NOT NULL DEFAULT '',
    mode TEXT NOT NULL DEFAULT '',
    contest_id TEXT NOT NULL DEFAULT '',
    adif TEXT NOT NULL
);
CREATE INDEX IF NOT EXISTS ix_qso_utc ON qso(utc);
CREATE INDEX IF NOT EXISTS ix_qso_call ON qso(call);
CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);
INSERT OR IGNORE INTO meta(key, value) VALUES ('schema', '1');";
        cmd.ExecuteNonQuery();
    }

    long ReadDataVersion()
    {
        using var cmd = _db!.CreateCommand();
        cmd.CommandText = "PRAGMA data_version";
        return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    void LoadAll()
    {
        _entries.Clear();
        using var cmd = _db!.CreateCommand();
        cmd.CommandText = "SELECT adif FROM qso";
        using var r = cmd.ExecuteReader();
        var sb = new StringBuilder();
        while (r.Read())
        {
            var list = AdifParser.Parse(r.GetString(0));
            if (list.Count == 0) continue;
            _entries.Add(list[0]);
        }
        _dataVersion = ReadDataVersion();
    }

    void Insert(Dictionary<string, string> d, SqliteTransaction? tx = null)
    {
        using var cmd = _db!.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "INSERT OR REPLACE INTO qso(id, station_id, call, utc, band, mode, contest_id, adif) VALUES ($id,$st,$call,$utc,$band,$mode,$cid,$adif)";
        cmd.Parameters.AddWithValue("$id", Get(d, IdKey));
        cmd.Parameters.AddWithValue("$st", Get(d, StationKey));
        cmd.Parameters.AddWithValue("$call", Get(d, "CALL"));
        cmd.Parameters.AddWithValue("$utc", Utc(d));
        cmd.Parameters.AddWithValue("$band", Get(d, "BAND"));
        cmd.Parameters.AddWithValue("$mode", Get(d, "MODE"));
        cmd.Parameters.AddWithValue("$cid", Get(d, "CONTEST_ID"));
        cmd.Parameters.AddWithValue("$adif", Adif.FromDict(d));
        cmd.ExecuteNonQuery();
    }

    /// <summary>Открывает базу. Если её ещё нет, а рядом лежит ADIF-журнал прежней версии, его записи переносятся в новую базу (сам файл не трогается).</summary>
    public void Open(string path, string? legacyAdif = null)
    {
        Close();
        FilePath = path;
        _entries.Clear();
        Failed = false;
        MigrationNote = "";

        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            bool isNew = !File.Exists(path);
            _db = Connect(path, true);
            CreateSchema(_db);

            if (isNew && !string.IsNullOrEmpty(legacyAdif) && File.Exists(legacyAdif))
            {
                var list = AdifParser.Parse(ReadText(legacyAdif));
                using var tx = _db.BeginTransaction();
                int n = 0;
                foreach (var src in list)
                {
                    if (!src.ContainsKey("CALL")) continue;
                    var d = NewEntry();
                    foreach (var kv in src) d[kv.Key] = kv.Value;
                    Prepare(d);
                    Insert(d, tx);
                    n++;
                }
                tx.Commit();
                MigrationNote = $"Журнал перенесён из ADIF-файла ({n} связей). Исходный файл не изменён: {legacyAdif}";
                AppLog.Write(MigrationNote);
            }

            LoadAll();
        }
        catch
        {
            Failed = true;
            _entries.Clear();
            Close();
            throw;
        }
    }

    public void Close()
    {
        try { _db?.Dispose(); } catch { }
        _db = null;
        SqliteConnection.ClearAllPools();
    }

    // ---------- запись ----------

    void CheckWritable()
    {
        if (Failed || _db == null)
            throw new InvalidOperationException(
                "База журнала не открыта, поэтому запись отключена. Проверьте путь в Настройках и перезапустите программу.");
    }

    /// <summary>Если базу изменил другой процесс (например, программа открыта с того же файла по сети), перечитывает её, чтобы не затереть чужие изменения.</summary>
    void SyncExternal()
    {
        var v = ReadDataVersion();
        if (v != _dataVersion) LoadAll();
    }

    public void Add(Dictionary<string, string> d)
    {
        CheckWritable();
        SyncExternal();
        var e = NewEntry();
        foreach (var kv in d) e[kv.Key] = kv.Value;
        Prepare(e);
        Insert(e);
        _entries.Add(e);
        _dataVersion = ReadDataVersion();
    }

    static void Set(Dictionary<string, string> d, string key, string value)
    {
        if (value == "") d.Remove(key);
        else d[key] = value;
    }

    /// <summary>Применяет правки из окна «Изменить» (имена полей API v2). Возвращает false, если связи нет в журнале.</summary>
    public bool Update(string id, Dictionary<string, object> changes)
    {
        CheckWritable();
        SyncExternal();
        var d = _entries.FirstOrDefault(e => e.TryGetValue(IdKey, out var x) && x == id);
        if (d == null) return false;

        var before = d.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
        var inv = CultureInfo.InvariantCulture;
        bool timeChanged = false, callChanged = false;

        foreach (var kv in changes)
        {
            var v = Convert.ToString(kv.Value, inv)?.Trim() ?? "";
            switch (kv.Key)
            {
                case "call": Set(d, "CALL", v.ToUpperInvariant()); callChanged = true; break;
                case "qso_date": Set(d, "QSO_DATE", v.Replace("-", "")); timeChanged = true; break;
                case "time_on": Set(d, "TIME_ON", v); timeChanged = true; break;
                case "freq":
                    if (long.TryParse(v, NumberStyles.Integer, inv, out var hz))
                        Set(d, "FREQ", (hz / 1_000_000.0).ToString("0.000000", inv));
                    break;
                case "band": Set(d, "BAND", v.ToLowerInvariant()); break;
                case "mode":
                    var (m, sub) = Adif.SplitMode(v);
                    Set(d, "MODE", m);
                    Set(d, "SUBMODE", sub);
                    break;
                case "rst_sent": Set(d, "RST_SENT", v); break;
                case "rst_rcvd": Set(d, "RST_RCVD", v); break;
                case "name": Adif.SetText(d, "NAME", v); break;
                case "qth": Adif.SetText(d, "QTH", v); break;
                case "gridsquare": Set(d, "GRIDSQUARE", v.ToUpperInvariant()); break;
                case "comment": Adif.SetText(d, "COMMENT", v); break;
            }
        }

        if (timeChanged)
        {
            // конец связи не должен оказаться раньше начала
            if (d.TryGetValue("QSO_DATE", out var qd)) Set(d, "QSO_DATE_OFF", qd);
            if (d.TryGetValue("TIME_ON", out var tn)) Set(d, "TIME_OFF", tn);
        }

        if (callChanged && CtyDb.Loaded && d.TryGetValue("CALL", out var call))
        {
            var hit = CtyDb.Lookup(call);
            Set(d, "COUNTRY", hit?.Name ?? "");
            Set(d, "CQZ", hit != null ? hit.Cqz.ToString(inv) : "");
            Set(d, "ITUZ", hit != null ? hit.Ituz.ToString(inv) : "");
            Set(d, "CONT", hit?.Cont ?? "");
            Set(d, PfxKey, hit?.Prefix ?? "");
        }

        try { Insert(d); _dataVersion = ReadDataVersion(); }
        catch
        {
            d.Clear();
            foreach (var kv in before) d[kv.Key] = kv.Value;
            throw;
        }
        return true;
    }

    public bool Remove(string id)
    {
        CheckWritable();
        SyncExternal();
        var idx = _entries.FindIndex(e => e.TryGetValue(IdKey, out var x) && x == id);
        if (idx < 0) return false;

        using (var cmd = _db!.CreateCommand())
        {
            cmd.CommandText = "DELETE FROM qso WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
        _entries.RemoveAt(idx);
        _dataVersion = ReadDataVersion();
        return true;
    }

    /// <summary>Записывает значение служебного поля у связей (например, отметку «загружено в Wavelog»).</summary>
    public void SetFlag(IEnumerable<string> ids, string key, string value)
    {
        CheckWritable();
        var set = new HashSet<string>(ids);
        using var tx = _db!.BeginTransaction();
        foreach (var e in _entries)
            if (set.Contains(Get(e, IdKey))) { e[key] = value; Insert(e, tx); }
        tx.Commit();
        _dataVersion = ReadDataVersion();
    }

    // ---------- импорт ----------

    static string DupKey(Dictionary<string, string> d)
    {
        string G(string k) => d.TryGetValue(k, out var v) ? v.Trim().ToUpperInvariant() : "";
        var t = G("TIME_ON").PadRight(4, '0');
        return $"{G("CALL")}|{G("QSO_DATE")}|{t[..4]}|{G("BAND")}|{G("MODE")}";
    }

    /// <summary>Добавляет в журнал связи из ADIF-файла, пропуская те, что уже есть (позывной + дата + время + диапазон + режим).</summary>
    public (int Added, int Dupes, int Skipped) Import(string path, string stationId = "1")
    {
        CheckWritable();
        SyncExternal();
        var list = AdifParser.Parse(ReadText(path));
        var known = new HashSet<string>(_entries.Select(DupKey));
        var fresh = new List<Dictionary<string, string>>();
        int dupes = 0, skipped = 0;

        foreach (var src in list)
        {
            if (!src.ContainsKey("CALL") || !src.ContainsKey("QSO_DATE") || src["CALL"] == "" || src["QSO_DATE"] == "")
            {
                skipped++;
                continue;
            }
            var d = NewEntry();
            foreach (var kv in src) d[kv.Key] = kv.Value;
            if (!d.ContainsKey(StationKey)) d[StationKey] = stationId;
            Prepare(d);
            if (!known.Add(DupKey(d))) { dupes++; continue; }
            fresh.Add(d);
        }

        if (fresh.Count > 0)
        {
            using var tx = _db!.BeginTransaction();
            foreach (var d in fresh) Insert(d, tx);
            tx.Commit();
            _entries.AddRange(fresh);
            _dataVersion = ReadDataVersion();
        }
        return (fresh.Count, dupes, skipped);
    }

    // ---------- экспорт ----------

    /// <summary>ADIF с полными исходными записями (со сведениями о своей станции) для выбранных связей, в заданном порядке.</summary>
    public string ExportAdif(IEnumerable<string> ids)
    {
        var byId = new Dictionary<string, Dictionary<string, string>>();
        foreach (var e in _entries)
            if (e.TryGetValue(IdKey, out var id)) byId[id] = e;

        var sb = new StringBuilder(Adif.Header());
        foreach (var id in ids)
        {
            if (!byId.TryGetValue(id, out var e)) continue;
            sb.AppendLine(Adif.FromDict(e.Where(kv => !kv.Key.StartsWith("APP_WAVELOGDESK_", StringComparison.OrdinalIgnoreCase))));
        }
        return sb.ToString();
    }

    /// <summary>Записи (поле → значение) для загрузки в Wavelog: оригинальный текст из *_INTL возвращается в основные поля.</summary>
    public List<(string Id, string Adif)> ForUpload(string stationId, bool onlyNew)
    {
        var res = new List<(string, string)>();
        foreach (var e in _entries.OrderBy(x => Utc(x), StringComparer.Ordinal))
        {
            if (stationId != "" && Get(e, StationKey) != stationId) continue;
            if (onlyNew && Get(e, "APP_WAVELOGDESK_UP") == "1") continue;
            res.Add((Get(e, IdKey), Adif.FromDictUtf8(e)));
        }
        return res;
    }

    // ---------- представление ----------

    public static QsoRecord ToRecord(Dictionary<string, string> d)
    {
        var r = AdifParser.ToRecord(d);
        r.Id = d.TryGetValue(IdKey, out var id) ? id : "";

        // страну определяем по позывному единым способом: так записи из разных программ попадают в одну страну
        if (CtyDb.Loaded)
        {
            var hit = CtyDb.Lookup(r.Call);
            if (hit != null)
            {
                r.Country = hit.Name;
                r.DxccId = hit.Key;
                if (r.Cqz == "") r.Cqz = hit.Cqz.ToString(CultureInfo.InvariantCulture);
                if (r.Ituz == "") r.Ituz = hit.Ituz.ToString(CultureInfo.InvariantCulture);
                if (r.Cont == "") r.Cont = hit.Cont;
            }
        }
        return r;
    }

    /// <summary>Кэш журнала для интерфейса. stationId = "" — все станции.</summary>
    public LogCache ToCache(string stationId = "") => new()
    {
        Version = LogCache.CurrentVersion,
        LastId = 0,
        Items = _entries.Where(e => stationId == "" || Get(e, StationKey) == stationId)
                        .Select(ToRecord)
                        .OrderByDescending(x => x.Utc, StringComparer.Ordinal)
                        .ThenByDescending(x => x.Sec)
                        .ToList()
    };

    /// <summary>Число связей в базе (без загрузки журнала); -1, если файла нет или он не читается.</summary>
    public static int CountIn(string path)
    {
        try
        {
            if (!File.Exists(path)) return -1;
            var cs = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString();
            using var c = new SqliteConnection(cs);
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM qso";
            return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
        catch { return -1; }
    }

    // ---------- резервные копии ----------

    public static string BackupDir => Path.Combine(AppSettings.Dir, "backup");

    /// <summary>Раз в сутки делает копию базы в папку backup (хранится 14 последних копий).</summary>
    public void DailyBackup()
    {
        try
        {
            if (_db == null || Failed) return;
            Directory.CreateDirectory(BackupDir);
            var dest = Path.Combine(BackupDir, $"mylog-{DateTime.Now:yyyyMMdd}.db");
            if (!File.Exists(dest)) MakeBackup(dest);

            foreach (var old in Directory.GetFiles(BackupDir, "mylog-*.db").OrderByDescending(x => x).Skip(14))
                File.Delete(old);
        }
        catch (Exception ex) { AppLog.Write("Не удалось сделать копию журнала", ex); }
    }

    /// <summary>Согласованная копия базы (VACUUM INTO) — работает и при открытой базе.</summary>
    public void MakeBackup(string dest)
    {
        if (_db == null) throw new InvalidOperationException("База не открыта.");
        if (File.Exists(dest)) File.Delete(dest);
        using var cmd = _db.CreateCommand();
        cmd.CommandText = "VACUUM INTO $p";
        cmd.Parameters.AddWithValue("$p", dest);
        cmd.ExecuteNonQuery();
    }

    public record BackupInfo(string Path, string Name, DateTime Time, long Size, int Count);

    /// <summary>Список копий из папки backup (новые сверху) с числом связей в каждой.</summary>
    public static List<BackupInfo> ListBackups()
    {
        var res = new List<BackupInfo>();
        if (!Directory.Exists(BackupDir)) return res;
        foreach (var f in Directory.GetFiles(BackupDir, "*.db").Concat(Directory.GetFiles(BackupDir, "*.adi")))
        {
            var fi = new FileInfo(f);
            int n = -1;
            try
            {
                if (f.EndsWith(".db", StringComparison.OrdinalIgnoreCase))
                {
                    var cs = new SqliteConnectionStringBuilder { DataSource = f, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString();
                    using var c = new SqliteConnection(cs);
                    c.Open();
                    using var cmd = c.CreateCommand();
                    cmd.CommandText = "SELECT COUNT(*) FROM qso";
                    n = Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
                }
                else n = AdifParser.Parse(ReadText(f)).Count;
            }
            catch { }
            res.Add(new BackupInfo(f, fi.Name, fi.LastWriteTime, fi.Length, n));
        }
        return res.OrderByDescending(x => x.Time).ToList();
    }

    /// <summary>
    /// Восстанавливает журнал из копии. Перед этим текущая база сохраняется в backup как «before-restore-…»,
    /// поэтому восстановление можно отменить. Копия .adi импортируется в новую пустую базу.
    /// </summary>
    public void Restore(string backupFile)
    {
        var target = FilePath;
        if (target == "") throw new InvalidOperationException("Не задан файл журнала.");

        Directory.CreateDirectory(BackupDir);
        if (_db != null && !Failed)
            MakeBackup(Path.Combine(BackupDir, $"before-restore-{DateTime.Now:yyyyMMdd-HHmmss}.db"));

        Close();
        foreach (var ext in new[] { "-wal", "-shm" })
            if (File.Exists(target + ext)) File.Delete(target + ext);
        if (File.Exists(target)) File.Delete(target);

        if (backupFile.EndsWith(".db", StringComparison.OrdinalIgnoreCase))
        {
            File.Copy(backupFile, target, true);
            Open(target);
        }
        else
        {
            Open(target, backupFile);
        }
    }
}
