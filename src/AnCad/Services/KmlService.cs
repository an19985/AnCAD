using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Xml.Linq;
using AnCad.Geo;
using AnCad.Model;

namespace AnCad.Services;

public enum ExportFormat { KMZ, KML, GPX }

public sealed class KmlExportOptions
{
    public CrsDef SourceCrs { get; set; } = CrsDef.Vn2000(106.0, 0.9999, "Quảng Bình");
    public ExportFormat Format { get; set; } = ExportFormat.KML;
    public bool ConvertTextToPolyline { get; set; }
    public bool FillHatch { get; set; } = true;
    public int HatchOpacityPercent { get; set; } = 50;
    /// <summary>clampToGround | relativeToGround | absolute</summary>
    public string AltitudeMode { get; set; } = "clampToGround";
    public bool SplitKml { get; set; }
    public double SplitMaxMb { get; set; } = 4.9;
    public bool JoinLines { get; set; }
}

public static class KmlService
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    static string KmlColor(Color c, byte alpha = 255) =>
        $"{alpha:x2}{c.B:x2}{c.G:x2}{c.R:x2}";

    static Color? ParseKmlColor(string abgr)
    {
        if (string.IsNullOrWhiteSpace(abgr) || abgr.Length < 8) return null;
        try
        {
            byte b = Convert.ToByte(abgr.Substring(2, 2), 16);
            byte g = Convert.ToByte(abgr.Substring(4, 2), 16);
            byte r = Convert.ToByte(abgr.Substring(6, 2), 16);
            return Color.FromRgb(r, g, b);
        }
        catch { return null; }
    }

    static string CoordStr(CrsDef crs, Point p)
    {
        var (lat, lon) = Geodesy.ToWgs84(crs, p.X, p.Y);
        return $"{lon.ToString("0.00000000", Inv)},{lat.ToString("0.00000000", Inv)},0";
    }

    /// <summary>Xuất bản vẽ sang KML, KMZ hoặc GPX. Trả về danh sách các file đã tạo.</summary>
    public static List<string> Export(CadDocument doc, string outputPath, KmlExportOptions opt)
    {
        var entities = doc.Entities.Where(doc.IsVisible).ToList();
        if (opt.JoinLines)
        {
            var lineLikes = entities.Where(e => e is LineEnt || e is PolylineEnt).ToList();
            var others = entities.Where(e => e is not LineEnt && e is not PolylineEnt).ToList();
            entities = JoinTool.Join(lineLikes, 1e-3).Concat(others).ToList();
        }

        if (opt.Format == ExportFormat.GPX)
        {
            ExportGpx(doc, entities, outputPath, opt);
            return new List<string> { outputPath };
        }

        // Xây dựng các Placemark theo từng Layer
        var byLayer = entities.GroupBy(e => e.Layer).ToList();
        byte fillAlpha = (byte)Math.Clamp(Math.Round(opt.HatchOpacityPercent * 2.55), 0, 255);
        long maxBytes = opt.SplitKml && opt.Format == ExportFormat.KML && opt.SplitMaxMb > 0.1
            ? (long)(opt.SplitMaxMb * 1024 * 1024 * 0.92)
            : long.MaxValue;

        var parts = new List<StringBuilder>();
        StringBuilder cur = StartKmlDoc(doc.Name);
        parts.Add(cur);

        foreach (var grp in byLayer)
        {
            var sbLayer = new StringBuilder();
            sbLayer.AppendLine($"  <Folder><name>{Escape(grp.Key)}</name>");
            int countInFolder = 0;

            foreach (var e in grp)
            {
                var col = doc.ColorOf(e);
                string pm = BuildPlacemark(e, col, opt, fillAlpha);
                if (string.IsNullOrEmpty(pm)) continue;

                if (cur.Length + sbLayer.Length + pm.Length > maxBytes && (cur.Length > 300 || countInFolder > 0))
                {
                    if (countInFolder > 0)
                    {
                        sbLayer.AppendLine("  </Folder>");
                        cur.Append(sbLayer);
                    }
                    cur.AppendLine("</Document></kml>");
                    cur = StartKmlDoc(doc.Name + $" (Phần {parts.Count + 1})");
                    parts.Add(cur);
                    sbLayer.Clear();
                    sbLayer.AppendLine($"  <Folder><name>{Escape(grp.Key)}</name>");
                    countInFolder = 0;
                }
                sbLayer.Append(pm);
                countInFolder++;
            }

            if (countInFolder > 0)
            {
                sbLayer.AppendLine("  </Folder>");
                cur.Append(sbLayer);
            }
        }
        cur.AppendLine("</Document></kml>");

        var files = new List<string>();
        if (opt.Format == ExportFormat.KMZ)
        {
            if (File.Exists(outputPath)) File.Delete(outputPath);
            using var zip = ZipFile.Open(outputPath, ZipArchiveMode.Create);
            var entry = zip.CreateEntry("doc.kml", CompressionLevel.Optimal);
            using var w = new StreamWriter(entry.Open(), Encoding.UTF8);
            w.Write(parts[0].ToString());
            files.Add(outputPath);
        }
        else if (parts.Count == 1)
        {
            File.WriteAllText(outputPath, parts[0].ToString(), Encoding.UTF8);
            files.Add(outputPath);
        }
        else
        {
            string dir = Path.GetDirectoryName(outputPath) ?? "";
            string stem = Path.GetFileNameWithoutExtension(outputPath);
            string ext = Path.GetExtension(outputPath);
            for (int i = 0; i < parts.Count; i++)
            {
                string p = Path.Combine(dir, $"{stem}_part{i + 1}{ext}");
                File.WriteAllText(p, parts[i].ToString(), Encoding.UTF8);
                files.Add(p);
            }
        }
        return files;
    }

    static StringBuilder StartKmlDoc(string name)
    {
        var sb = new StringBuilder();
        sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        sb.AppendLine("<kml xmlns=\"http://www.opengis.net/kml/2.2\">");
        sb.AppendLine($"<Document><name>{Escape(name)}</name>");
        return sb;
    }

    static string BuildPlacemark(Entity e, Color col, KmlExportOptions opt, byte fillAlpha)
    {
        var sb = new StringBuilder();
        string lCol = KmlColor(col, 255);
        string alt = opt.AltitudeMode;

        if (e is PointEnt pt)
        {
            sb.AppendLine("    <Placemark>");
            sb.AppendLine($"      <Style><IconStyle><color>{lCol}</color><scale>0.6</scale></IconStyle></Style>");
            sb.AppendLine($"      <Point><altitudeMode>{alt}</altitudeMode><coordinates>{CoordStr(opt.SourceCrs, pt.Position)}</coordinates></Point>");
            sb.AppendLine("    </Placemark>");
            return sb.ToString();
        }

        if (e is TextEnt tx)
        {
            if (opt.ConvertTextToPolyline)
            {
                var outlines = tx.ToOutlines();
                if (outlines.Count == 0) return "";
                sb.AppendLine($"    <Placemark><name>{Escape(tx.Text)}</name>");
                sb.AppendLine($"      <Style><LineStyle><color>{lCol}</color><width>1.2</width></LineStyle></Style>");
                sb.AppendLine("      <MultiGeometry>");
                foreach (var loop in outlines)
                {
                    sb.Append($"        <LineString><altitudeMode>{alt}</altitudeMode><coordinates>");
                    sb.Append(string.Join(" ", loop.Select(p => CoordStr(opt.SourceCrs, p))));
                    sb.AppendLine("</coordinates></LineString>");
                }
                sb.AppendLine("      </MultiGeometry></Placemark>");
                return sb.ToString();
            }
            sb.AppendLine($"    <Placemark><name>{Escape(tx.Text)}</name>");
            sb.AppendLine($"      <Style><IconStyle><scale>0</scale></IconStyle><LabelStyle><color>{lCol}</color><scale>0.85</scale></LabelStyle></Style>");
            sb.AppendLine($"      <Point><altitudeMode>{alt}</altitudeMode><coordinates>{CoordStr(opt.SourceCrs, tx.Position)}</coordinates></Point>");
            sb.AppendLine("    </Placemark>");
            return sb.ToString();
        }

        if (e is HatchEnt h)
        {
            if (!opt.FillHatch) return "";
            string fCol = KmlColor(col, fillAlpha);
            sb.AppendLine("    <Placemark>");
            sb.AppendLine($"      <Style><LineStyle><color>{lCol}</color><width>1</width></LineStyle><PolyStyle><color>{fCol}</color></PolyStyle></Style>");
            sb.AppendLine("      <MultiGeometry>");
            foreach (var l in h.Loops.Where(x => x.Count >= 3))
            {
                var ring = l.Append(l[0]);
                sb.Append($"        <Polygon><altitudeMode>{alt}</altitudeMode><outerBoundaryIs><LinearRing><coordinates>");
                sb.Append(string.Join(" ", ring.Select(p => CoordStr(opt.SourceCrs, p))));
                sb.AppendLine("</coordinates></LinearRing></outerBoundaryIs></Polygon>");
            }
            sb.AppendLine("      </MultiGeometry></Placemark>");
            return sb.ToString();
        }

        foreach (var (pts, closed) in e.Tessellate())
        {
            if (pts.Count < 2) continue;
            var list = closed ? pts.Append(pts[0]).ToList() : pts;
            sb.AppendLine("    <Placemark>");
            sb.AppendLine($"      <Style><LineStyle><color>{lCol}</color><width>1.5</width></LineStyle></Style>");
            sb.Append($"      <LineString><tessellate>1</tessellate><altitudeMode>{alt}</altitudeMode><coordinates>");
            sb.Append(string.Join(" ", list.Select(p => CoordStr(opt.SourceCrs, p))));
            sb.AppendLine("</coordinates></LineString>");
            sb.AppendLine("    </Placemark>");
        }
        return sb.ToString();
    }

    static void ExportGpx(CadDocument doc, List<Entity> entities, string path, KmlExportOptions opt)
    {
        var sb = new StringBuilder();
        sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        sb.AppendLine("<gpx version=\"1.1\" creator=\"AnCAD\" xmlns=\"http://www.topografix.com/GPX/1/1\">");
        int trk = 1;
        foreach (var e in entities)
        {
            if (e is PointEnt pt)
            {
                var (lat, lon) = Geodesy.ToWgs84(opt.SourceCrs, pt.Position.X, pt.Position.Y);
                sb.AppendLine($"  <wpt lat=\"{lat.ToString("0.00000000", Inv)}\" lon=\"{lon.ToString("0.00000000", Inv)}\"><name>{Escape(e.Layer)}</name></wpt>");
            }
            else if (e is TextEnt tx)
            {
                var (lat, lon) = Geodesy.ToWgs84(opt.SourceCrs, tx.Position.X, tx.Position.Y);
                sb.AppendLine($"  <wpt lat=\"{lat.ToString("0.00000000", Inv)}\" lon=\"{lon.ToString("0.00000000", Inv)}\"><name>{Escape(tx.Text)}</name></wpt>");
            }
            else
            {
                foreach (var (pts, closed) in e.Tessellate())
                {
                    if (pts.Count < 2) continue;
                    var list = closed ? pts.Append(pts[0]) : pts;
                    sb.AppendLine($"  <trk><name>{Escape(e.Layer)}_{trk++}</name><trkseg>");
                    foreach (var p in list)
                    {
                        var (lat, lon) = Geodesy.ToWgs84(opt.SourceCrs, p.X, p.Y);
                        sb.AppendLine($"    <trkpt lat=\"{lat.ToString("0.00000000", Inv)}\" lon=\"{lon.ToString("0.00000000", Inv)}\" />");
                    }
                    sb.AppendLine("  </trkseg></trk>");
                }
            }
        }
        sb.AppendLine("</gpx>");
        File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
    }

    static string Escape(string s) =>
        (s ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");

    // =========================================================================
    // Nhập KML / KMZ / GPX vào bản vẽ theo hệ tọa độ đích
    // =========================================================================
    public static int ImportIntoDocument(string path, CadDocument doc, CrsDef targetCrs, double textHeight = 5.0, bool importHatch = false)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        XDocument xdoc;
        if (ext == ".kmz")
        {
            using var zip = ZipFile.OpenRead(path);
            var entry = zip.Entries.FirstOrDefault(e => e.FullName.EndsWith(".kml", StringComparison.OrdinalIgnoreCase))
                        ?? throw new InvalidDataException("Không tìm thấy tệp .kml bên trong tệp KMZ.");
            using var s = entry.Open();
            xdoc = XDocument.Load(s);
        }
        else
        {
            xdoc = XDocument.Load(path);
        }

        doc.Crs = targetCrs.Clone();
        int count = 0;

        if (ext == ".gpx")
        {
            var layer = doc.EnsureLayer("GPX_IMPORT", Color.FromRgb(0x4E, 0xC9, 0xB0));
            foreach (var wpt in xdoc.Descendants().Where(x => x.Name.LocalName == "wpt"))
            {
                if (double.TryParse(wpt.Attribute("lat")?.Value, NumberStyles.Float, Inv, out var lat) &&
                    double.TryParse(wpt.Attribute("lon")?.Value, NumberStyles.Float, Inv, out var lon))
                {
                    var (e, n) = Geodesy.FromWgs84(targetCrs, lat, lon);
                    var p = new Point(e, n);
                    doc.Entities.Add(new PointEnt(p) { Layer = layer.Name });
                    var name = wpt.Elements().FirstOrDefault(x => x.Name.LocalName == "name")?.Value;
                    if (!string.IsNullOrWhiteSpace(name))
                        doc.Entities.Add(new TextEnt(p, name, textHeight) { Layer = layer.Name });
                    count++;
                }
            }
            foreach (var seg in xdoc.Descendants().Where(x => x.Name.LocalName == "trkseg" || x.Name.LocalName == "rte"))
            {
                var pts = new List<Point>();
                foreach (var pt in seg.Elements().Where(x => x.Name.LocalName == "trkpt" || x.Name.LocalName == "rtept"))
                {
                    if (double.TryParse(pt.Attribute("lat")?.Value, NumberStyles.Float, Inv, out var lat) &&
                        double.TryParse(pt.Attribute("lon")?.Value, NumberStyles.Float, Inv, out var lon))
                    {
                        var (e, n) = Geodesy.FromWgs84(targetCrs, lat, lon);
                        pts.Add(new Point(e, n));
                    }
                }
                if (pts.Count >= 2)
                {
                    doc.Entities.Add(new PolylineEnt(pts, false) { Layer = layer.Name });
                    count++;
                }
            }
            return count;
        }

        // KML / KMZ
        var styles = new Dictionary<string, Color>();
        foreach (var st in xdoc.Descendants().Where(x => x.Name.LocalName == "Style"))
        {
            var id = st.Attribute("id")?.Value;
            if (string.IsNullOrEmpty(id)) continue;
            var colEl = st.Descendants().FirstOrDefault(x => x.Name.LocalName == "LineStyle")?.Elements().FirstOrDefault(x => x.Name.LocalName == "color")
                     ?? st.Descendants().FirstOrDefault(x => x.Name.LocalName == "PolyStyle")?.Elements().FirstOrDefault(x => x.Name.LocalName == "color");
            var c = ParseKmlColor(colEl?.Value);
            if (c.HasValue) styles["#" + id] = c.Value;
        }

        void Walk(XElement node, string folderName)
        {
            foreach (var el in node.Elements())
            {
                string ln = el.Name.LocalName;
                if (ln == "Document" || ln == "Folder")
                {
                    var fn = el.Elements().FirstOrDefault(x => x.Name.LocalName == "name")?.Value;
                    Walk(el, string.IsNullOrWhiteSpace(fn) ? folderName : fn.Trim());
                }
                else if (ln == "Placemark")
                {
                    var pmName = el.Elements().FirstOrDefault(x => x.Name.LocalName == "name")?.Value?.Trim();
                    string layerName = string.IsNullOrWhiteSpace(folderName) ? "KML_IMPORT" : SanitizeLayer(folderName);
                    doc.EnsureLayer(layerName, Color.FromRgb(0x56, 0xB6, 0xC2));

                    Color? pmCol = null;
                    var styleUrl = el.Elements().FirstOrDefault(x => x.Name.LocalName == "styleUrl")?.Value?.Trim();
                    if (styleUrl != null && styles.TryGetValue(styleUrl, out var sc)) pmCol = sc;
                    var inlineCol = el.Descendants().FirstOrDefault(x => x.Name.LocalName == "LineStyle")?.Elements().FirstOrDefault(x => x.Name.LocalName == "color")?.Value;
                    if (inlineCol != null) pmCol = ParseKmlColor(inlineCol) ?? pmCol;

                    foreach (var ptEl in el.Descendants().Where(x => x.Name.LocalName == "Point"))
                    {
                        var pts = ParseCoords(ptEl, targetCrs);
                        if (pts.Count > 0)
                        {
                            doc.Entities.Add(new PointEnt(pts[0]) { Layer = layerName, Color = pmCol });
                            if (!string.IsNullOrWhiteSpace(pmName))
                                doc.Entities.Add(new TextEnt(pts[0], pmName, textHeight) { Layer = layerName, Color = pmCol });
                            count++;
                        }
                    }
                    foreach (var lsEl in el.Descendants().Where(x => x.Name.LocalName == "LineString"))
                    {
                        var pts = ParseCoords(lsEl, targetCrs);
                        if (pts.Count >= 2)
                        {
                            doc.Entities.Add(new PolylineEnt(pts, false) { Layer = layerName, Color = pmCol });
                            count++;
                        }
                    }
                    foreach (var polyEl in el.Descendants().Where(x => x.Name.LocalName == "Polygon"))
                    {
                        var outer = polyEl.Descendants().FirstOrDefault(x => x.Name.LocalName == "outerBoundaryIs");
                        if (outer == null) continue;
                        var pts = ParseCoords(outer, targetCrs);
                        if (pts.Count >= 3)
                        {
                            if ((pts[0] - pts[^1]).Length < 1e-6) pts.RemoveAt(pts.Count - 1);
                            if (pts.Count >= 3)
                            {
                                doc.Entities.Add(new PolylineEnt(pts, true) { Layer = layerName, Color = pmCol });
                                if (importHatch)
                                    doc.Entities.Add(new HatchEnt(new[] { pts }) { Layer = layerName, Color = pmCol });
                                count++;
                            }
                        }
                    }
                }
            }
        }

        if (xdoc.Root != null) Walk(xdoc.Root, "KML_IMPORT");
        return count;
    }

    static List<Point> ParseCoords(XElement parent, CrsDef targetCrs)
    {
        var coordsEl = parent.Descendants().FirstOrDefault(x => x.Name.LocalName == "coordinates");
        var pts = new List<Point>();
        if (coordsEl == null) return pts;
        var tokens = coordsEl.Value.Split(new[] { ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        foreach (var tk in tokens)
        {
            var parts = tk.Split(',');
            if (parts.Length >= 2 &&
                double.TryParse(parts[0], NumberStyles.Float, Inv, out var lon) &&
                double.TryParse(parts[1], NumberStyles.Float, Inv, out var lat))
            {
                var (e, n) = Geodesy.FromWgs84(targetCrs, lat, lon);
                pts.Add(new Point(e, n));
            }
        }
        return pts;
    }

    static string SanitizeLayer(string name)
    {
        var invalid = "<>/\\\":;?*|,=`";
        var sb = new StringBuilder();
        foreach (var ch in name) sb.Append(invalid.Contains(ch) ? '_' : ch);
        var res = sb.ToString().Trim();
        return string.IsNullOrEmpty(res) ? "KML_IMPORT" : res;
    }
}
