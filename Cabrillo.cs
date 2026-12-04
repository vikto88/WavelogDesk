using System.Globalization;
using System.Text;

namespace WavelogDesk;

/// <summary>Сведения для шапки Cabrillo; сохраняются в настройках, чтобы не вводить их каждый раз заново.</summary>
public class CabrilloInfo
{
    public string Callsign { get; set; } = "";           // позывной в отчёте (по умолчанию — свой)
    public string Contest { get; set; } = "";           // например CQ-WW-SSB, RDXC, CQ-WPX-CW
    public string Operator { get; set; } = "SINGLE-OP"; // SINGLE-OP | MULTI-OP | CHECKLOG
    public string Assisted { get; set; } = "NON-ASSISTED";
    public string Band { get; set; } = "ALL";
    public string Mode { get; set; } = "MIXED";
    public string Power { get; set; } = "LOW";
    public string Station { get; set; } = "FIXED";
    public string Transmitter { get; set; } = "ONE";
    public string Operators { get; set; } = "";
    public string Name { get; set; } = "";
    public string Address { get; set; } = "";
    public string Email { get; set; } = "";
    public string Club { get; set; } = "";
    public string Location { get; set; } = "";
    public string Soapbox { get; set; } = "";
}

public static class Cabrillo
{
    /// <summary>Режим по классификации Cabrillo: CW, PH, FM, RY, DG.</summary>
    public static string ModeCode(string mode)
    {
        var m = ContestState.NormMode(mode);
        return m switch
        {
            "CW" => "CW",
            "SSB" or "AM" or "PHONE" => "PH",
            "FM" => "FM",
            "RTTY" => "RY",
            _ => "DG"
        };
    }

    static string A(string s) => Translit.ToAscii(s ?? "").Replace("\r", " ").Replace("\n", " ").Trim();

    static string Pad(string s, int w) => s.Length >= w ? s : s.PadRight(w);

    /// <summary>
    /// Текст журнала Cabrillo 3.0. Время и дата берутся в UTC. «Обмен» — отправленный и принятый номер или текст;
    /// RST пишется отдельным полем, как требует формат.
    /// </summary>
    public static string Build(CabrilloInfo info, string myCall, string grid, int claimedScore, IList<QsoRecord> qsos)
    {
        var sb = new StringBuilder();
        void H(string tag, string value)
        {
            value = A(value);
            if (value != "") sb.Append(tag).Append(": ").Append(value).Append("\r\n");
        }

        sb.Append("START-OF-LOG: 3.0\r\n");
        H("CALLSIGN", myCall);
        H("CONTEST", info.Contest);
        H("CATEGORY-OPERATOR", info.Operator);
        H("CATEGORY-ASSISTED", info.Assisted);
        H("CATEGORY-BAND", info.Band);
        H("CATEGORY-MODE", info.Mode);
        H("CATEGORY-POWER", info.Power);
        H("CATEGORY-STATION", info.Station);
        H("CATEGORY-TRANSMITTER", info.Transmitter);
        H("CLAIMED-SCORE", claimedScore.ToString(CultureInfo.InvariantCulture));
        H("CLUB", info.Club);
        H("CREATED-BY", "WavelogDesk " + Updater.CurrentText);
        H("EMAIL", info.Email);
        H("GRID-LOCATOR", grid);
        H("LOCATION", info.Location);
        H("NAME", info.Name);
        foreach (var line in (info.Address ?? "").Split('\n'))
            H("ADDRESS", line);
        H("OPERATORS", info.Operators);
        foreach (var line in (info.Soapbox ?? "").Split('\n'))
            H("SOAPBOX", line);

        foreach (var r in qsos.OrderBy(x => x.Utc, StringComparer.Ordinal).ThenBy(x => x.Sec))
        {
            if (!DateTime.TryParseExact(r.Utc, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t))
                continue;
            double.TryParse(r.Freq, NumberStyles.Float, CultureInfo.InvariantCulture, out var mhz);
            var khz = ((long)Math.Round(mhz * 1000)).ToString(CultureInfo.InvariantCulture);

            var rstS = r.RstS != "" ? r.RstS : "59";
            var rstR = r.RstR != "" ? r.RstR : "59";

            sb.Append("QSO: ")
              .Append(khz.PadLeft(5)).Append(' ')
              .Append(Pad(ModeCode(r.Mode), 2)).Append(' ')
              .Append(t.ToString("yyyy-MM-dd HHmm", CultureInfo.InvariantCulture)).Append(' ')
              .Append(Pad(A(myCall).ToUpperInvariant(), 13)).Append(' ')
              .Append(Pad(A(rstS), 3)).Append(' ')
              .Append(Pad(A(r.Stx), 6)).Append(' ')
              .Append(Pad(A(r.Call).ToUpperInvariant(), 13)).Append(' ')
              .Append(Pad(A(rstR), 3)).Append(' ')
              .Append(Pad(A(r.Srx), 6))
              .Append(" 0\r\n");
        }

        sb.Append("END-OF-LOG:\r\n");
        return sb.ToString();
    }
}
