using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using ACadSharp;
using AnCad.Controls;
using AnCad.Geo;
using AnCad.Model;
using AnCad.Services;
using CadDocument = AnCad.Model.CadDocument;
using Color = System.Windows.Media.Color;

namespace AnCad.Mcp;

/// <summary>
/// Cầu nối HTTP JSON-RPC cục bộ (127.0.0.1:48912) bên trong AnCAD để máy chủ MCP (AnCadMcp.exe)
/// giúp Claude, Codex (ChatGPT), Antigravity (Gemini) thao tác trực tiếp trên bản vẽ đang mở.
/// </summary>
public sealed class LocalBridgeServer : IDisposable
{
    public const int DefaultPort = 48912;
    HttpListener _listener;
    CancellationTokenSource _cts;
    readonly Dispatcher _dispatcher;
    readonly Func<CadDocument> _getDoc;
    readonly Func<CadCanvas> _getCanvas;
    readonly Action<string> _log;
    readonly Action<string> _openFile;

    public bool IsRunning => _listener?.IsListening == true;
    public int Port { get; }

    public LocalBridgeServer(Dispatcher dispatcher, Func<CadDocument> getDoc, Func<CadCanvas> getCanvas, Action<string> log, Action<string> openFile, int port = DefaultPort)
    {
        _dispatcher = dispatcher;
        _getDoc = getDoc;
        _getCanvas = getCanvas;
        _log = log;
        _openFile = openFile;
        Port = port;
    }

