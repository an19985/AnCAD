using System.IO;
using System.Windows;
using System.Windows.Media;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using AnCad.Model;
using CSMath;
using CadDoc = AnCad.Model.CadDocument;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;

namespace AnCad.Services;

/// <summary>
/// Đọc và lưu bản vẽ DWG & DXF mọi phiên bản AutoCAD (R12 → 2018/2024) bằng ACadSharp,
/// giữ nguyên định dạng gốc (DWG/DXF) và phiên bản gốc khi sao lưu.
/// </summary>
public static class CadFileService
{
    public static string VersionLabel(ACadVersion v) => v switch
    {
        ACadVersion.AC1009 => "AutoCAD R12",
        ACadVersion.AC1012 => "AutoCAD R13",
        ACadVersion.AC1014 => "AutoCAD R14",
        ACadVersion.AC1015 => "AutoCAD 2000",
        ACadVersion.AC1018 => "AutoCAD 2004",
        ACadVersion.AC1021 => "AutoCAD 2007",
        ACadVersion.AC1024 => "AutoCAD 2010",
        ACadVersion.AC1027 => "AutoCAD 2013",
        ACadVersion.AC1032 => "AutoCAD 2018+",
        _ => v.ToString()
    };

    static Color FromAcadColor(ACadSharp.Color c)
    {
        if (c.IsByLayer || c.IsByBlock) return Colors.White;
        if (!c.IsTrueColor && c.Index == 7) return Colors.White; // Trắng trên nền tối
        return Color.FromRgb(c.R, c.G, c.B);
    }

    static Color? EntityColor(ACadSharp.Entities.Entity e)
    {
        if (e.Color.IsByLayer || e.Color.IsByBlock) return null;
        return FromAcadColor(e.Color);
    }

    static ACadSharp.Color ToAcadColor(Color c)
    {
        if (c.R == 255 && c.G == 255 && c.B == 255) return new ACadSharp.Color(7);
        return new ACadSharp.Color(c.R, c.G, c.B);
    }

    public static CadDoc Load(string path)
    {
        if (BinaryCadCache.TryLoad(path, out var cached))
            return cached;

        string ext = Path.GetExtension(path).ToLowerInvariant();
        bool isDwg = ext == ".dwg";

        CadDoc doc = isDwg ? LoadDwgResilient(path) : LoadDxfResilient(path);
        BinaryCadCache.SaveInBackground(path, doc);
        return doc;
    }

    static CadDoc ConvertAcadDocument(ACadSharp.CadDocument src, string path, bool isDwg)
    {
        var doc = new CadDoc
        {
            FilePath = path,
            OriginalIsDwg = isDwg,
            OriginalVersion = src.Header.Version == ACadVersion.Unknown ? ACadVersion.AC1027 : src.Header.Version
        };
        doc.Layers.Clear();

        foreach (var l in src.Layers)
        {
            if (doc.GetLayer(l.Name) != null) continue;
            doc.Layers.Add(new Model.Layer(l.Name, FromAcadColor(l.Color))
            {
                Visible = l.IsOn,
                Frozen = l.Flags.HasFlag(LayerFlags.Frozen),
                Locked = l.Flags.HasFlag(LayerFlags.Locked)
            });
        }
        if (doc.Layers.Count == 0) doc.Layers.Add(new Model.Layer("0", Colors.White));
        doc.CurrentLayer = doc.GetLayer("0") ?? doc.Layers[0];

        foreach (var e in src.Entities)
            ImportEntity(e, doc, null, null, 0);

        doc.Modified = false;
        return doc;
    }

    static CadDoc LoadDwgResilient(string path)
    {
        var cfg = new DwgReaderConfiguration
        {
            Failsafe = true,
            ReadSummaryInfo = false,
            KeepUnknownEntities = false,
            KeepUnknownNonGraphicalObjects = false
        };
        byte[] raw = File.ReadAllBytes(path);
        using var ms = new MemoryStream(raw, writable: false);
        using var reader = new DwgReader(ms);
        reader.Configuration = cfg;
        try
        {
            var src = reader.Read();
            return ConvertAcadDocument(src, path, isDwg: true);
        }
        catch
        {
            // Khôi phục bản vẽ khi file DWG bị lỗi bảng/khóa trùng lặp (VD: *Paper_Space, default entry, v.v.)
            var recovered = RecoverFromDwgReader(reader, path);
            if (recovered != null && (recovered.Entities.Count > 0 || recovered.Layers.Count > 1))
                return recovered;
            throw;
        }
    }

