using System.Text.Json;

namespace WavelogDesk;

/// <summary>Кольцо контура с «развёрнутыми» долготами (без скачков через ±180°).</summary>
public class RingData
{
    public double[] Lon = Array.Empty<double>();
    public double[] Lat = Array.Empty<double>();
    public double MinLon, MaxLon, MinLat, MaxLat;
}

public class CountryShape
{
    static readonly double[] Shifts = { 0, -360, 360 };

    public string Name = "";
    public List<RingData> Rings = new();

    // где и насколько крупно подписывать страну на карте
    public double LabelLon, LabelLat, LabelSpanDeg;

    static bool RingContains(RingData r, double x, double y)
    {
        bool inside = false;
        int n = r.Lon.Length;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            double xi = r.Lon[i], yi = r.Lat[i], xj = r.Lon[j], yj = r.Lat[j];
            if (((yi > y) != (yj > y)) && (x < (xj - xi) * (y - yi) / (yj - yi) + xi))
                inside = !inside;
        }
        return inside;
    }

    /// <summary>Лежит ли точка внутри страны (чётно-нечётное правило по всем кольцам, дыры учитываются).</summary>
    public bool Contains(double lon, double lat)
    {
        bool inside = false;
        foreach (var r in Rings)
        {
            if (lat < r.MinLat || lat > r.MaxLat) continue;
            foreach (var shift in Shifts)
            {
                double x = lon + shift;
                if (x < r.MinLon || x > r.MaxLon) continue;
                if (RingContains(r, x, lat)) inside = !inside;
                break;
            }
        }
        return inside;
    }

    public void ComputeLabel()
    {
        RingData? best = null;
        double bestArea = -1;
        foreach (var r in Rings)
        {
            double area = (r.MaxLon - r.MinLon) * (r.MaxLat - r.MinLat);
            if (area > bestArea) { bestArea = area; best = r; }
        }
        if (best == null) return;

        // центр тяжести самого крупного кольца; если оно вырождено — центр рамки
        double a = 0, cx = 0, cy = 0;
        int n = best.Lon.Length;
        for (int i = 0; i < n; i++)
        {
            int j = (i + 1) % n;
            double cr = best.Lon[i] * best.Lat[j] - best.Lon[j] * best.Lat[i];
            a += cr;
            cx += (best.Lon[i] + best.Lon[j]) * cr;
            cy += (best.Lat[i] + best.Lat[j]) * cr;
        }
        a *= 0.5;
        if (Math.Abs(a) > 1e-9) { cx /= 6 * a; cy /= 6 * a; }
        else { cx = (best.MinLon + best.MaxLon) / 2; cy = (best.MinLat + best.MaxLat) / 2; }

        if (cx > 180) cx -= 360;
        if (cx < -180) cx += 360;
        LabelLon = cx;
        LabelLat = cy;
        LabelSpanDeg = best.MaxLon - best.MinLon;
    }
}

