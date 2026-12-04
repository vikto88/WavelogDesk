using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace WavelogDesk;

public class CityInfo
{
    public string Name = "";
    public string Country = "";
    public double Lat, Lon;
    public int Pop;
}

/// <summary>
/// База городов GeoNames (cities5000: населённые пункты от 5000 жителей), лицензия CC BY 4.0, geonames.org.
/// Скачивается один раз, кэшируется в %AppData%\WavelogDesk\geo_cities5000.tsv и индексируется по квадратам локатора.
/// </summary>
public static class CityDb
{
    const string Url = "https://download.geonames.org/export/dump/cities5000.zip";
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(180) };
    static Dictionary<string, List<CityInfo>> _byGrid = new();

    public static bool Loaded { get; private set; }
    public static int Count { get; private set; }

    static string CachePath => Path.Combine(AppSettings.Dir, "geo_cities5000.tsv");

    public static async Task<(bool Ok, string Message)> EnsureAsync()
    {
        if (Loaded) return (true, "");
        try
        {
            if (!File.Exists(CachePath))
            {
                var bytes = await Http.GetByteArrayAsync(Url);
                var tsv = await Task.Run(() => ExtractCompact(bytes));
                Directory.CreateDirectory(AppSettings.Dir);
                await File.WriteAllTextAsync(CachePath, tsv, new UTF8Encoding(false));
            }

            var text = await File.ReadAllTextAsync(CachePath);
            var index = await Task.Run(() => BuildIndex(text, out _));
            _byGrid = index.Index;
            Count = index.Count;
            Loaded = Count > 0;
            if (!Loaded)
            {
                try { File.Delete(CachePath); } catch { }
                return (false, "файл городов пуст");
            }
            return (true, "");
        }
        catch (Exception ex)
        {
            AppLog.Write("База городов: не удалось загрузить", ex);
            var msg = ex is HttpRequestException || ex is TaskCanceledException ? "нет доступа к интернету" : ex.Message;
            return (false, msg);
        }
    }

    /// <summary>Из zip с GeoNames оставляем только нужное: имя, широта, долгота, страна, население.</summary>
    static string ExtractCompact(byte[] zipBytes)
    {
        using var ms = new MemoryStream(zipBytes);
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read);
        var entry = zip.Entries.FirstOrDefault(e => e.Name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidDataException("в архиве GeoNames нет файла с городами");

        var sb = new StringBuilder();
        using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            var c = line.Split('\t');
            if (c.Length < 15) continue;
            // 0 id, 1 name, 4 lat, 5 lon, 6 feature class, 8 country, 14 population
            if (c[6] != "P") continue;
            sb.Append(c[1].Replace('\t', ' ')).Append('\t')
              .Append(c[4]).Append('\t').Append(c[5]).Append('\t')
              .Append(c[8]).Append('\t').Append(c[14]).Append('\n');
        }
        return sb.ToString();
    }

    static (Dictionary<string, List<CityInfo>> Index, int Count) BuildIndex(string tsv, out int skipped)
    {
        var inv = CultureInfo.InvariantCulture;
        var index = new Dictionary<string, List<CityInfo>>();
        int count = 0;
        skipped = 0;
        foreach (var line in tsv.Split('\n'))
        {
            if (line.Length == 0) continue;
            var c = line.Split('\t');
            if (c.Length < 5 ||
                !double.TryParse(c[1], NumberStyles.Float, inv, out var lat) ||
                !double.TryParse(c[2], NumberStyles.Float, inv, out var lon))
            {
                skipped++;
                continue;
            }
            int.TryParse(c[4], NumberStyles.Integer, inv, out var pop);
            var city = new CityInfo { Name = c[0], Country = c[3], Lat = lat, Lon = lon, Pop = pop };

            var key = Geo.ToGrid(lat, lon)[..4];
            if (!index.TryGetValue(key, out var list))
            {
                list = new List<CityInfo>();
                index[key] = list;
            }
            list.Add(city);
            count++;
        }
        foreach (var list in index.Values) list.Sort((a, b) => b.Pop.CompareTo(a.Pop));
        return (index, count);
    }

    /// <summary>Крупнейшие города в квадрате локатора из 4 знаков (например MN41).</summary>
    public static List<CityInfo> InSquare(string grid4, int take)
    {
        grid4 = (grid4 ?? "").Trim().ToUpperInvariant();
        if (!Loaded || grid4.Length < 4) return new List<CityInfo>();
        return _byGrid.TryGetValue(grid4[..4], out var list) ? list.Take(take).ToList() : new List<CityInfo>();
    }

    /// <summary>Ближайший город к точке (с радиусом поиска, км). Ищет в квадрате и восьми соседних.</summary>
    public static (CityInfo? City, double Km) Nearest(double lat, double lon, double maxKm)
    {
        if (!Loaded) return (null, 0);

        var keys = new HashSet<string>();
        for (int dy = -1; dy <= 1; dy++)
        {
            for (int dx = -1; dx <= 1; dx++)
            {
                double la = Math.Clamp(lat + dy * 1.0, -89.9, 89.9);
                double lo = lon + dx * 2.0;
                while (lo < -180) lo += 360;
                while (lo >= 180) lo -= 360;
                keys.Add(Geo.ToGrid(la, lo)[..4]);
            }
        }

        CityInfo? best = null;
        double bestKm = double.MaxValue;
        foreach (var key in keys)
        {
            if (!_byGrid.TryGetValue(key, out var list)) continue;
            foreach (var c in list)
            {
                double d = Geo.DistanceKm(lat, lon, c.Lat, c.Lon);
                if (d < bestKm) { bestKm = d; best = c; }
            }
        }
        return best != null && bestKm <= maxKm ? (best, bestKm) : (null, 0);
    }
}
