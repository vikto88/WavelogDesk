using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace WavelogDesk;

public class StationItem
{
    public string Id { get; set; } = "1";
    public string Display { get; set; } = "";
    public bool Active { get; set; }
    public string Grid { get; set; } = "";
}

public class ModeItem
{
    public string Name { get; set; } = "";
    public string RstSent { get; set; } = "59";
    public string RstRcvd { get; set; } = "59";
}

public class FreqPreset
{
    public string Name { get; set; } = "";
    public string FreqMHz { get; set; } = "";
    public string Mode { get; set; } = "";

    [JsonIgnore]
    public string Display => $"{FreqMHz}  {(Mode == "" ? "" : Mode + "  ")}{Name}".Trim();
}

public class TemplateItem
{
    public string Key { get; set; } = "";
    public string RstSent { get; set; } = "";
    public string RstRcvd { get; set; } = "";
    public string Comment { get; set; } = "";
}

/// <summary>Профиль своей станции в автономном режиме (домашняя, портативная, другой позывной).</summary>
public class LocalStation
{
    public string Id { get; set; } = "1";
    public string Title { get; set; } = "";
    public string Call { get; set; } = "";
    public string Grid { get; set; } = "";
    public string Name { get; set; } = "";
    public string Qth { get; set; } = "";
    public string Rig { get; set; } = "";
    public string Antenna { get; set; } = "";

    [JsonIgnore]
    public string Display
    {
        get
        {
            if (Title.Trim() != "") return Title.Trim();
            var t = (Call + (Grid != "" ? " · " + Grid : "")).Trim();
            return t == "" ? "Станция " + Id : t;
        }
    }

    public LocalStation Clone() => (LocalStation)MemberwiseClone();
}

public class AppSettings
{
    // --- Подключение ---
    public string Url { get; set; } = "";

    [JsonIgnore] public string ApiKey { get; set; } = "";
    [JsonIgnore] public string ApiV2Token { get; set; } = "";
    public string HamQthUser { get; set; } = "";
    [JsonIgnore] public string HamQthPass { get; set; } = "";
    public string HamQthPassEnc { get; set; } = "";
    public string ApiKeyEnc { get; set; } = "";
    public string ApiV2TokenEnc { get; set; } = "";

    public string StationProfileId { get; set; } = "1";
    public List<StationItem> Stations { get; set; } = new();
    public int TimeoutSec { get; set; } = 30;
    public int LogRefreshMinutes { get; set; } = 10;
    public int DefaultPower { get; set; } = 100;
    public string OwnGrid { get; set; } = "";

    // --- Автономный режим (без Wavelog) ---
    public bool Standalone { get; set; } = false;
    public string MyCall { get; set; } = "";
    public string MyName { get; set; } = "";
    public string MyQth { get; set; } = "";
    public string MyRig { get; set; } = "";
    public string MyAntenna { get; set; } = "";
    public string LogPath { get; set; } = "";     // пусто — файл по умолчанию в папке данных
    public string CtyUrl { get; set; } = "";      // свой адрес cty.dat (необязательно)

    // --- Трансивер ---
    public string RadioName { get; set; } = "WavelogDesk";
    public bool RigEnabled { get; set; } = false;
    public string RigHost { get; set; } = "127.0.0.1";
    public int RigPort { get; set; } = 4532;
    public bool PushRadio { get; set; } = true;

    // --- Внешний вид ---
    public string Theme { get; set; } = "light";
    public double UiScale { get; set; } = 1.0;
    public int FontSize { get; set; } = 14;

    // --- Списки ---
    public List<ModeItem> Modes { get; set; } = DefaultModes();
    public List<FreqPreset> Presets { get; set; } = DefaultPresets();
    public List<TemplateItem> Templates { get; set; } = DefaultTemplates();

    // --- Звук ---
    public bool SoundNewDxcc { get; set; } = true;
    public bool SoundDupe { get; set; } = true;

    // --- Контест ---
    public bool ContestMode { get; set; } = false;
    public string ContestId { get; set; } = "";
    public string ContestExchange { get; set; } = "serial";   // serial | text
    public int ContestPoints { get; set; } = 1;
    public string ContestMult { get; set; } = "dxcc_band";    // none | dxcc | dxcc_band | cqz | cqz_band | grid2 | grid4
    public bool ContestDupeByMode { get; set; } = false;
    public string ContestSince { get; set; } = "";             // UTC «yyyy-MM-dd HH:mm»: связи раньше этой метки в счёт не идут
    public CabrilloInfo Cabrillo { get; set; } = new();
    public int ContestStartSerial { get; set; } = 1;

    // --- Система ---
    public bool AutoStart { get; set; } = false;
    public bool RememberWindow { get; set; } = true;
    public double WinLeft { get; set; }
    public double WinTop { get; set; }
    public double WinWidth { get; set; }
    public double WinHeight { get; set; }
    public bool WinMaximized { get; set; }
    public bool CompactMode { get; set; }
    public bool CityLookup { get; set; } = true;
    public bool MapCountries { get; set; } = true;
    public bool CompactPosSaved { get; set; }
    public double CompactLeft { get; set; }
    public List<LocalStation> LocalStations { get; set; } = new();
    public string ActiveLocalStationId { get; set; } = "1";
    public double CompactTop { get; set; }
    public string Language { get; set; } = "auto";    // auto | ru | код файла перевода (en, de, …)
    public string UpdateUrl { get; set; } = "";
    public string LastUpdateCheckDay { get; set; } = "";

