namespace WavelogDesk;

/// <summary>Локаторы Maidenhead, расстояние, азимут, положение Солнца.</summary>
public static class Geo
{
    const double EarthKm = 6371.0;

    static double Rad(double d) => d * Math.PI / 180.0;
    static double Deg(double r) => r * 180.0 / Math.PI;

    /// <summary>Центр квадрата локатора (2, 4, 6 или 8 знаков).</summary>
    public static bool TryGrid(string grid, out double lat, out double lon)
    {
        lat = 0;
        lon = 0;
        grid = (grid ?? "").Trim().ToUpperInvariant();
        if (grid.Length % 2 == 1) grid = grid[..^1];
        if (grid.Length > 8) grid = grid[..8];
        if (grid.Length < 2) return false;

        if (grid[0] < 'A' || grid[0] > 'R' || grid[1] < 'A' || grid[1] > 'R') return false;
        double lo = -180 + (grid[0] - 'A') * 20.0;
        double la = -90 + (grid[1] - 'A') * 10.0;
        double wLon = 20, wLat = 10;

        if (grid.Length >= 4)
        {
            if (!char.IsAsciiDigit(grid[2]) || !char.IsAsciiDigit(grid[3])) return false;
            lo += (grid[2] - '0') * 2.0;
            la += (grid[3] - '0') * 1.0;
            wLon = 2; wLat = 1;
        }
        if (grid.Length >= 6)
        {
            if (grid[4] < 'A' || grid[4] > 'X' || grid[5] < 'A' || grid[5] > 'X') return false;
            lo += (grid[4] - 'A') * (2.0 / 24);
            la += (grid[5] - 'A') * (1.0 / 24);
            wLon = 2.0 / 24; wLat = 1.0 / 24;
        }
        if (grid.Length >= 8)
        {
            if (!char.IsAsciiDigit(grid[6]) || !char.IsAsciiDigit(grid[7])) return false;
            lo += (grid[6] - '0') * (2.0 / 240);
            la += (grid[7] - '0') * (1.0 / 240);
            wLon = 2.0 / 240; wLat = 1.0 / 240;
        }

        lon = lo + wLon / 2;
        lat = la + wLat / 2;
        return true;
    }

    /// <summary>Юго-западный угол квадрата из 4 знаков (для карты).</summary>
    public static bool TryCorner(string grid4, out double lat0, out double lon0)
    {
        lat0 = 0;
        lon0 = 0;
        grid4 = (grid4 ?? "").Trim().ToUpperInvariant();
        if (grid4.Length < 4) return false;
        if (grid4[0] < 'A' || grid4[0] > 'R' || grid4[1] < 'A' || grid4[1] > 'R') return false;
        if (!char.IsAsciiDigit(grid4[2]) || !char.IsAsciiDigit(grid4[3])) return false;
        lon0 = -180 + (grid4[0] - 'A') * 20.0 + (grid4[2] - '0') * 2.0;
        lat0 = -90 + (grid4[1] - 'A') * 10.0 + (grid4[3] - '0');
        return true;
    }

    /// <summary>Локатор из 6 знаков по координатам (например JN58td).</summary>
    public static string ToGrid(double lat, double lon)
    {
        lon = Math.Clamp(lon + 180.0, 0, 359.99999);
        lat = Math.Clamp(lat + 90.0, 0, 179.99999);
        int f1 = (int)(lon / 20), f2 = (int)(lat / 10);
        lon -= f1 * 20; lat -= f2 * 10;
        int s1 = (int)(lon / 2), s2 = (int)lat;
        lon -= s1 * 2; lat -= s2;
        int u1 = Math.Min(23, (int)(lon * 12)), u2 = Math.Min(23, (int)(lat * 24));
        return $"{(char)('A' + f1)}{(char)('A' + f2)}{s1}{s2}{(char)('a' + u1)}{(char)('a' + u2)}";
    }

    public static double DistanceKm(double lat1, double lon1, double lat2, double lon2)
    {
        double p1 = Rad(lat1), p2 = Rad(lat2);
        double dp = p2 - p1, dl = Rad(lon2 - lon1);
        double a = Math.Sin(dp / 2) * Math.Sin(dp / 2) +
                   Math.Cos(p1) * Math.Cos(p2) * Math.Sin(dl / 2) * Math.Sin(dl / 2);
        return 2 * EarthKm * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
    }

    public static double BearingDeg(double lat1, double lon1, double lat2, double lon2)
    {
        double p1 = Rad(lat1), p2 = Rad(lat2), dl = Rad(lon2 - lon1);
        double y = Math.Sin(dl) * Math.Cos(p2);
        double x = Math.Cos(p1) * Math.Sin(p2) - Math.Sin(p1) * Math.Cos(p2) * Math.Cos(dl);
        return (Deg(Math.Atan2(y, x)) + 360.0) % 360.0;
    }

    /// <summary>Высота Солнца над горизонтом, градусы (алгоритм NOAA).</summary>
    public static double SunElevation(double lat, double lon, DateTime utc)
    {
        double jd = utc.ToOADate() + 2415018.5;
        double t = (jd - 2451545.0) / 36525.0;

        double l0 = (280.46646 + t * (36000.76983 + t * 0.0003032)) % 360.0;
        double m = 357.52911 + t * (35999.05029 - 0.0001537 * t);
        double e = 0.016708634 - t * (0.000042037 + 0.0000001267 * t);
        double mr = Rad(m);

        double c = Math.Sin(mr) * (1.914602 - t * (0.004817 + 0.000014 * t))
                 + Math.Sin(2 * mr) * (0.019993 - 0.000101 * t)
                 + Math.Sin(3 * mr) * 0.000289;
        double trueLong = l0 + c;
        double omega = 125.04 - 1934.136 * t;
        double lambda = trueLong - 0.00569 - 0.00478 * Math.Sin(Rad(omega));

        double eps0 = 23.0 + (26.0 + (21.448 - t * (46.815 + t * (0.00059 - t * 0.001813))) / 60.0) / 60.0;
        double eps = eps0 + 0.00256 * Math.Cos(Rad(omega));
        double decl = Math.Asin(Math.Sin(Rad(eps)) * Math.Sin(Rad(lambda)));

        double y = Math.Tan(Rad(eps) / 2);
        y *= y;
        double l0r = Rad(l0);
        double eqTime = 4.0 * Deg(y * Math.Sin(2 * l0r) - 2 * e * Math.Sin(mr)
                                  + 4 * e * y * Math.Sin(mr) * Math.Cos(2 * l0r)
                                  - 0.5 * y * y * Math.Sin(4 * l0r)
                                  - 1.25 * e * e * Math.Sin(2 * mr));

        double minutes = utc.Hour * 60 + utc.Minute + utc.Second / 60.0;
        double solarMin = ((minutes + eqTime + 4.0 * lon) % 1440.0 + 1440.0) % 1440.0;
        double hourAngle = solarMin / 4.0 - 180.0;

        double cosZ = Math.Sin(Rad(lat)) * Math.Sin(decl) +
                      Math.Cos(Rad(lat)) * Math.Cos(decl) * Math.Cos(Rad(hourAngle));
        cosZ = Math.Clamp(cosZ, -1.0, 1.0);
        return 90.0 - Deg(Math.Acos(cosZ));
    }
}