    static void SetTableEntryNameUnsafe(ACadSharp.Tables.TableEntry entry, string newName)
    {
        const System.Reflection.BindingFlags Flags =
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
        for (var t = entry.GetType(); t != null; t = t.BaseType)
        {
            var f = t.GetField("_name", Flags) ?? t.GetField("<Name>k__BackingField", Flags);
            if (f != null)
            {
                f.SetValue(entry, newName);
                return;
            }
        }
    }

    static CadDoc RecoverFromDwgReader(DwgReader reader, string path)
    {
        const System.Reflection.BindingFlags Flags =
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;

        var builder = typeof(DwgReader).GetField("_builder", Flags)?.GetValue(reader);
        if (builder == null) return null;

        var bType = builder.GetType();
        var baseType = bType.BaseType;

        var version = (ACadVersion)(baseType?.GetProperty("Version", Flags)?.GetValue(builder) ?? ACadVersion.AC1027);
        var cadObjects = baseType?.GetField("cadObjects", Flags)?.GetValue(builder) as System.Collections.IDictionary;
        var docToBuild = baseType?.GetField("<DocumentToBuild>k__BackingField", Flags)?.GetValue(builder) as ACadSharp.CadDocument;

        // Thử đổi tên các BlockRecord / TableEntry bị trùng bằng reflection (tránh lỗi "belongs to a default entry") rồi BuildDocument() lại
        if (cadObjects != null)
        {
            try
            {
                var seenBlocks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                int dupIdx = 1;
                foreach (var obj in cadObjects.Values)
                {
                    if (obj is ACadSharp.Tables.BlockRecord br && !string.IsNullOrEmpty(br.Name))
                    {
                        if (!seenBlocks.Add(br.Name))
                        {
                            try { SetTableEntryNameUnsafe(br, $"{br.Name}_dup{dupIdx++}"); }
                            catch { }
                        }
                    }
                }
                bType.GetMethod("BuildDocument", Flags)?.Invoke(builder, null);
                if (docToBuild?.Entities != null && docToBuild.Entities.Any())
                    return ConvertAcadDocument(docToBuild, path, isDwg: true);
            }
            catch { }
        }

        IEnumerable<ACadSharp.Entities.Entity> modelEntities = null;
        try { modelEntities = bType.GetProperty("ModelSpaceEntities", Flags)?.GetValue(builder) as IEnumerable<ACadSharp.Entities.Entity>; }
        catch { }

        var doc = new CadDoc
        {
            FilePath = path,
            OriginalIsDwg = true,
            OriginalVersion = version == ACadVersion.Unknown ? ACadVersion.AC1027 : version
        };
        doc.Layers.Clear();

        // 1. Nạp danh sách Layer từ DocumentToBuild hoặc từ cadObjects
        if (docToBuild?.Layers != null)
        {
            foreach (var l in docToBuild.Layers)
            {
                try
                {
                    if (string.IsNullOrEmpty(l.Name) || doc.GetLayer(l.Name) != null) continue;
                    doc.Layers.Add(new Model.Layer(l.Name, FromAcadColor(l.Color))
                    {
                        Visible = l.IsOn,
                        Frozen = l.Flags.HasFlag(LayerFlags.Frozen),
                        Locked = l.Flags.HasFlag(LayerFlags.Locked)
                    });
                }
                catch { }
            }
        }
        if (cadObjects != null)
        {
            foreach (var obj in cadObjects.Values)
            {
                if (obj is ACadSharp.Tables.Layer l && !string.IsNullOrEmpty(l.Name) && doc.GetLayer(l.Name) == null)
                {
                    try
                    {
                        doc.Layers.Add(new Model.Layer(l.Name, FromAcadColor(l.Color))
                        {
                            Visible = l.IsOn,
                            Frozen = l.Flags.HasFlag(LayerFlags.Frozen),
                            Locked = l.Flags.HasFlag(LayerFlags.Locked)
                        });
                    }
                    catch { }
                }
            }
        }
        if (doc.Layers.Count == 0) doc.Layers.Add(new Model.Layer("0", Colors.White));
        doc.CurrentLayer = doc.GetLayer("0") ?? doc.Layers[0];

        // 2. Lấy các đối tượng vẽ (ưu tiên DocumentToBuild.Entities -> ModelSpaceEntities -> cadObjects)
        var entityList = new List<ACadSharp.Entities.Entity>();
        try
        {
            if (docToBuild?.Entities != null && docToBuild.Entities.Any())
                entityList.AddRange(docToBuild.Entities);
        }
        catch { }

        if (entityList.Count == 0 && modelEntities != null)
        {
            try { entityList.AddRange(modelEntities); }
            catch { }
        }

        if (entityList.Count == 0 && cadObjects != null)
        {
            var msOnly = new List<ACadSharp.Entities.Entity>();
            var allEnts = new List<ACadSharp.Entities.Entity>();
            foreach (var obj in cadObjects.Values)
            {
                if (obj is ACadSharp.Entities.Entity ent)
                {
                    allEnts.Add(ent);
                    if (ent.Owner is ACadSharp.Tables.BlockRecord obr &&
                        string.Equals(obr.Name, "*Model_Space", StringComparison.OrdinalIgnoreCase))
                        msOnly.Add(ent);
                }
            }
            entityList.AddRange(msOnly.Count > 0 ? msOnly : allEnts);
        }

        foreach (var e in entityList)
        {
            try { ImportEntity(e, doc, null, null, 0); }
            catch { }
        }

        doc.Modified = false;
        return doc;
    }