/// <summary>Страны мира (Natural Earth через пакет world-atlas, TopoJSON). Скачиваются один раз и кэшируются.</summary>
public static class WorldMapData
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(90) };

    static string CachePath(string detail) => Path.Combine(AppSettings.Dir, $"map_countries_{detail}.json");

    /// <summary>detail: "110m" (177 стран, ~100 КБ) или "50m" (подробнее, мелкие государства, ~1 МБ).</summary>
    public static async Task<(List<CountryShape>? Countries, string Message)> LoadAsync(string detail)
    {
        var path = CachePath(detail);
        try
        {
            string json;
            bool fromCache = File.Exists(path);
            if (fromCache)
            {
                json = await File.ReadAllTextAsync(path);
            }
            else
            {
                var url = $"https://cdn.jsdelivr.net/npm/world-atlas@2/countries-{detail}.json";
                json = await Http.GetStringAsync(url);
            }

            var countries = await Task.Run(() => Parse(json));
            if (!fromCache)
            {
                Directory.CreateDirectory(AppSettings.Dir);
                await File.WriteAllTextAsync(path, json);
            }
            return (countries, "");
        }
        catch (Exception ex)
        {
            AppLog.Write($"Карта: не удалось получить страны {detail}", ex);
            try { if (File.Exists(path) && ex is JsonException) File.Delete(path); } catch { }
            var msg = ex is HttpRequestException || ex is TaskCanceledException ? "нет доступа к интернету" : ex.Message;
            return (null, msg);
        }
    }

    static RingData MakeRing(double[] raw)
    {
        int n = raw.Length / 2;
        var ring = new RingData { Lon = new double[n], Lat = new double[n] };

        // убираем скачки долготы через ±180°, иначе ребро растягивается поперёк всей карты
        double prev = raw[0];
        ring.Lon[0] = prev;
        ring.Lat[0] = raw[1];
        double minLon = prev, maxLon = prev, minLat = raw[1], maxLat = raw[1];
        for (int i = 1; i < n; i++)
        {
            double lon = raw[2 * i], lat = raw[2 * i + 1];
            while (lon - prev > 180) lon -= 360;
            while (prev - lon > 180) lon += 360;
            ring.Lon[i] = lon;
            ring.Lat[i] = lat;
            prev = lon;
            if (lon < minLon) minLon = lon;
            if (lon > maxLon) maxLon = lon;
            if (lat < minLat) minLat = lat;
            if (lat > maxLat) maxLat = lat;
        }
        ring.MinLon = minLon; ring.MaxLon = maxLon; ring.MinLat = minLat; ring.MaxLat = maxLat;
        return ring;
    }

    /// <summary>Разбор TopoJSON (в том числе квантованного): страны → кольца в градусах.</summary>
    public static List<CountryShape> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        double sx = 1, sy = 1, tx = 0, ty = 0;
        bool quantized = false;
        if (root.TryGetProperty("transform", out var tr))
        {
            var sc = tr.GetProperty("scale");
            var tl = tr.GetProperty("translate");
            sx = sc[0].GetDouble(); sy = sc[1].GetDouble();
            tx = tl[0].GetDouble(); ty = tl[1].GetDouble();
            quantized = true;
        }

        var arcsEl = root.GetProperty("arcs");
        var arcs = new List<(double X, double Y)[]>(arcsEl.GetArrayLength());
        foreach (var arc in arcsEl.EnumerateArray())
        {
            var pts = new List<(double X, double Y)>();
            long x = 0, y = 0;
            foreach (var p in arc.EnumerateArray())
            {
                double px = p[0].GetDouble(), py = p[1].GetDouble();
                if (quantized)
                {
                    x += (long)px;
                    y += (long)py;
                    pts.Add((x * sx + tx, y * sy + ty));
                }
                else
                {
                    pts.Add((px, py));
                }
            }
            arcs.Add(pts.ToArray());
        }

        void AddRing(JsonElement ring, List<double[]> into)
        {
            var coords = new List<double>();
            bool first = true;
            foreach (var idxEl in ring.EnumerateArray())
            {
                int idx = idxEl.GetInt32();
                var arc = idx >= 0 ? arcs[idx] : arcs[~idx];
                IEnumerable<(double X, double Y)> seq = idx >= 0 ? arc : arc.AsEnumerable().Reverse();
                // конец предыдущей дуги совпадает с началом следующей — повтор пропускаем
                foreach (var p in seq.Skip(first ? 0 : 1))
                {
                    coords.Add(p.X);
                    coords.Add(p.Y);
                }
                first = false;
            }
            if (coords.Count >= 6) into.Add(coords.ToArray());
        }

        void Geom(JsonElement g, List<double[]> into)
        {
            if (!g.TryGetProperty("type", out var tp) || tp.ValueKind != JsonValueKind.String) return;
            var type = tp.GetString();
            if (type == "GeometryCollection")
            {
                foreach (var sub in g.GetProperty("geometries").EnumerateArray()) Geom(sub, into);
            }
            else if (type == "Polygon")
            {
                foreach (var ring in g.GetProperty("arcs").EnumerateArray()) AddRing(ring, into);
            }
            else if (type == "MultiPolygon")
            {
                foreach (var poly in g.GetProperty("arcs").EnumerateArray())
                    foreach (var ring in poly.EnumerateArray()) AddRing(ring, into);
            }
        }

        var result = new List<CountryShape>();
        var objects = root.GetProperty("objects");

        if (objects.TryGetProperty("countries", out var countries) &&
            countries.TryGetProperty("geometries", out var geoms))
        {
            foreach (var g in geoms.EnumerateArray())
            {
                string name = "";
                if (g.TryGetProperty("properties", out var pr) &&
                    pr.TryGetProperty("name", out var nm) && nm.ValueKind == JsonValueKind.String)
                    name = nm.GetString() ?? "";

                var raw = new List<double[]>();
                Geom(g, raw);
                if (raw.Count == 0) continue;

                var shape = new CountryShape { Name = name };
                foreach (var r in raw) shape.Rings.Add(MakeRing(r));
                shape.ComputeLabel();
                result.Add(shape);
            }
        }
        else if (objects.TryGetProperty("land", out var land))
        {
            // запасной вариант: только суша без границ
            var raw = new List<double[]>();
            Geom(land, raw);
            var shape = new CountryShape();
            foreach (var r in raw) shape.Rings.Add(MakeRing(r));
            if (shape.Rings.Count > 0) result.Add(shape);
        }
        return result;
    }
}