    public bool Start()
    {
        if (IsRunning) return true;
        try
        {
            _listener = new HttpListener();
            _listener.Prefixes.Add($"http://127.0.0.1:{Port}/");
            _listener.Start();
            _cts = new CancellationTokenSource();
            _ = Task.Run(() => ListenLoop(_cts.Token));
            return true;
        }
        catch (Exception ex)
        {
            _log?.Invoke($"[MCP Bridge] Không thể khởi động cổng {Port}: {ex.Message}");
            return false;
        }
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _listener?.Stop(); _listener?.Close(); } catch { }
        _listener = null;
    }

    public void Dispose() => Stop();

    async Task ListenLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener?.IsListening == true)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener.GetContextAsync(); }
            catch { break; }
            _ = Task.Run(() => Handle(ctx), ct);
        }
    }

    async Task Handle(HttpListenerContext ctx)
    {
        ctx.Response.ContentType = "application/json; charset=utf-8";
        try
        {
            using var reader = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
            string body = await reader.ReadToEndAsync();
            using var jdoc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
            var root = jdoc.RootElement;
            string tool = root.TryGetProperty("tool", out var tp) ? tp.GetString() ?? "" : "";
            JsonElement args = root.TryGetProperty("args", out var ap) ? ap : default;

            object result = await _dispatcher.InvokeAsync(() => ExecuteTool(tool, args));
            string json = JsonSerializer.Serialize(new { ok = true, result });
            byte[] buf = Encoding.UTF8.GetBytes(json);
            ctx.Response.StatusCode = 200;
            await ctx.Response.OutputStream.WriteAsync(buf);
        }
        catch (Exception ex)
        {
            string json = JsonSerializer.Serialize(new { ok = false, error = ex.Message });
            byte[] buf = Encoding.UTF8.GetBytes(json);
            ctx.Response.StatusCode = 500;
            await ctx.Response.OutputStream.WriteAsync(buf);
        }
        finally
        {
            try { ctx.Response.OutputStream.Close(); } catch { }
        }
    }

    static double Dbl(JsonElement el, string name, double def = 0) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number ? p.GetDouble() : def;

    static string Str(JsonElement el, string name, string def = "") =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? def : def;

    static bool Bool(JsonElement el, string name, bool def = false) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out var p) && (p.ValueKind == JsonValueKind.True || p.ValueKind == JsonValueKind.False) ? p.GetBoolean() : def;

    static Color? ParseHex(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return null;
        try { return (Color)ColorConverter.ConvertFromString(hex); } catch { return null; }
    }

    public object ExecuteTool(string tool, JsonElement args)
    {
        var doc = _getDoc();
        var canvas = _getCanvas();

        switch (tool)
        {
            case "get_status":
                return new
                {
                    product = "AnCAD",
                    version = "1.3.0",
                    document = doc.Name,
                    filePath = doc.FilePath ?? "",
                    format = doc.OriginalIsDwg ? "DWG" : "DXF",
                    cadVersion = CadFileService.VersionLabel(doc.OriginalVersion),
                    entityCount = doc.Entities.Count,
                    layerCount = doc.Layers.Count,
                    currentLayer = doc.CurrentLayer?.Name ?? "0",
                    crs = doc.Crs.ToString(),
                    pluginsCount = PluginUpdateService.LoadTools().Count
                };

            case "list_layers":
                return doc.Layers.Select(l => new { l.Name, color = l.Color.ToString(), l.Visible, l.Frozen, l.Locked }).ToList();

            case "create_layer":
            {
                string name = Str(args, "name", "AI_LAYER");
                var col = ParseHex(Str(args, "color", "#56D4DD")) ?? Colors.Cyan;
                doc.BeginChange();
                var l = doc.EnsureLayer(name, col);
                l.Color = col;
                if (Bool(args, "setCurrent", true)) doc.CurrentLayer = l;
                doc.EndChange();
                return new { created = l.Name };
            }

            case "list_entities":
            {
                string layerFilter = Str(args, "layer", "");
                int limit = (int)Dbl(args, "limit", 100);
                var q = doc.Entities.AsEnumerable();
                if (!string.IsNullOrEmpty(layerFilter))
                    q = q.Where(e => string.Equals(e.Layer, layerFilter, StringComparison.OrdinalIgnoreCase));
                return q.Take(Math.Clamp(limit, 1, 500)).Select((e, i) => new
                {
                    index = i,
                    type = e.TypeName,
                    layer = e.Layer,
                    bounds = new { x = e.Bounds.X, y = e.Bounds.Y, w = e.Bounds.Width, h = e.Bounds.Height },
                    text = (e as TextEnt)?.Text
                }).ToList();
            }

            case "draw_line":
            {
                var p1 = new Point(Dbl(args, "x1"), Dbl(args, "y1"));
                var p2 = new Point(Dbl(args, "x2"), Dbl(args, "y2"));
                string layer = Str(args, "layer", doc.CurrentLayer.Name);
                doc.BeginChange();
                doc.EnsureLayer(layer);
                doc.Entities.Add(new LineEnt(p1, p2) { Layer = layer, Color = ParseHex(Str(args, "color")) });
                doc.EndChange();
                return new { added = "Line", p1 = new { p1.X, p1.Y }, p2 = new { p2.X, p2.Y }, layer };
            }

            case "draw_polyline":
            {
                var pts = new List<Point>();
                if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty("points", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var pt in arr.EnumerateArray())
                        pts.Add(new Point(Dbl(pt, "x"), Dbl(pt, "y")));
                }
                if (pts.Count < 2) throw new ArgumentException("Cần ít nhất 2 điểm trong mảng points.");
                bool closed = Bool(args, "closed", false);
                string layer = Str(args, "layer", doc.CurrentLayer.Name);
                doc.BeginChange();
                doc.EnsureLayer(layer);
                doc.Entities.Add(new PolylineEnt(pts, closed) { Layer = layer, Color = ParseHex(Str(args, "color")) });
                doc.EndChange();
                return new { added = "Polyline", vertices = pts.Count, closed, layer };
            }

            case "draw_circle":
            {
                var ctr = new Point(Dbl(args, "x"), Dbl(args, "y"));
                double r = Dbl(args, "radius", 5);
                string layer = Str(args, "layer", doc.CurrentLayer.Name);
                doc.BeginChange();
                doc.EnsureLayer(layer);
                doc.Entities.Add(new CircleEnt(ctr, r) { Layer = layer, Color = ParseHex(Str(args, "color")) });
                doc.EndChange();
                return new { added = "Circle", x = ctr.X, y = ctr.Y, radius = r, layer };
            }

            case "draw_text":
            {
                var pos = new Point(Dbl(args, "x"), Dbl(args, "y"));
                string text = Str(args, "text", "");
                double h = Dbl(args, "height", doc.TextHeight);
                double rot = Dbl(args, "rotation", 0);
                string font = Str(args, "font", "Arial");
                string layer = Str(args, "layer", doc.CurrentLayer.Name);
                doc.BeginChange();
                doc.EnsureLayer(layer);
                doc.Entities.Add(new TextEnt(pos, text, h, rot) { Layer = layer, FontName = font, Color = ParseHex(Str(args, "color")) });
                doc.EndChange();
                return new { added = "Text", text, x = pos.X, y = pos.Y, height = h, layer };
            }

            case "insert_benchmark":
            {
                var p = new Point(Dbl(args, "y_east"), Dbl(args, "x_north"));
                string name = Str(args, "name", "M1");
                double sz = Dbl(args, "size", 2.5);
                doc.BeginChange();
                var layer = doc.EnsureLayer("MOC_TRAC_DIA", Color.FromRgb(0xFF, 0xD2, 0x3F));
                var tri = new List<Point> { Geo2.Polar(p, sz, 90), Geo2.Polar(p, sz, 210), Geo2.Polar(p, sz, 330) };
                doc.Entities.Add(new PolylineEnt(tri, true) { Layer = layer.Name });
                doc.Entities.Add(new CircleEnt(p, sz * 0.22) { Layer = layer.Name });
                doc.Entities.Add(new PointEnt(p) { Layer = layer.Name });
                doc.Entities.Add(new TextEnt(new Point(p.X + sz * 1.2, p.Y + sz * 0.4), name, sz * 0.8) { Layer = layer.Name });
                doc.EndChange();
                return new { added = "Benchmark", name, x_north = p.Y, y_east = p.X };
            }

            case "zoom_extents":
                canvas.ZoomExtents();
                return new { zoomed = true };

            case "run_command":
            {
                string cmd = Str(args, "command");
                if (cmd.Equals("ZE", StringComparison.OrdinalIgnoreCase)) canvas.ZoomExtents();
                else canvas.SubmitInput(cmd);
                return new { executed = cmd };
            }

            case "convert_coordinate":
            {
                string provName = Str(args, "province", "Hà Nội");
                var prov = Provinces.Find(provName) ?? Provinces.Find("Hà Nội");
                double k0 = Dbl(args, "k0", 0.9999);
                double cm = Math.Abs(k0 - 0.9996) < 1e-5 ? Geodesy.Zone6Cm(prov.CentralMeridian) : prov.CentralMeridian;
                var vn = CrsDef.Vn2000(cm, k0, prov.Name);
                string dir = Str(args, "direction", "vn2000_to_wgs84");
                if (dir == "wgs84_to_vn2000")
                {
                    double lat = Dbl(args, "lat"), lon = Dbl(args, "lon");
                    var (e, n) = Geodesy.FromWgs84(vn, lat, lon);
                    return new { province = prov.Name, x_north = n, y_east = e, lat, lon };
                }
                else
                {
                    double xN = Dbl(args, "x_north"), yE = Dbl(args, "y_east");
                    var (lat, lon) = Geodesy.ToWgs84(vn, yE, xN);
                    return new { province = prov.Name, x_north = xN, y_east = yE, lat, lon, lat_dms = Geodesy.FormatDMS(lat), lon_dms = Geodesy.FormatDMS(lon) };
                }
            }

            case "open_file":
            {
                string path = Str(args, "path");
                if (!File.Exists(path)) throw new FileNotFoundException("Không tìm thấy tệp.", path);
                _openFile?.Invoke(path);
                return new { opening = path };
            }

            case "save_file":
            {
                string path = Str(args, "path");
                if (string.IsNullOrWhiteSpace(path)) path = doc.FilePath;
                if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Vui lòng truyền đường dẫn path.");
                string verStr = Str(args, "version", "");
                ACadVersion? ver = Enum.TryParse<ACadVersion>(verStr, true, out var v) ? v : null;
                CadFileService.Save(doc, path, ver);
                return new { saved = path, version = CadFileService.VersionLabel(doc.OriginalVersion) };
            }

            case "export_kml":
            {
                string path = Str(args, "path");
                if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Vui lòng truyền đường dẫn path (.kml/.kmz/.gpx).");
                string ext = Path.GetExtension(path).ToLowerInvariant();
                var fmt = ext == ".kmz" ? ExportFormat.KMZ : (ext == ".gpx" ? ExportFormat.GPX : ExportFormat.KML);
                var files = KmlService.Export(doc, path, new KmlExportOptions { SourceCrs = doc.Crs, Format = fmt });
                return new { exported = files };
            }

            case "add_custom_tool":
            {
                var def = new CustomToolDef
                {
                    Name = Str(args, "name", "AI_Tool"),
                    Description = Str(args, "description", "Công cụ bổ sung bởi AI"),
                    Author = Str(args, "author", "AI (MCP)"),
                };
                if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty("steps", out var st) && st.ValueKind == JsonValueKind.Array)
                {
                    def.Steps = JsonSerializer.Deserialize<List<CustomToolStep>>(st.GetRawText(),
                        new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? new();
                }
                string saved = PluginUpdateService.SaveTool(def);
                _log?.Invoke($"[AI Plugin] Đã bổ sung công cụ mới: {def.Name} ({saved})");
                return new { saved, name = def.Name, steps = def.Steps.Count };
            }

            case "run_custom_tool":
            {
                string name = Str(args, "name");
                var found = PluginUpdateService.LoadTools().FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase))
                            ?? throw new FileNotFoundException($"Không tìm thấy plugin '{name}'.");
                int ran = 0;
                foreach (var s in found.Steps)
                {
                    string raw = JsonSerializer.Serialize(s.Params);
                    using var jd = JsonDocument.Parse(raw);
                    ExecuteTool(s.Action, jd.RootElement);
                    ran++;
                }
                canvas.ZoomExtents();
                return new { ran, tool = found.Name };
            }

            case "build_update_zip":
            {
                string outPath = Str(args, "outputPath", "");
                string changelog = Str(args, "changelog", "");
                string edition = Str(args, "targetEdition", "both");
                if (string.Equals(edition, "both", StringComparison.OrdinalIgnoreCase))
                {
                    string stdZip = PluginUpdateService.CreateUpdateZip(null, changelog, "standard");
                    string mcpZip = PluginUpdateService.CreateUpdateZip(null, changelog, "ai_mcp");
                    _log?.Invoke($"[AI Update] Đã xuất 2 gói cập nhật:\n  • Bản không MCP: {stdZip}\n  • Bản có MCP: {mcpZip}");
                    return new { standardZip = stdZip, mcpZip };
                }
                string zipPath = PluginUpdateService.CreateUpdateZip(string.IsNullOrWhiteSpace(outPath) ? null : outPath, changelog, edition);
                _log?.Invoke($"[AI Update] Đã xuất gói cập nhật ({edition}): {zipPath}");
                return new { zipPath, edition };
            }

            default:
                throw new InvalidOperationException($"Không hỗ trợ công cụ MCP: '{tool}'.");
        }
    }
}