    static CadDoc LoadDxfResilient(string path)
    {
        byte[] raw = File.ReadAllBytes(path);

        // Đường nhanh chuẩn CAD thương mại: quét thẳng mảng byte không cấp phát chuỗi cho DXF ASCII
        try
        {
            if (FastDxfReader.TryLoad(raw, path, out var fastDoc))
                return fastDoc;
        }
        catch { }

        try
        {
            var cfg = new DxfReaderConfiguration
            {
                Failsafe = true,
                CreateDefaults = false,
                KeepUnknownEntities = false,
                KeepUnknownNonGraphicalObjects = false
            };
            using var ms = new MemoryStream(raw, writable: false);
            var src = DxfReader.Read(ms, cfg);
            return ConvertAcadDocument(src, path, isDwg: false);
        }
        catch
        {
            // Dự phòng 1: netDxf
            try
            {
                var doc = DxfService.Load(path);
                doc.OriginalIsDwg = false;
                return doc;
            }
            catch
            {
                // Dự phòng 2: đọc trực tiếp phần ENTITIES bằng ACadSharp (bỏ qua lỗi trùng bảng *Paper_Space)
                using var ms2 = new MemoryStream(raw, writable: false);
                using var reader = new DxfReader(ms2);
                reader.Configuration = new DxfReaderConfiguration { Failsafe = true };
                var ents = reader.ReadEntities();
                var doc = new CadDoc { FilePath = path, OriginalIsDwg = false, OriginalVersion = ACadVersion.AC1027 };
                foreach (var e in ents)
                {
                    try { ImportEntity(e, doc, null, null, 0); }
                    catch { }
                }
                doc.Modified = false;
                return doc;
            }
        }
    }

    static string ResolveFontName(TextStyle style)
    {
        if (style == null) return "Arial";
        if (!string.IsNullOrWhiteSpace(style.Filename)) return style.Filename;
        if (!string.IsNullOrWhiteSpace(style.Name)) return style.Name;
        return "Arial";
    }

