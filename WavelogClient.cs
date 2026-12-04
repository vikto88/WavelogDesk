using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace WavelogDesk;

/// <summary>Клиент Wavelog: API v1 (ключ в теле запроса) и API v2 (Bearer-токен, нужен для правки/удаления).</summary>
public class WavelogClient
{
    static readonly HttpClient Http = CreateHttp();
    readonly AppSettings _s;

    static HttpClient CreateHttp()
    {
        var h = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        h.DefaultRequestHeaders.Add("Accept", "application/json");
        return h;
    }

    public WavelogClient(AppSettings s) { _s = s; }

    int TimeoutSec => Math.Clamp(_s.TimeoutSec, 3, 300);

    string Base
    {
        get
        {
            var u = _s.Url.Trim().TrimEnd('/');
            if (u.EndsWith("/index.php", StringComparison.OrdinalIgnoreCase)) u = u[..^10];
            return u;
        }
    }

    string Api(string path) => $"{Base}/index.php/api/{path}";
    string ApiV2(string path) => $"{Base}/index.php/api/v2/{path}";

    static string Describe(Exception ex, int sec) =>
        ex is OperationCanceledException ? $"таймаут {sec} с" : ex.Message;

    async Task<(bool Reached, HttpStatusCode Code, string Body)> PostAsync(
        string path, Dictionary<string, object> payload, bool longRun = false)
    {
        int sec = longRun ? 300 : TimeoutSec;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(sec));
            var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
            using var resp = await Http.PostAsync(Api(path), content, cts.Token);
            var body = await resp.Content.ReadAsStringAsync(cts.Token);
            return (true, resp.StatusCode, body);
        }
        catch (Exception ex)
        {
            return (false, 0, Describe(ex, sec));
        }
    }

    async Task<(bool Reached, HttpStatusCode Code, string Body)> V2Async(
        HttpMethod method, string path, object? body = null)
    {
        int sec = TimeoutSec;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(sec));
            using var req = new HttpRequestMessage(method, ApiV2(path));
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _s.ApiV2Token.Trim());
            if (body != null)
                req.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            using var resp = await Http.SendAsync(req, cts.Token);
            var text = await resp.Content.ReadAsStringAsync(cts.Token);
            return (true, resp.StatusCode, text);
        }
        catch (Exception ex)
        {
            return (false, 0, Describe(ex, sec));
        }
    }

    static string Str(JsonElement e, params string[] names)
    {
        if (e.ValueKind != JsonValueKind.Object) return "";
        foreach (var n in names)
            if (e.TryGetProperty(n, out var v) && v.ValueKind != JsonValueKind.Null && v.ValueKind != JsonValueKind.Undefined)
                return v.ToString();
        return "";
    }

    static double? Dbl(string s) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

    static bool? Bool(JsonElement e, string name)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.True) return true;
        if (v.ValueKind == JsonValueKind.False) return false;
        if (v.ValueKind == JsonValueKind.Number) return v.TryGetInt32(out var i) && i != 0;
        if (v.ValueKind == JsonValueKind.String)
        {
            var s = (v.GetString() ?? "").Trim().ToLowerInvariant();
            if (s is "1" or "true" or "yes") return true;
            if (s is "0" or "false" or "no" or "") return false;
        }
        return null;
    }

    static string Flatten(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.Array)
            return string.Join("; ", e.EnumerateArray().Select(x => x.ToString()));
        return e.ToString();
    }

    static string V2Error(HttpStatusCode code, string body)
    {
        try
        {
            using var d = JsonDocument.Parse(body);
            if (d.RootElement.ValueKind == JsonValueKind.Object &&
                d.RootElement.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.Object)
            {
                var c = Str(e, "code");
                var m = Str(e, "message");
                var t = (c + ": " + m).Trim(' ', ':');
                if (t != "") return t;
            }
        }
        catch { }
        return $"HTTP {(int)code}";
    }

    // ---------------- v1 ----------------

    public async Task<SendResult> SendQsoAsync(string adif, string stationProfileId)
    {
        var r = await PostAsync("qso", new Dictionary<string, object>
        {
            ["key"] = _s.ApiKey,
            ["station_profile_id"] = stationProfileId,
            ["type"] = "adif",
            ["string"] = adif
        });

        if (!r.Reached) return new SendResult(SendState.NetworkError, r.Body);
        if ((int)r.Code >= 500) return new SendResult(SendState.NetworkError, $"HTTP {(int)r.Code}");

        try
        {
            using var doc = JsonDocument.Parse(r.Body);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                var status = Str(root, "status");
                var reason = Str(root, "reason");
                int errors = 0;
                if (root.TryGetProperty("adif_errors", out var ae) && ae.ValueKind == JsonValueKind.Number)
                    ae.TryGetInt32(out errors);
                var msgs = root.TryGetProperty("messages", out var m) ? Flatten(m) : "";

                if (status == "created" && errors == 0 && (int)r.Code < 300)
                    return new SendResult(SendState.Ok, "OK");

                var text = string.Join(" ", new[] { status, reason, msgs }.Where(x => !string.IsNullOrWhiteSpace(x)));
                if (text == "") text = $"HTTP {(int)r.Code}";
                return new SendResult(SendState.Rejected, text);
            }
        }
        catch (JsonException) { }

        return new SendResult(SendState.Rejected,
            $"Ответ не похож на API Wavelog (HTTP {(int)r.Code}). Проверьте URL и API-ключ.");
    }

    public async Task<LookupInfo?> LookupAsync(string call, string band, string mode)
    {
        var r = await PostAsync("private_lookup", new Dictionary<string, object>
        {
            ["key"] = _s.ApiKey,
            ["callsign"] = call,
            ["band"] = band,
            ["mode"] = mode,
            ["callbook"] = true
        });
        if (!r.Reached || (int)r.Code >= 400) return null;

        try
        {
            using var doc = JsonDocument.Parse(r.Body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            JsonElement cb = default;
            if (root.TryGetProperty("callbook", out var c) && c.ValueKind == JsonValueKind.Object) cb = c;

            string First(params string[] v) => v.FirstOrDefault(x => x != "") ?? "";

            return new LookupInfo
            {
                Dxcc = Str(root, "dxcc"),
                DxccId = Str(root, "dxcc_id"),
                Cqz = Str(root, "dxcc_cqz"),
                Cont = Str(root, "cont"),
                DxccLat = Dbl(Str(root, "dxcc_lat")),
                DxccLon = Dbl(Str(root, "dxcc_long")),
                Name = First(Str(root, "name"), Str(cb, "name")),
                Qth = First(Str(root, "location"), Str(root, "qth"), Str(cb, "qth")),
                Grid = First(Str(root, "gridsquare"), Str(cb, "gridsquare")),
                Worked = Bool(root, "call_worked"),
                WorkedBand = Bool(root, "call_worked_band"),
                CallConfirmed = Bool(root, "call_confirmed"),
                CallConfirmedBand = Bool(root, "call_confirmed_band"),
                DxccConfirmed = Bool(root, "dxcc_confirmed"),
                DxccConfirmedBand = Bool(root, "dxcc_confirmed_on_band")
            };
        }
        catch (JsonException) { return null; }
    }

    public async Task<(bool Ok, string Message, List<StationItem> List)> StationsAsync()
    {
        var list = new List<StationItem>();
        int sec = TimeoutSec;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(sec));
            using var resp = await Http.GetAsync(Api("station_info/" + Uri.EscapeDataString(_s.ApiKey)), cts.Token);
            var body = await resp.Content.ReadAsStringAsync(cts.Token);
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return (false, "Wavelog вернул ошибку — проверьте API-ключ.", list);

            foreach (var e in doc.RootElement.EnumerateArray())
            {
                var id = Str(e, "station_id");
                if (id == "") continue;
                var name = Str(e, "station_profile_name");
                var call = Str(e, "station_callsign");
                var active = Str(e, "station_active");
                list.Add(new StationItem
                {
                    Id = id,
                    Display = $"{name} — {call} (ID {id})",
                    Grid = Str(e, "station_gridsquare"),
                    Active = active == "1" || active.Equals("true", StringComparison.OrdinalIgnoreCase)
                });
            }
            return list.Count == 0
                ? (false, "Подключение есть, но станций (профилей) не найдено.", list)
                : (true, $"Подключено. Найдено станций: {list.Count}", list);
        }
        catch (JsonException)
        {
            return (false, "Ответ не JSON — проверьте URL (нужен адрес вашего Wavelog).", list);
        }
        catch (Exception ex)
        {
            return (false, "Нет связи: " + Describe(ex, sec), list);
        }
    }

    /// <summary>Выгрузка QSO из Wavelog (ADIF внутри JSON), дельта-загрузка по fetchfromid.</summary>
    public async Task<(bool Ok, string Message, string Adif, long LastId)> FetchContactsAsync(string stationId, long fromId)
    {
        var r = await PostAsync("get_contacts_adif", new Dictionary<string, object>
        {
            ["key"] = _s.ApiKey,
            ["station_id"] = stationId,
            ["fetchfromid"] = fromId
        }, longRun: true);

        if (!r.Reached) return (false, "Нет связи: " + r.Body, "", 0);

        try
        {
            using var doc = JsonDocument.Parse(r.Body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return (false, "Неожиданный ответ Wavelog", "", 0);

            var msg = Str(root, "message");
            var reason = Str(root, "reason");

            if ((int)r.Code >= 400)
                return (false, $"HTTP {(int)r.Code} {reason} {msg}".Trim(), "", 0);

            var adif = Str(root, "adif");
            long.TryParse(Str(root, "lastfetchedid"), out var last);
            var count = Str(root, "exported_qsos");

            if (adif == "")
            {
                if (count == "0" || msg.Contains("successful", StringComparison.OrdinalIgnoreCase))
                    return (true, msg, "", last);
                var err = reason != "" ? reason : msg;
                if (err == "") err = "Пустой ответ";
                return (false, err, "", 0);
            }
            return (true, msg, adif, last);
        }
        catch (JsonException)
        {
            return (false, $"Ответ не JSON (HTTP {(int)r.Code}) — проверьте URL.", "", 0);
        }
    }

    public async Task PushRadioAsync(string radio, long hz, string mode)
    {
        await PostAsync("radio", new Dictionary<string, object>
        {
            ["key"] = _s.ApiKey,
            ["radio"] = radio,
            ["frequency"] = hz,
            ["mode"] = mode,
            ["timestamp"] = DateTime.UtcNow.ToString("yyyy/MM/dd HH:mm")
        });
    }

    // ---------------- v2: проверка токена, правка и удаление ----------------

    public async Task<(bool Ok, string Message)> TestV2Async()
    {
        if (string.IsNullOrWhiteSpace(_s.ApiV2Token)) return (false, "Токен не указан.");
        var r = await V2Async(HttpMethod.Get, "token");
        if (!r.Reached) return (false, "Нет связи: " + r.Body);
        if ((int)r.Code >= 400) return (false, V2Error(r.Code, r.Body));

        try
        {
            using var doc = JsonDocument.Parse(r.Body);
            if (doc.RootElement.TryGetProperty("data", out var data) &&
                data.ValueKind == JsonValueKind.Object &&
                data.TryGetProperty("scopes", out var sc) && sc.ValueKind == JsonValueKind.Array)
            {
                var scopes = string.Join(", ", sc.EnumerateArray().Select(x => x.ToString()));
                var need = new[] { "qso:read", "qso:write", "qso:delete" }
                    .Where(n => !sc.EnumerateArray().Any(x => x.ToString() == n)).ToList();
                return need.Count == 0
                    ? (true, "Токен принят. Права: " + scopes)
                    : (true, "Токен принят, но не хватает прав: " + string.Join(", ", need));
            }
        }
        catch (JsonException) { }
        return (true, "Токен принят.");
    }

    /// <summary>Находит числовой id связи в Wavelog по позывному, времени (до минуты) и диапазону.</summary>
    public async Task<(long Id, string Error)> FindQsoIdAsync(QsoRecord rec, string stationId)
    {
        if (!DateTime.TryParseExact(rec.Utc, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var dt))
            return (0, "Не удалось разобрать дату записи.");

        var day = dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var q = $"qso?callsign={Uri.EscapeDataString(rec.Call)}&qso_since={day}&qso_until={day}" +
                $"&station_id={Uri.EscapeDataString(stationId)}&per_page=200";
        var r = await V2Async(HttpMethod.Get, q);
        if (!r.Reached) return (0, "Нет связи: " + r.Body);
        if ((int)r.Code >= 400) return (0, V2Error(r.Code, r.Body));

        try
        {
            using var doc = JsonDocument.Parse(r.Body);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                return (0, "Неожиданный ответ Wavelog.");

            long found = 0;
            int hits = 0;
            foreach (var e in data.EnumerateArray())
            {
                var when = Str(e, "qso_date").Replace('T', ' ');
                if (!when.StartsWith(rec.Utc, StringComparison.Ordinal)) continue;
                var band = Str(e, "band");
                if (rec.Band != "" && band != "" && !band.Equals(rec.Band, StringComparison.OrdinalIgnoreCase)) continue;
                if (long.TryParse(Str(e, "id"), out var id)) { found = id; hits++; }
            }
            if (hits == 1) return (found, "");
            if (hits == 0)
                return (0, "Запись не найдена в Wavelog (возможно, её уже изменили или удалили). Нажмите «Загрузить заново».");
            return (0, "В Wavelog несколько записей с тем же позывным, временем и диапазоном — измените нужную в самом Wavelog.");
        }
        catch (JsonException)
        {
            return (0, "Ответ не JSON.");
        }
    }

    public static QsoRecord FromV2(JsonElement e, QsoRecord old)
    {
        string P(string name, string fallback)
        {
            if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v))
                return v.ValueKind == JsonValueKind.Null ? "" : v.ToString();
            return fallback;
        }

        string utc = old.Utc;
        int sec = old.Sec;
        var when = P("qso_date", "").Replace('T', ' ');
        if (when.Length >= 19) when = when[..19];
        if (DateTime.TryParseExact(when, new[] { "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm" },
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
        {
            utc = dt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            sec = dt.Second;
        }

        string freq = old.Freq;
        if (double.TryParse(P("freq", ""), NumberStyles.Float, CultureInfo.InvariantCulture, out var hz) && hz > 0)
            freq = (hz / 1_000_000.0).ToString("0.000000", CultureInfo.InvariantCulture);

        var mode = P("mode", "");
        var sub = P("submode", "");
        if (mode == "") mode = old.Mode;
        else if (sub != "") mode = mode + "/" + sub;

        return new QsoRecord
        {
            Utc = utc,
            Sec = sec,
            Call = P("call", old.Call),
            Band = P("band", old.Band),
            Freq = freq,
            Mode = mode,
            Rst = P("rst_sent", "") + "/" + P("rst_rcvd", ""),
            Name = P("name", old.Name),
            Qth = P("qth", old.Qth),
            Grid = P("gridsquare", old.Grid),
            Country = old.Country,
            DxccId = old.DxccId,
            Comment = P("comment", old.Comment)
        };
    }

    public async Task<(bool Ok, string Message, QsoRecord? Updated)> PatchQsoAsync(
        long id, Dictionary<string, object> fields, QsoRecord old)
    {
        var r = await V2Async(HttpMethod.Patch, $"qso/{id}", fields);
        if (!r.Reached) return (false, "Нет связи: " + r.Body, null);
        if ((int)r.Code >= 400) return (false, V2Error(r.Code, r.Body), null);

        try
        {
            using var doc = JsonDocument.Parse(r.Body);
            if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
                return (true, "OK", FromV2(data, old));
        }
        catch (JsonException) { }
        return (false, "Wavelog принял запрос, но ответ не удалось разобрать. Нажмите «Обновить» или «Загрузить заново».", null);
    }

    public async Task<(bool Ok, string Message)> DeleteQsoAsync(long id)
    {
        var r = await V2Async(HttpMethod.Delete, $"qso/{id}");
        if (!r.Reached) return (false, "Нет связи: " + r.Body);
        if ((int)r.Code is 204 or 200) return (true, "OK");
        return (false, V2Error(r.Code, r.Body));
    }
}
