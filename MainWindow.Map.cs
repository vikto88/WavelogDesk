using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Media;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Navigation;
using System.Windows.Threading;
using Microsoft.Win32;
using Ellipse = System.Windows.Shapes.Ellipse;
using Line = System.Windows.Shapes.Line;
using Rectangle = System.Windows.Shapes.Rectangle;
using Shape = System.Windows.Shapes.Shape;
using ShapePath = System.Windows.Shapes.Path;

namespace WavelogDesk;

/// <summary>Главное окно: карта локаторов и стран, масштаб, перетаскивание.</summary>
public partial class MainWindow
{
    // ---------- карта локаторов: масштаб, перетаскивание, контуры суши ----------

    const double MapS = 2.0;               // условных единиц на градус
    const double MapW = 360 * MapS;        // 720
    const double MapH = 180 * MapS;        // 360

    readonly MatrixTransform _mapTf = new();
    double _mz = 1;                        // пользовательский масштаб (1 = вся карта)
    double _mtx, _mty;                     // сдвиг, px
    bool _mapPanning, _mapBuilt, _detailPending, _landRequested, _land50Requested;
    Point _mapLast;
    ShapePath? _landPath, _bordersPath, _sqLinesPath, _amberPath, _greenPath, _fieldLinesPath;
    List<CountryShape>? _countries;
    Canvas? _labelLayer;
    Ellipse? _ownDot;

    double MapFit
    {
        get
        {
            double w = MapCanvas.ActualWidth, h = MapCanvas.ActualHeight;
            return w <= 0 || h <= 0 ? 0 : Math.Min(w / MapW, h / MapH);
        }
    }

    double MapK => MapFit * _mz;