    readonly struct Affine2D
    {
        public readonly double M11, M12, M21, M22, Tx, Ty;
        public readonly bool IsIdentity;

        public static readonly Affine2D Identity = new(1, 0, 0, 1, 0, 0, true);

        public Affine2D(double m11, double m12, double m21, double m22, double tx, double ty, bool id = false)
        {
            M11 = m11; M12 = m12; M21 = m21; M22 = m22; Tx = tx; Ty = ty; IsIdentity = id;
        }

        public Point Apply(double x, double y) => IsIdentity ? new Point(x, y) : new Point(M11 * x + M12 * y + Tx, M21 * x + M22 * y + Ty);
        public Point Apply(Point p) => IsIdentity ? p : new Point(M11 * p.X + M12 * p.Y + Tx, M21 * p.X + M22 * p.Y + Ty);
        public double ScaleFactor => IsIdentity ? 1.0 : Math.Sqrt(0.5 * (M11 * M11 + M21 * M21 + M12 * M12 + M22 * M22));
        public double RotationDeg => IsIdentity ? 0.0 : Math.Atan2(M21, M11) * 180.0 / Math.PI;
        public bool IsMirrored => !IsIdentity && (M11 * M22 - M12 * M21) < 0;

        public static Affine2D FromInsert(Insert ins)
        {
            double c = Math.Cos(ins.Rotation), s = Math.Sin(ins.Rotation);
            double sx = ins.XScale, sy = ins.YScale;
            double m11 = c * sx, m12 = -s * sy;
            double m21 = s * sx, m22 = c * sy;
            double ox = ins.Block?.BlockEntity?.BasePoint.X ?? 0, oy = ins.Block?.BlockEntity?.BasePoint.Y ?? 0;
            double tx = ins.InsertPoint.X - (m11 * ox + m12 * oy);
            double ty = ins.InsertPoint.Y - (m21 * ox + m22 * oy);
            return new Affine2D(m11, m12, m21, m22, tx, ty, false);
        }

        public Affine2D Multiply(Affine2D inner)
        {
            if (IsIdentity) return inner;
            if (inner.IsIdentity) return this;
            return new Affine2D(
                M11 * inner.M11 + M12 * inner.M21,
                M11 * inner.M12 + M12 * inner.M22,
                M21 * inner.M11 + M22 * inner.M21,
                M21 * inner.M12 + M22 * inner.M22,
                M11 * inner.Tx + M12 * inner.Ty + Tx,
                M21 * inner.Tx + M22 * inner.Ty + Ty,
                false);
        }
    }

    static List<Point> ExpandBulgedPolyline(List<(Point P, double Bulge)> verts, bool closed)
    {
        var outPts = new List<Point>(verts.Count);
        int n = verts.Count;
        int segs = closed ? n : n - 1;
        for (int i = 0; i < segs; i++)
        {
            var a = verts[i].P;
            var b = verts[(i + 1) % n].P;
            double bulge = verts[i].Bulge;
            outPts.Add(a);
            if (Math.Abs(bulge) > 1e-6)
            {
                var d = b - a;
                double chord = d.Length;
                if (chord > 1e-9)
                {
                    double theta = 4.0 * Math.Atan(bulge);
                    double radius = chord / (2.0 * Math.Sin(Math.Abs(theta) / 2.0));
                    double sag = Math.Abs(bulge) * chord / 2.0;
                    double apothem = radius - sag;
                    var mid = new Point((a.X + b.X) / 2.0, (a.Y + b.Y) / 2.0);
                    var perp = new Vector(-d.Y / chord, d.X / chord);
                    double sign = bulge > 0 ? 1.0 : -1.0;
                    double centerDist = Math.Abs(theta) > Math.PI ? -apothem : apothem;
                    var ctr = mid + perp * (sign * centerDist);
                    double a0 = Math.Atan2(a.Y - ctr.Y, a.X - ctr.X);
                    int steps = Math.Clamp((int)Math.Ceiling(Math.Abs(theta) * 180.0 / Math.PI / 6.0), 4, 48);
                    for (int k = 1; k < steps; k++)
                    {
                        double ang = a0 + theta * k / steps;
                        outPts.Add(new Point(ctr.X + radius * Math.Cos(ang), ctr.Y + radius * Math.Sin(ang)));
                    }
                }
            }
        }
        if (!closed && n > 0) outPts.Add(verts[^1].P);
        return outPts;
    }

    static void ImportEntity(ACadSharp.Entities.Entity e, CadDoc doc, string overrideLayer, Color? overrideColor, int depth)
        => ImportEntity(e, doc, overrideLayer, overrideColor, depth, Affine2D.Identity);