    public Dictionary<string, string> Hotkeys { get; set; } = DefaultHotkeys();

    public static List<ModeItem> DefaultModes() => new()
    {
        new() { Name = "SSB", RstSent = "59", RstRcvd = "59" },
        new() { Name = "CW", RstSent = "599", RstRcvd = "599" },
        new() { Name = "FM", RstSent = "59", RstRcvd = "59" },
        new() { Name = "AM", RstSent = "59", RstRcvd = "59" },
        new() { Name = "RTTY", RstSent = "599", RstRcvd = "599" },
        new() { Name = "FT8", RstSent = "-10", RstRcvd = "-10" },
        new() { Name = "FT4", RstSent = "-10", RstRcvd = "-10" },
        new() { Name = "JS8", RstSent = "-10", RstRcvd = "-10" },
        new() { Name = "PSK31", RstSent = "599", RstRcvd = "599" },
    };

    public static List<FreqPreset> DefaultPresets() => new()
    {
        new() { FreqMHz = "145.500", Mode = "FM", Name = "2 м, вызывной" },
        new() { FreqMHz = "145.550", Mode = "FM", Name = "2 м" },
        new() { FreqMHz = "433.500", Mode = "FM", Name = "70 см, вызывной" },
        new() { FreqMHz = "7.074", Mode = "FT8", Name = "40 м" },
        new() { FreqMHz = "14.074", Mode = "FT8", Name = "20 м" },
        new() { FreqMHz = "14.200", Mode = "SSB", Name = "20 м" },
        new() { FreqMHz = "28.074", Mode = "FT8", Name = "10 м" },
    };

    public static List<TemplateItem> DefaultTemplates() => new()
    {
        new() { Key = "F1", RstSent = "59", RstRcvd = "59", Comment = "TNX QSO, 73!" },
        new() { Key = "F3", RstSent = "599", RstRcvd = "599", Comment = "TNX for QSO, 73!" },
    };

    public static Dictionary<string, string> DefaultHotkeys() => new()
    {
        ["log"] = "Ctrl+Enter",
        ["clear"] = "Esc",
        ["focus"] = "F2",
        ["sync"] = "F5",
        ["export"] = "Ctrl+E",
        ["settings"] = "Ctrl+,",
        ["theme"] = "Ctrl+T",
        ["compact"] = "Ctrl+M",
    };

    /// <summary>Сочетание клавиш для действия. Пустая строка — действие отключено.</summary>
    public string Hk(string id)
    {
        if (Hotkeys != null && Hotkeys.TryGetValue(id, out var v)) return v ?? "";
        return DefaultHotkeys().TryGetValue(id, out var d) ? d : "";
    }