    void MainTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.OriginalSource, MainTabs)) return;
        if (ReferenceEquals(MainTabs.SelectedItem, TabMap))
        {
            // даём вкладке разместиться, чтобы знать её размеры
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (_mapDirty || !_mapBuilt) RenderMap();
            }));
        }
    }

    static StreamGeometry MakeLines(double stepLon, double stepLat)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            for (double lon = -180; lon <= 180 + 1e-9; lon += stepLon)
            {
                double x = (lon + 180) * MapS;
                ctx.BeginFigure(new Point(x, 0), false, false);
                ctx.LineTo(new Point(x, MapH), true, false);
            }
            for (double lat = -90; lat <= 90 + 1e-9; lat += stepLat)
            {
                double y = (90 - lat) * MapS;
                ctx.BeginFigure(new Point(0, y), false, false);
                ctx.LineTo(new Point(MapW, y), true, false);
            }
        }
        return g;
    }

    StreamGeometry MakeSquares(IEnumerable<string> grids)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            foreach (var key in grids)
            {
                if (!Geo.TryCorner(key, out var la0, out var lo0)) continue;
                double x = (lo0 + 180) * MapS, y = (90 - la0 - 1) * MapS;
                ctx.BeginFigure(new Point(x, y), true, true);
                ctx.LineTo(new Point(x + 2 * MapS, y), true, false);
                ctx.LineTo(new Point(x + 2 * MapS, y + MapS), true, false);
                ctx.LineTo(new Point(x, y + MapS), true, false);
            }
        }
        g.Transform = _mapTf;
        return g;
    }

    /// <summary>Заливка (filled = true) или линии границ (filled = false) для всех стран.</summary>
    StreamGeometry MakeCountryGeometry(List<CountryShape> countries, bool filled)
    {
        var g = new StreamGeometry { FillRule = FillRule.EvenOdd };
        using (var ctx = g.Open())
        {
            foreach (var c in countries)
            {
                // у Антарктиды контур по краю карты не нужен
                if (!filled && c.Name == "Antarctica") continue;
                foreach (var r in c.Rings)
                {
                    AddRingFigure(ctx, r, 0, filled);
                    if (r.MaxLon > 180) AddRingFigure(ctx, r, -360, filled);   // часть за правым краем — на левую сторону
                    if (r.MinLon < -180) AddRingFigure(ctx, r, 360, filled);   // часть за левым краем — на правую сторону
                }
            }
        }
        g.Transform = _mapTf;
        return g;
    }

    static void AddRingFigure(StreamGeometryContext ctx, RingData r, double shift, bool filled)
    {
        int n = r.Lon.Length;
        if (n < 3) return;
        var pts = new List<Point>(n);
        for (int i = 0; i < n; i++)
            pts.Add(new Point((r.Lon[i] + shift + 180) * MapS, (90 - r.Lat[i]) * MapS));
        var first = pts[0];
        pts.RemoveAt(0);
        ctx.BeginFigure(first, filled, true);
        ctx.PolyLineTo(pts, true, false);
    }

    void EnsureMapElements()
    {
        if (_landPath != null) return;
        MapCanvas.Children.Clear();

        var land = new ShapePath { IsHitTestVisible = false, Opacity = 0.30 };
        land.SetResourceReference(Shape.FillProperty, "Muted");
        var clip = new RectangleGeometry(new Rect(0, 0, MapW, MapH)) { Transform = _mapTf };
        land.Clip = clip;

        var borders = new ShapePath
        {
            IsHitTestVisible = false, StrokeThickness = 0.7, Opacity = 0.55, Clip = clip,
            Visibility = _s.MapCountries ? Visibility.Visible : Visibility.Collapsed
        };
        borders.SetResourceReference(Shape.StrokeProperty, "Muted");

        var sq = new ShapePath
        {
            IsHitTestVisible = false, StrokeThickness = 0.5, Opacity = 0.8,
            Visibility = Visibility.Collapsed, Data = MakeLines(2, 1)
        };
        sq.SetResourceReference(Shape.StrokeProperty, "Line");
        sq.Data.Transform = _mapTf;

        var amber = new ShapePath { IsHitTestVisible = false, Fill = Hex("#F59E0B"), Opacity = 0.9 };
        var green = new ShapePath { IsHitTestVisible = false, Fill = Hex("#16A34A"), Opacity = 0.95 };

        var fields = new ShapePath { IsHitTestVisible = false, StrokeThickness = 1.0, Data = MakeLines(20, 10) };
        fields.SetResourceReference(Shape.StrokeProperty, "Line");
        fields.Data.Transform = _mapTf;

        var labels = new Canvas { IsHitTestVisible = false };

        var dot = new Ellipse
        {
            Width = 12, Height = 12, StrokeThickness = 2, Stroke = Brushes.White,
            IsHitTestVisible = false, Visibility = Visibility.Collapsed
        };
        dot.SetResourceReference(Shape.FillProperty, "Accent");

        MapCanvas.Children.Add(land);
        MapCanvas.Children.Add(sq);
        MapCanvas.Children.Add(amber);
        MapCanvas.Children.Add(green);
        MapCanvas.Children.Add(borders);
        MapCanvas.Children.Add(fields);
        MapCanvas.Children.Add(labels);
        MapCanvas.Children.Add(dot);

        _landPath = land;
        _bordersPath = borders;
        _sqLinesPath = sq;
        _amberPath = amber;
        _greenPath = green;
        _fieldLinesPath = fields;
        _labelLayer = labels;
        _ownDot = dot;
    }

    void BuildQsoGeometry()
    {
        if (_greenPath == null || _amberPath == null) return;
        _greenPath.Data = MakeSquares(_index.GridInfo.Where(k => k.Value.Conf).Select(k => k.Key));
        _amberPath.Data = MakeSquares(_index.GridInfo.Where(k => !k.Value.Conf).Select(k => k.Key));
    }

    void RenderMap()
    {
        // вкладка ещё не размещена — повторим по SizeChanged
        if (MapCanvas.ActualWidth < 50 || MapCanvas.ActualHeight < 50) return;

        _mapDirty = false;
        EnsureMapElements();
        BuildQsoGeometry();

        if (!_mapBuilt)
        {
            _mapBuilt = true;
            MapReset();
        }
        else
        {
            MapApplyTransform();
            MapRequestDetail();
            UpdateMapInfo();
        }
        _ = EnsureLandAsync();
    }

    void ApplyCountries(List<CountryShape> countries)
    {
        if (_landPath == null || _bordersPath == null) return;
        _countries = countries;
        _landPath.Data = MakeCountryGeometry(countries, true);
        _bordersPath.Data = MakeCountryGeometry(countries, false);
        MapRequestDetail();
    }

    async Task EnsureLandAsync()
    {
        if (_landRequested || _landPath == null) return;
        _landRequested = true;
        LblMapStatus.Text = "Загрузка карты стран…";

        var r = await WorldMapData.LoadAsync("110m");
        if (r.Countries == null)
        {
            LblMapStatus.Text = "Карта стран недоступна: " + r.Message + ". Нужен интернет при первом открытии вкладки.";
            _landRequested = false; // повторим при следующем открытии вкладки
            return;
        }
        LblMapStatus.Text = "";
        if (!_land50Requested) ApplyCountries(r.Countries);
        _ = MaybeLoadDetailedLandAsync();
    }

    async Task MaybeLoadDetailedLandAsync()
    {
        if (_land50Requested || _mz < 4 || _landPath == null) return;
        _land50Requested = true;
        var r = await WorldMapData.LoadAsync("50m");
        if (r.Countries == null) return;   // останемся на грубых контурах
        ApplyCountries(r.Countries);
    }

    void UpdateMapInfo()
    {
        int confirmed = _index.GridInfo.Count(k => k.Value.Conf);
        LblMapInfo.Text = $"Квадратов (4 знака): {_index.GridInfo.Count}, подтверждено: {confirmed} · масштаб ×{_mz:0.#}";
    }

    void MapClamp()
    {
        double k = MapK, w = MapCanvas.ActualWidth, h = MapCanvas.ActualHeight;
        double cw = MapW * k, ch = MapH * k;
        _mtx = cw <= w ? (w - cw) / 2 : Math.Clamp(_mtx, w - cw, 0);
        _mty = ch <= h ? (h - ch) / 2 : Math.Clamp(_mty, h - ch, 0);
    }

    void MapApplyTransform()
    {
        double k = MapK;
        if (k <= 0) return;
        _mapTf.Matrix = new Matrix(k, 0, 0, k, _mtx, _mty);
    }

    void MapRequestDetail()
    {
        if (_detailPending) return;
        _detailPending = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _detailPending = false;
            MapUpdateDetail();
        }));
    }

    void MapReset()
    {
        _mz = 1;
        MapClamp();
        MapApplyTransform();
        MapRequestDetail();
        UpdateMapInfo();
    }

    void MapZoomAt(Point p, double factor)
    {
        double fit = MapFit;
        if (fit <= 0) return;
        double oldK = fit * _mz;
        double nz = Math.Clamp(_mz * factor, 1, 80);
        if (Math.Abs(nz - _mz) < 1e-9) return;

        double newK = fit * nz;
        double mx = (p.X - _mtx) / oldK, my = (p.Y - _mty) / oldK;   // точка карты под курсором
        _mz = nz;
        _mtx = p.X - mx * newK;
        _mty = p.Y - my * newK;

        MapClamp();
        MapApplyTransform();
        MapRequestDetail();
        UpdateMapInfo();
        _ = MaybeLoadDetailedLandAsync();
    }

    void MapFocus(double lat, double lon, double zoom)
    {
        double fit = MapFit;
        if (fit <= 0) return;
        _mz = Math.Clamp(zoom, 1, 80);
        double k = fit * _mz;
        _mtx = MapCanvas.ActualWidth / 2 - (lon + 180) * MapS * k;
        _mty = MapCanvas.ActualHeight / 2 - (90 - lat) * MapS * k;
        MapClamp();
        MapApplyTransform();
        MapRequestDetail();
        UpdateMapInfo();
        _ = MaybeLoadDetailedLandAsync();
    }

    Point MapToScreen(double lon, double lat)
    {
        double k = MapK;
        return new Point((lon + 180) * MapS * k + _mtx, (90 - lat) * MapS * k + _mty);
    }

    (double Lon, double Lat) ScreenToGeo(Point p)
    {
        double k = MapK;
        if (k <= 0) return (0, 0);
        return (((p.X - _mtx) / k) / MapS - 180, 90 - ((p.Y - _mty) / k) / MapS);
    }

    void AddMapLabel(string text, double x, double y, double size, double opacity,
        Brush? brush = null, double width = double.NaN, TextAlignment align = TextAlignment.Left, bool bold = false,
        string brushKey = "Muted")
    {
        if (_labelLayer == null) return;
        var tb = new TextBlock
        {
            Text = text,
            FontSize = size,
            Opacity = opacity,
            TextAlignment = align,
            FontWeight = bold ? FontWeights.Bold : FontWeights.SemiBold,
            IsHitTestVisible = false
        };
        if (!double.IsNaN(width)) tb.Width = width;
        if (brush != null) tb.Foreground = brush;
        else tb.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        Canvas.SetLeft(tb, x);
        Canvas.SetTop(tb, y);
        _labelLayer.Children.Add(tb);
    }

    /// <summary>Подписи полей и квадратов, линии квадратов, ваша станция — зависят от масштаба и видимой области.</summary>
    void MapUpdateDetail()
    {
        if (_labelLayer == null || _sqLinesPath == null || _ownDot == null) return;
        _labelLayer.Children.Clear();

        double k = MapK, w = MapCanvas.ActualWidth, h = MapCanvas.ActualHeight;
        if (k <= 0 || w <= 0 || h <= 0) return;

        double sqW = 2 * MapS * k, sqH = MapS * k;
        _sqLinesPath.Visibility = sqW >= 22 ? Visibility.Visible : Visibility.Collapsed;

        // названия стран (чем больше масштаб, тем больше стран помещается)
        if (_s.MapCountries && _countries != null)
        {
            int shown = 0;
            foreach (var c in _countries)
            {
                if (c.Name == "" || c.LabelSpanDeg <= 0) continue;
                double spanPx = c.LabelSpanDeg * MapS * k;
                double textW = c.Name.Length * 6.4 + 8;
                if (spanPx < textW) continue;
                var cp = MapToScreen(c.LabelLon, c.LabelLat);
                if (cp.X < -textW || cp.X > w + textW || cp.Y < -10 || cp.Y > h + 10) continue;
                AddMapLabel(c.Name, cp.X - textW / 2, cp.Y - 7, 11, 0.7, null, textW, TextAlignment.Center, false, "Ink");
                if (++shown >= 140) break;
            }
        }

        // поля AA–RR
        double fw = 20 * MapS * k, fh = 10 * MapS * k;
        if (fw >= 70)
        {
            for (int fx = 0; fx < 18; fx++)
            {
                for (int fy = 0; fy < 18; fy++)
                {
                    double x0 = fx * fw + _mtx, y0 = fy * fh + _mty;
                    if (x0 > w || y0 > h || x0 + fw < 0 || y0 + fh < 0) continue;
                    double lx = Math.Max(x0, 0) + 5, ly = Math.Max(y0, 0) + 3;
                    if (lx > x0 + fw - 28 || ly > y0 + fh - 18) continue;
                    AddMapLabel($"{(char)('A' + fx)}{(char)('A' + 17 - fy)}", lx, ly, 12, 0.6);
                }
            }
        }

        // квадраты (4 знака) — только видимые и только при достаточном увеличении
        if (sqW >= 54)
        {
            var tl = ScreenToGeo(new Point(0, 0));
            var br = ScreenToGeo(new Point(w, h));
            int ix0 = Math.Max(0, (int)Math.Floor((tl.Lon + 180) / 2));
            int ix1 = Math.Min(179, (int)Math.Floor((br.Lon + 180) / 2));
            int iy0 = Math.Max(0, (int)Math.Floor(br.Lat + 90));
            int iy1 = Math.Min(179, (int)Math.Floor(tl.Lat + 90));

            for (int ix = ix0; ix <= ix1; ix++)
            {
                for (int iy = iy0; iy <= iy1; iy++)
                {
                    var g4 = $"{(char)('A' + ix / 10)}{(char)('A' + iy / 10)}{ix % 10}{iy % 10}";
                    double x = ix * sqW + _mtx;
                    double y = (179 - iy) * sqH + _mty;
                    bool worked = _index.GridInfo.TryGetValue(g4, out var gi);
                    bool withCount = worked && sqH >= 44;
                    double ty = y + sqH / 2 - (withCount ? 17 : 9);

                    AddMapLabel(g4, x, ty, sqW >= 100 ? 14 : 11, worked ? 1.0 : 0.5,
                        worked ? Brushes.White : null, sqW, TextAlignment.Center, worked);
                    if (withCount)
                        AddMapLabel(gi.Count.ToString(), x, ty + 17, 11, 0.95, Brushes.White, sqW, TextAlignment.Center);
                }
            }
        }

        // ваша станция
        if (TryOwn(out var olat, out var olon))
        {
            var p = MapToScreen(olon, olat);
            Canvas.SetLeft(_ownDot, p.X - 6);
            Canvas.SetTop(_ownDot, p.Y - 6);
            _ownDot.Visibility = Visibility.Visible;
        }
        else
        {
            _ownDot.Visibility = Visibility.Collapsed;
        }
    }

    void MapUpdateCursor(Point p)
    {
        if (MapK <= 0) return;
        var (lon, lat) = ScreenToGeo(p);
        if (lon < -180 || lon > 180 || lat < -90 || lat > 90)
        {
            LblMapCursor.Text = "";
            LblMapHint.Visibility = Visibility.Visible;
            return;
        }

        var g6 = Geo.ToGrid(lat, lon);
        var country = _countries?.FirstOrDefault(c => c.Contains(lon, lat));
        string cname = country != null && country.Name != "" ? " · " + country.Name : "";
        string extra = _index.GridInfo.TryGetValue(g6[..4], out var gi)
            ? $" · QSO: {gi.Count}{(gi.Conf ? ", подтверждено" : "")}"
            : "";

        // города (QTH) из журнала для сработанного квадрата: от свежих связей к старым
        string cities = "";
        if (_index.ByGrid.TryGetValue(g6[..4], out var recs) && recs.Count > 0)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var parts = new List<string>();
            foreach (var rec in recs)
            {
                var q = rec.Qth.Trim();
                if (q == "" || !seen.Add(q)) continue;
                if (parts.Count < 4) parts.Add($"{q} ({rec.Call})");
            }
            int more = seen.Count - parts.Count;
            if (parts.Count > 0)
                cities = "📍 " + string.Join("; ", parts) + (more > 0 ? $" и ещё {more}" : "");
            else
                cities = "📍 " + string.Join(", ", recs.Select(x => x.Call).Distinct().Take(5)) + " (город в журнале не указан)";
        }

        // города по локатору из базы GeoNames (для любого квадрата, не только отработанного)
        string dbCities = "";
        if (_s.CityLookup && CityDb.Loaded)
        {
            var list = CityDb.InSquare(g6[..4], 4);
            if (list.Count > 0)
            {
                bool multi = list.Select(c => c.Country).Distinct().Count() > 1;
                dbCities = "🏙 " + string.Join(", ", list.Select(c => multi ? $"{c.Name} ({c.Country})" : c.Name));
            }
        }

        var line1 = $"{g6}   {Math.Abs(lat):0.00}°{(lat >= 0 ? "N" : "S")} {Math.Abs(lon):0.00}°{(lon >= 0 ? "E" : "W")}{cname}{extra}";
        var text = line1;
        if (dbCities != "") text += "\n" + dbCities;
        if (cities != "") text += "\n" + cities;
        LblMapCursor.Text = text;
        LblMapHint.Visibility = Visibility.Collapsed;
    }

    void MapHost_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        MapZoomAt(e.GetPosition(MapCanvas), e.Delta > 0 ? 1.3 : 1 / 1.3);
        e.Handled = true;
    }

    void MapHost_MouseDown(object sender, MouseButtonEventArgs e)
    {
        var p = e.GetPosition(MapCanvas);
        if (e.ClickCount == 2)
        {
            MapZoomAt(p, 2.0);
            return;
        }
        _mapPanning = true;
        _mapLast = p;
        MapHost.CaptureMouse();
        MapHost.Cursor = Cursors.SizeAll;
    }

    void MapHost_MouseUp(object sender, MouseButtonEventArgs e)
    {
        _mapPanning = false;
        MapHost.ReleaseMouseCapture();
        MapHost.Cursor = null;
    }

    void MapHost_MouseMove(object sender, MouseEventArgs e)
    {
        var p = e.GetPosition(MapCanvas);
        if (_mapPanning && e.LeftButton == MouseButtonState.Pressed)
        {
            _mtx += p.X - _mapLast.X;
            _mty += p.Y - _mapLast.Y;
            _mapLast = p;
            MapClamp();
            MapApplyTransform();
            MapRequestDetail();
        }
        MapUpdateCursor(p);
    }

    void MapHost_MouseLeave(object sender, MouseEventArgs e)
    {
        if (_mapPanning) return;
        LblMapCursor.Text = "";
        LblMapHint.Visibility = Visibility.Visible;
    }

    void MapHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!_mapBuilt)
        {
            if (ReferenceEquals(MainTabs.SelectedItem, TabMap)) RenderMap();
            return;
        }
        if (_mz <= 1.0001)
        {
            MapReset();
        }
        else
        {
            MapClamp();
            MapApplyTransform();
            MapRequestDetail();
        }
    }

    void BtnMapIn_Click(object sender, RoutedEventArgs e) =>
        MapZoomAt(new Point(MapCanvas.ActualWidth / 2, MapCanvas.ActualHeight / 2), 1.6);

    void BtnMapOut_Click(object sender, RoutedEventArgs e) =>
        MapZoomAt(new Point(MapCanvas.ActualWidth / 2, MapCanvas.ActualHeight / 2), 1 / 1.6);

    void BtnMapFit_Click(object sender, RoutedEventArgs e) => MapReset();

    void BtnMapHome_Click(object sender, RoutedEventArgs e)
    {
        if (TryOwn(out var lat, out var lon)) MapFocus(lat, lon, 8);
        else LblMapStatus.Text = "Укажите свой локатор в Настройках → Сервис (или загрузите станции).";
    }

    async Task SyncLogAsync(bool full, bool manual)
    {
        if (_s.Standalone)
        {
            // автономный режим: «обновить» просто перечитывает файл журнала
            if (manual)
            {
                OpenLocalLog();
                SetStatus($"Журнал перечитан: QSO — {_cache.Items.Count}");
            }
            return;
        }
        if (_syncBusy) return;
        if (!Configured) return;

        _syncBusy = true;
        BtnSync.IsEnabled = BtnFullSync.IsEnabled = false;
        var url = _s.Url;
        var stationId = _s.StationProfileId;
        try
        {
            LblLogInfo.Text = full ? "Загрузка всего журнала..." : "Обновление...";
            var baseCache = full ? LogCache.Create() : _cache;

            var r = await _wl.FetchContactsAsync(stationId, baseCache.LastId);
            if (stationId != _s.StationProfileId || url != _s.Url) return; // пока грузили, сменили станцию/сервер

            if (!r.Ok)
            {
                SetStatus("Журнал Wavelog не обновлён: " + r.Message);
                AppLog.Write("Журнал не обновлён: " + r.Message);
                return;
            }

            var merged = await Task.Run(() =>
            {
                var recs = r.Adif == ""
                    ? new List<QsoRecord>()
                    : AdifParser.Parse(r.Adif).Select(AdifParser.ToRecord).ToList();
                var items = baseCache.Items.Concat(recs)
                    .OrderByDescending(x => x.Utc, StringComparer.Ordinal).ToList();
                return (Items: items, Added: recs.Count);
            });

            baseCache.Items = merged.Items;
            if (r.LastId > baseCache.LastId) baseCache.LastId = r.LastId;
            _cache = baseCache;
            var snapshot = _cache;
            await Task.Run(() => snapshot.Save(url, stationId));
            BindLog();

            if (merged.Added > 0) SetStatus($"Журнал Wavelog: загружено новых QSO — {merged.Added}");
            else if (manual) SetStatus("Журнал Wavelog: новых QSO нет");
        }
        finally
        {
            _syncBusy = false;
            BtnSync.IsEnabled = BtnFullSync.IsEnabled = true;
            UpdateLogInfo();
        }
    }

    void GridLog_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (GridLog.SelectedItem is not QsoRecord r) return;
        TxtCall.Text = r.Call.ToUpperInvariant();
        if (r.Name != "") TxtName.Text = r.Name;
        if (r.Qth != "") TxtQth.Text = r.Qth;
        if (r.Grid != "") TxtGrid.Text = r.Grid;
        TxtCall.Focus();
    }

    async void GridLog_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete && Keyboard.Modifiers == ModifierKeys.None)
        {
            e.Handled = true;
            await DeleteSelectedAsync();
        }
    }
}