    static void ImportEntity(ACadSharp.Entities.Entity e, CadDoc doc, string overrideLayer, Color? overrideColor, int depth, Affine2D xf)
    {
        if (depth > 8 || e.IsInvisible) return;
        string layerName = overrideLayer ?? e.Layer?.Name ?? "0";
        doc.EnsureLayer(layerName);
        var col = overrideColor ?? EntityColor(e);

        void Add(Model.Entity ent)
        {
            ent.Layer = layerName;
            ent.Color = col;
            doc.Entities.Add(ent);
        }

        switch (e)
        {
            case Line ln:
                Add(new LineEnt(xf.Apply(ln.StartPoint.X, ln.StartPoint.Y), xf.Apply(ln.EndPoint.X, ln.EndPoint.Y)));
                break;

            case LwPolyline lw:
            {
                var verts = lw.Vertices;
                int n = verts.Count;
                if (n < 2) break;
                bool hasBulge = false;
                for (int i = 0; i < n; i++) if (Math.Abs(verts[i].Bulge) > 1e-6) { hasBulge = true; break; }
                List<Point> pts;
                if (!hasBulge)
                {
                    pts = new List<Point>(n);
                    for (int i = 0; i < n; i++) pts.Add(xf.Apply(verts[i].Location.X, verts[i].Location.Y));
                }
                else
                {
                    var tmp = new List<(Point, double)>(n);
                    for (int i = 0; i < n; i++) tmp.Add((new Point(verts[i].Location.X, verts[i].Location.Y), verts[i].Bulge));
                    pts = ExpandBulgedPolyline(tmp, lw.IsClosed);
                    if (!xf.IsIdentity) for (int i = 0; i < pts.Count; i++) pts[i] = xf.Apply(pts[i]);
                }
                Add(new PolylineEnt { Points = pts, Closed = lw.IsClosed });
                break;
            }

            case Polyline2D p2:
            {
                var verts = p2.Vertices;
                int n = verts.Count;
                if (n < 2) break;
                bool hasBulge = false;
                for (int i = 0; i < n; i++) if (Math.Abs(verts[i].Bulge) > 1e-6) { hasBulge = true; break; }
                List<Point> pts;
                if (!hasBulge)
                {
                    pts = new List<Point>(n);
                    for (int i = 0; i < n; i++) pts.Add(xf.Apply(verts[i].Location.X, verts[i].Location.Y));
                }
                else
                {
                    var tmp = new List<(Point, double)>(n);
                    for (int i = 0; i < n; i++) tmp.Add((new Point(verts[i].Location.X, verts[i].Location.Y), verts[i].Bulge));
                    pts = ExpandBulgedPolyline(tmp, p2.IsClosed);
                    if (!xf.IsIdentity) for (int i = 0; i < pts.Count; i++) pts[i] = xf.Apply(pts[i]);
                }
                Add(new PolylineEnt { Points = pts, Closed = p2.IsClosed });
                break;
            }

            case Polyline3D p3:
            {
                var verts = p3.Vertices;
                int n = verts.Count;
                if (n < 2) break;
                var pts = new List<Point>(n);
                for (int i = 0; i < n; i++) pts.Add(xf.Apply(verts[i].Location.X, verts[i].Location.Y));
                Add(new PolylineEnt { Points = pts, Closed = p3.IsClosed });
                break;
            }

            case Arc arc:
            {
                var ctr = xf.Apply(arc.Center.X, arc.Center.Y);
                double r = arc.Radius * xf.ScaleFactor;
                double a0 = arc.StartAngle * 180.0 / Math.PI;
                double a1 = arc.EndAngle * 180.0 / Math.PI;
                if (!xf.IsIdentity)
                {
                    var sp = xf.Apply(Geo2.Polar(new Point(arc.Center.X, arc.Center.Y), arc.Radius, a0));
                    var ep = xf.Apply(Geo2.Polar(new Point(arc.Center.X, arc.Center.Y), arc.Radius, a1));
                    if (xf.IsMirrored) { a0 = Geo2.AngleDeg(ctr, ep); a1 = Geo2.AngleDeg(ctr, sp); }
                    else { a0 = Geo2.AngleDeg(ctr, sp); a1 = Geo2.AngleDeg(ctr, ep); }
                }
                Add(new ArcEnt(ctr, r, a0, a1));
                break;
            }

            case Circle ci:
                Add(new CircleEnt(xf.Apply(ci.Center.X, ci.Center.Y), ci.Radius * xf.ScaleFactor));
                break;

            case Ellipse el:
                try
                {
                    var rawPts = el.PolygonalVertexes(36);
                    if (rawPts.Count >= 2)
                    {
                        var pts = new List<Point>(rawPts.Count);
                        for (int i = 0; i < rawPts.Count; i++) pts.Add(xf.Apply(rawPts[i].X, rawPts[i].Y));
                        Add(new PolylineEnt { Points = pts, Closed = el.IsFullEllipse });
                    }
                }
                catch { }
                break;

            case Spline sp:
                try
                {
                    var rawPts = sp.PolygonalVertexes(24);
                    if (rawPts.Count >= 2)
                    {
                        var pts = new List<Point>(rawPts.Count);
                        for (int i = 0; i < rawPts.Count; i++) pts.Add(xf.Apply(rawPts[i].X, rawPts[i].Y));
                        Add(new PolylineEnt { Points = pts, Closed = sp.IsClosed });
                    }
                }
                catch { }
                break;

            case TextEntity tx:
                if (!string.IsNullOrEmpty(tx.Value))
                {
                    var pt = tx.HorizontalAlignment != TextHorizontalAlignment.Left && (Math.Abs(tx.AlignmentPoint.X) > 1e-9 || Math.Abs(tx.AlignmentPoint.Y) > 1e-9)
                        ? xf.Apply(tx.AlignmentPoint.X, tx.AlignmentPoint.Y)
                        : xf.Apply(tx.InsertPoint.X, tx.InsertPoint.Y);
                    var align = tx.HorizontalAlignment switch
                    {
                        TextHorizontalAlignment.Center or TextHorizontalAlignment.Middle => TextAlign.Center,
                        TextHorizontalAlignment.Right => TextAlign.Right,
                        _ => TextAlign.Left
                    };
                    Add(new TextEnt(pt, tx.Value, Math.Max(0.01, tx.Height * xf.ScaleFactor),
                        Geo2.NormDeg(tx.Rotation * 180.0 / Math.PI + xf.RotationDeg))
                    {
                        Align = align,
                        FontName = ResolveFontName(tx.Style)
                    });
                }
                break;

            case MText mtx:
                var plain = mtx.PlainText;
                if (!string.IsNullOrEmpty(plain))
                {
                    Add(new TextEnt(xf.Apply(mtx.InsertPoint.X, mtx.InsertPoint.Y),
                        plain.Replace("\r\n", " ").Replace("\n", " "),
                        Math.Max(0.01, mtx.Height * xf.ScaleFactor),
                        Geo2.NormDeg(mtx.Rotation * 180.0 / Math.PI + xf.RotationDeg))
                    {
                        FontName = ResolveFontName(mtx.Style)
                    });
                }
                break;

            case ACadSharp.Entities.Point pt:
                Add(new PointEnt(xf.Apply(pt.Location.X, pt.Location.Y)));
                break;

            case Solid sol:
                var spts = new List<Point>(4)
                {
                    xf.Apply(sol.FirstCorner.X, sol.FirstCorner.Y),
                    xf.Apply(sol.SecondCorner.X, sol.SecondCorner.Y),
                    xf.Apply(sol.FourthCorner.X, sol.FourthCorner.Y),
                    xf.Apply(sol.ThirdCorner.X, sol.ThirdCorner.Y)
                };
                Add(new HatchEnt { Loops = new List<List<Point>> { spts }, Opacity = 0.7 });
                break;

            case Insert ins:
                try
                {
                    if (ins.Block?.Entities != null && ins.RowCount <= 1 && ins.ColumnCount <= 1)
                    {
                        // Biến đổi trực tiếp bằng ma trận 2D — tránh Explode() nhân bản toàn bộ đối tượng ACadSharp
                        var childXf = xf.Multiply(Affine2D.FromInsert(ins));
                        foreach (var sub in ins.Block.Entities)
                        {
                            string subLayer = string.Equals(sub.Layer?.Name, "0", StringComparison.OrdinalIgnoreCase) ? layerName : sub.Layer?.Name;
                            var subCol = sub.Color.IsByBlock ? col : EntityColor(sub);
                            ImportEntity(sub, doc, subLayer, subCol, depth + 1, childXf);
                        }
                    }
                    else
                    {
                        foreach (var sub in ins.Explode())
                        {
                            string subLayer = string.Equals(sub.Layer?.Name, "0", StringComparison.OrdinalIgnoreCase) ? layerName : sub.Layer?.Name;
                            var subCol = sub.Color.IsByBlock ? col : EntityColor(sub);
                            ImportEntity(sub, doc, subLayer, subCol, depth + 1, xf);
                        }
                    }
                }
                catch { }
                break;

            case Hatch hatch:
                var loops = new List<List<Point>>();
                foreach (var path in hatch.Paths)
                {
                    var pts = new List<Point>();
                    foreach (var edge in path.Edges)
                    {
                        if (edge is Hatch.BoundaryPath.Line hl)
                        {
                            if (pts.Count == 0) pts.Add(xf.Apply(hl.Start.X, hl.Start.Y));
                            pts.Add(xf.Apply(hl.End.X, hl.End.Y));
                        }
                        else if (edge is Hatch.BoundaryPath.Polyline hp)
                        {
                            foreach (var v in hp.Vertices) pts.Add(xf.Apply(v.X, v.Y));
                        }
                        else if (edge is Hatch.BoundaryPath.Arc ha)
                        {
                            double a0 = ha.StartAngle * 180.0 / Math.PI;
                            double a1 = ha.EndAngle * 180.0 / Math.PI;
                            double sweep = Geo2.NormDeg(a1 - a0);
                            if (sweep == 0) sweep = 360;
                            int seg = Math.Max(8, (int)(sweep / 10));
                            var hc = new Point(ha.Center.X, ha.Center.Y);
                            for (int i = 0; i <= seg; i++)
                                pts.Add(xf.Apply(Geo2.Polar(hc, ha.Radius, a0 + sweep * i / seg)));
                        }
                    }
                    if (pts.Count >= 3) loops.Add(pts);
                }
                if (loops.Count > 0) Add(new HatchEnt { Loops = loops });
                break;
        }
    }