    public static string Dir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "WavelogDesk");

    static string FilePath => Path.Combine(Dir, "settings.json");

    public static AppSettings Load()
    {
        AppSettings s;
        string? text = null;
        try
        {
            if (File.Exists(FilePath))
            {
                text = File.ReadAllText(FilePath);
                s = JsonSerializer.Deserialize<AppSettings>(text) ?? new AppSettings();
            }
            else
            {
                s = new AppSettings();
            }
        }
        catch (Exception ex)
        {
            AppLog.Write("Не удалось прочитать settings.json", ex);
            s = new AppSettings();
        }

        s.ApiKey = Secret.Unprotect(s.ApiKeyEnc);
        s.ApiV2Token = Secret.Unprotect(s.ApiV2TokenEnc);
        s.HamQthPass = Secret.Unprotect(s.HamQthPassEnc);
        s.HamQthUser ??= "";

        // миграция: старые версии хранили ключ открытым текстом
        bool migrate = false;
        if (text != null && (s.ApiKey == "" || s.ApiV2Token == ""))
        {
            try
            {
                using var doc = JsonDocument.Parse(text);
                var root = doc.RootElement;
                if (s.ApiKey == "" && root.TryGetProperty("ApiKey", out var k) && k.ValueKind == JsonValueKind.String)
                {
                    s.ApiKey = k.GetString() ?? "";
                    if (s.ApiKey != "") migrate = true;
                }
                if (s.ApiV2Token == "" && root.TryGetProperty("ApiV2Token", out var t) && t.ValueKind == JsonValueKind.String)
                {
                    s.ApiV2Token = t.GetString() ?? "";
                    if (s.ApiV2Token != "") migrate = true;
                }
            }
            catch { }
        }

        if (s.Modes == null || s.Modes.Count == 0) s.Modes = DefaultModes();
        if (s.Presets == null) s.Presets = new();
        if (s.Templates == null) s.Templates = new();
        if (s.Hotkeys == null) s.Hotkeys = DefaultHotkeys();
        if (s.Stations == null) s.Stations = new();
        s.MyCall = (s.MyCall ?? "").Trim().ToUpperInvariant();
        s.MyName ??= ""; s.MyQth ??= ""; s.MyRig ??= ""; s.MyAntenna ??= ""; s.LogPath ??= ""; s.CtyUrl ??= "";
        if (string.IsNullOrWhiteSpace(s.Language) || !System.Text.RegularExpressions.Regex.IsMatch(s.Language, @"^(auto|ru|[a-z]{2,8}(-[a-z0-9]{1,8})?)$")) s.Language = "auto";
        s.Cabrillo ??= new();
        s.ContestSince ??= "";
        s.EnsureLocalStations();
        if (s.Standalone) s.ApplyActiveStation();
        s.TimeoutSec = Math.Clamp(s.TimeoutSec, 5, 300);
        s.LogRefreshMinutes = Math.Clamp(s.LogRefreshMinutes, 0, 720);
        s.FontSize = Math.Clamp(s.FontSize, 10, 22);
        s.UiScale = Math.Clamp(s.UiScale, 0.7, 2.0);
        s.ContestPoints = Math.Clamp(s.ContestPoints, 0, 1000);
        s.ContestStartSerial = Math.Clamp(s.ContestStartSerial, 1, 99999);
        if (s.Theme != "dark") s.Theme = "light";

        if (migrate)
        {
            try { s.Save(); }
            catch (Exception ex) { AppLog.Write("Не удалось зашифровать ключи при миграции", ex); }
        }
        return s;
    }

    /// <summary>Профили автономного режима: если их ещё нет, первый создаётся из текущих полей «Станции» (так переходят с версии 2.1).</summary>
    public void EnsureLocalStations()
    {
        LocalStations ??= new();
        if (LocalStations.Count == 0)
        {
            LocalStations.Add(new LocalStation
            {
                Id = "1", Call = MyCall, Grid = OwnGrid, Name = MyName, Qth = MyQth, Rig = MyRig, Antenna = MyAntenna
            });
            ActiveLocalStationId = "1";
        }
        if (!LocalStations.Any(x => x.Id == ActiveLocalStationId)) ActiveLocalStationId = LocalStations[0].Id;
    }

    public LocalStation ActiveLocalStation =>
        LocalStations.FirstOrDefault(x => x.Id == ActiveLocalStationId) ?? LocalStations[0];

    /// <summary>Копирует активный профиль в рабочие поля (MyCall, OwnGrid и т. д.), которыми пользуется остальная программа.</summary>
    public void ApplyActiveStation()
    {
        EnsureLocalStations();
        var st = ActiveLocalStation;
        MyCall = (st.Call ?? "").Trim().ToUpperInvariant();
        OwnGrid = st.Grid ?? "";
        MyName = st.Name ?? "";
        MyQth = st.Qth ?? "";
        MyRig = st.Rig ?? "";
        MyAntenna = st.Antenna ?? "";
    }

    public void Save()
    {
        ApiKeyEnc = Secret.Protect(ApiKey);
        ApiV2TokenEnc = Secret.Protect(ApiV2Token);
        HamQthPassEnc = Secret.Protect(HamQthPass);
        Directory.CreateDirectory(Dir);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}

public class QsoData
{
    public string Call = "";
    public string Mode = "SSB";
    public string Submode = "";
    public string RstSent = "59";
    public string RstRcvd = "59";
    public string Name = "";
    public string Qth = "";
    public string Grid = "";
    public string Comment = "";
    public string Band = "";
    public double FreqMHz;
    public int Power;
    public DateTime StartUtc;
    public DateTime EndUtc;

    // контест
    public string ContestId = "";
    public Dictionary<string, string> Extra = new();   // дополнительные поля ADIF (данные своей станции, страна)
    public string Stx = "";
    public string Srx = "";
    public string StxString = "";
    public string SrxString = "";
}

public class QueuedQso
{
    public string Id { get; set; } = "";
    public string Adif { get; set; } = "";
    public string StationProfileId { get; set; } = "1";
    public string Call { get; set; } = "";
    public string Time { get; set; } = "";
}

public class QsoRow : INotifyPropertyChanged
{
    string _status = "";
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Time { get; set; } = "";
    public string Call { get; set; } = "";
    public string Freq { get; set; } = "";
    public string Mode { get; set; } = "";
    public string Rst { get; set; } = "";
    public string Name { get; set; } = "";
    public string Status
    {
        get => _status;
        set { _status = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status))); }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}

public class LookupInfo
{
    public string Dxcc = "";
    public string DxccId = "";
    public string Cqz = "";
    public string Cont = "";
    public double? DxccLat;
    public double? DxccLon;
    public string Name = "";
    public string Qth = "";
    public string Grid = "";
    public bool? Worked;
    public bool? WorkedBand;
    public bool? CallConfirmed;
    public bool? CallConfirmedBand;
    public bool? DxccConfirmed;
    public bool? DxccConfirmedBand;
}

public enum SendState { Ok, Rejected, NetworkError }

public record SendResult(SendState State, string Message);