    static ACadVersion NormalizeWriteVersion(ACadVersion v, bool isDwg)
    {
        // ACadSharp DwgWriter hỗ trợ AC1014, AC1015, AC1018, AC1021, AC1024, AC1027, AC1032
        if (v == ACadVersion.Unknown || v < ACadVersion.AC1009) return ACadVersion.AC1027;
        if (isDwg && v < ACadVersion.AC1014) return ACadVersion.AC1015;
        return v;
    }

    public static void Save(CadDoc doc, string path, ACadVersion? overrideVersion = null)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        bool isDwg = ext == ".dwg";
        var targetVer = NormalizeWriteVersion(overrideVersion ?? doc.OriginalVersion, isDwg);

        var outDoc = new ACadSharp.CadDocument(targetVer);
        var layerMap = new Dictionary<string, ACadSharp.Tables.Layer>(StringComparer.OrdinalIgnoreCase);
        var styleMap = new Dictionary<string, TextStyle>(StringComparer.OrdinalIgnoreCase);

        foreach (var l in doc.Layers)
        {
            ACadSharp.Tables.Layer dl;
            if (outDoc.Layers.TryGetValue(l.Name, out var existing)) dl = existing;
            else { dl = new ACadSharp.Tables.Layer(l.Name); outDoc.Layers.Add(dl); }
            dl.Color = ToAcadColor(l.Color);
            dl.IsOn = l.Visible;
            if (l.Frozen) dl.Flags |= LayerFlags.Frozen;
            if (l.Locked) dl.Flags |= LayerFlags.Locked;
            layerMap[l.Name] = dl;
        }

        ACadSharp.Tables.Layer GetLayer(string name)
        {
            if (layerMap.TryGetValue(name ?? "0", out var l)) return l;
            var nl = new ACadSharp.Tables.Layer(name ?? "0");
            outDoc.Layers.Add(nl);
            layerMap[nl.Name] = nl;
            return nl;
        }

        TextStyle GetStyle(string fontName)
        {
            string key = string.IsNullOrWhiteSpace(fontName) ? "Standard" : fontName.Trim();
            if (styleMap.TryGetValue(key, out var st)) return st;
            if (outDoc.TextStyles.TryGetValue(key, out var ex)) { styleMap[key] = ex; return ex; }
            string safeName = new string(key.Where(ch => char.IsLetterOrDigit(ch) || ch == '_' || ch == '-' || ch == '.').ToArray());
            if (string.IsNullOrEmpty(safeName)) safeName = "Style_" + styleMap.Count;
            if (outDoc.TextStyles.TryGetValue(safeName, out var ex2)) { styleMap[key] = ex2; return ex2; }
            var ns = new TextStyle(safeName) { Filename = key };
            outDoc.TextStyles.Add(ns);
            styleMap[key] = ns;
            return ns;
        }

        void ApplyStyle(ACadSharp.Entities.Entity eo, Model.Entity src)
        {
            eo.Layer = GetLayer(src.Layer);
            eo.Color = src.Color.HasValue ? ToAcadColor(src.Color.Value) : ACadSharp.Color.ByLayer;
        }

        foreach (var e in doc.Entities)
        {
            switch (e)
            {
                case LineEnt ln:
                    var dln = new Line(new XYZ(ln.P1.X, ln.P1.Y, 0), new XYZ(ln.P2.X, ln.P2.Y, 0));
                    ApplyStyle(dln, ln); outDoc.Entities.Add(dln);
                    break;

                case PolylineEnt pl when pl.Points.Count >= 2:
                    var dpl = new LwPolyline { IsClosed = pl.Closed };
                    foreach (var p in pl.Points) dpl.Vertices.Add(new LwPolyline.Vertex(new XY(p.X, p.Y)));
                    ApplyStyle(dpl, pl); outDoc.Entities.Add(dpl);
                    break;

                case CircleEnt ci:
                    var dci = new Circle { Center = new XYZ(ci.Center.X, ci.Center.Y, 0), Radius = ci.Radius };
                    ApplyStyle(dci, ci); outDoc.Entities.Add(dci);
                    break;

                case ArcEnt arc:
                    var darc = new Arc
                    {
                        Center = new XYZ(arc.Center.X, arc.Center.Y, 0),
                        Radius = arc.Radius,
                        StartAngle = arc.StartAngle * Math.PI / 180.0,
                        EndAngle = arc.EndAngle * Math.PI / 180.0
                    };
                    ApplyStyle(darc, arc); outDoc.Entities.Add(darc);
                    break;

                case TextEnt tx:
                    var dtx = new TextEntity
                    {
                        Value = tx.Text ?? "",
                        InsertPoint = new XYZ(tx.Position.X, tx.Position.Y, 0),
                        Height = Math.Max(0.01, tx.Height),
                        Rotation = tx.Rotation * Math.PI / 180.0,
                        Style = GetStyle(tx.FontName)
                    };
                    ApplyStyle(dtx, tx); outDoc.Entities.Add(dtx);
                    break;

                case PointEnt pt:
                    var dpt = new ACadSharp.Entities.Point(new XYZ(pt.Position.X, pt.Position.Y, 0));
                    ApplyStyle(dpt, pt); outDoc.Entities.Add(dpt);
                    break;

                case HatchEnt h:
                    var dh = new Hatch { IsSolid = true, Pattern = HatchPattern.Solid };
                    foreach (var l in h.Loops.Where(x => x.Count >= 3))
                    {
                        var bp = new Hatch.BoundaryPath();
                        var poly = new Hatch.BoundaryPath.Polyline { IsClosed = true };
                        foreach (var p in l) poly.Vertices.Add(new XYZ(p.X, p.Y, 0));
                        bp.Edges.Add(poly);
                        dh.Paths.Add(bp);
                    }
                    if (dh.Paths.Count > 0)
                    {
                        ApplyStyle(dh, h); outDoc.Entities.Add(dh);
                    }
                    break;
            }
        }

        if (isDwg)
        {
            DwgWriter.Write(path, outDoc);
        }
        else
        {
            DxfWriter.Write(path, outDoc, false);
        }

        doc.FilePath = path;
        doc.OriginalIsDwg = isDwg;
        doc.OriginalVersion = targetVer;
        doc.Modified = false;
    }
}
