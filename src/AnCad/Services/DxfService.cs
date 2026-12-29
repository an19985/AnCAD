using System.Windows;
using System.Windows.Media;
using AnCad.Model;
using netDxf;
using netDxf.Entities;
using netDxf.Tables;
using Point = System.Windows.Point;

namespace AnCad.Services;

public static class DxfService
{
    static Color FromAci(AciColor c)
    {
        if (c == null || c.IsByLayer || c.IsByBlock) return Colors.White;
        if (c.Index == 7) return Colors.White; // ACI 7 hiển thị trắng trên nền tối
        return Color.FromRgb(c.R, c.G, c.B);
    }

    static Color? EntityColor(EntityObject e)
    {
        if (e.Color == null || e.Color.IsByLayer || e.Color.IsByBlock) return null;
        return FromAci(e.Color);
    }

    static AciColor ToAci(Color c)
    {
        if (c.R == 255 && c.G == 255 && c.B == 255) return AciColor.Default;
        return new AciColor(c.R, c.G, c.B);
    }

    public static CadDocument Load(string path)
    {
        var dxf = DxfDocument.Load(path);
        var doc = new CadDocument { FilePath = path };
        doc.Layers.Clear();

        foreach (var l in dxf.Layers)
        {
            var col = FromAci(l.Color);
            doc.Layers.Add(new Model.Layer(l.Name, col)
            {
                Visible = l.IsVisible,
                Frozen = l.IsFrozen,
                Locked = l.IsLocked
            });
        }
        if (doc.Layers.Count == 0) doc.Layers.Add(new Model.Layer("0", Colors.White));
        doc.CurrentLayer = doc.GetLayer("0") ?? doc.Layers[0];

        foreach (var e in dxf.Entities.All)
            ImportEntity(e, doc, null, null, 0);

        doc.Modified = false;
        return doc;
    }

    static void ImportEntity(EntityObject e, CadDocument doc, string overrideLayer, Color? overrideColor, int depth)
    {
        if (depth > 8) return;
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
                Add(new LineEnt(new Point(ln.StartPoint.X, ln.StartPoint.Y), new Point(ln.EndPoint.X, ln.EndPoint.Y)));
                break;

            case Polyline2D pl:
                if (pl.Vertexes.Any(v => Math.Abs(v.Bulge) > 1e-6))
                {
                    foreach (var sub in pl.Explode())
                        ImportEntity(sub, doc, layerName, col, depth + 1);
                }
                else if (pl.Vertexes.Count >= 2)
                {
                    Add(new PolylineEnt(pl.Vertexes.Select(v => new Point(v.Position.X, v.Position.Y)), pl.IsClosed));
                }
                break;

            case Polyline3D pl3:
                if (pl3.Vertexes.Count >= 2)
                    Add(new PolylineEnt(pl3.Vertexes.Select(v => new Point(v.X, v.Y)), pl3.IsClosed));
                break;

            case Circle ci:
                Add(new CircleEnt(new Point(ci.Center.X, ci.Center.Y), ci.Radius));
                break;

            case Arc arc:
                Add(new ArcEnt(new Point(arc.Center.X, arc.Center.Y), arc.Radius, arc.StartAngle, arc.EndAngle));
                break;

            case Text tx:
                if (!string.IsNullOrEmpty(tx.Value))
                    Add(new TextEnt(new Point(tx.Position.X, tx.Position.Y), tx.Value, Math.Max(0.01, tx.Height), tx.Rotation));
                break;

            case MText mtx:
                var plain = mtx.PlainText();
                if (!string.IsNullOrEmpty(plain))
                    Add(new TextEnt(new Point(mtx.Position.X, mtx.Position.Y), plain.Replace("\r\n", " ").Replace("\n", " "), Math.Max(0.01, mtx.Height), mtx.Rotation));
                break;

            case netDxf.Entities.Point pt:
                Add(new PointEnt(new Point(pt.Position.X, pt.Position.Y)));
                break;

            case Ellipse el:
                var epl = el.ToPolyline2D(48);
                if (epl.Vertexes.Count >= 2)
                    Add(new PolylineEnt(epl.Vertexes.Select(v => new Point(v.Position.X, v.Position.Y)), epl.IsClosed));
                break;

            case Spline sp:
                var spts = sp.PolygonalVertexes(32);
                if (spts.Count >= 2)
                    Add(new PolylineEnt(spts.Select(v => new Point(v.X, v.Y)), sp.IsClosed));
                break;

            case Insert ins:
                try
                {
                    foreach (var sub in ins.Explode())
                    {
                        var subLayer = sub.Layer?.Name == "0" ? layerName : sub.Layer?.Name;
                        var subCol = sub.Color != null && sub.Color.IsByBlock ? col : EntityColor(sub);
                        ImportEntity(sub, doc, subLayer, subCol, depth + 1);
                    }
                }
                catch { }
                break;

            case Hatch hatch:
                var loops = new List<List<Point>>();
                foreach (var bp in hatch.BoundaryPaths)
                {
                    var pts = new List<Point>();
                    foreach (var edge in bp.Edges)
                    {
                        if (edge is HatchBoundaryPath.Line hl)
                        {
                            if (pts.Count == 0) pts.Add(new Point(hl.Start.X, hl.Start.Y));
                            pts.Add(new Point(hl.End.X, hl.End.Y));
                        }
                        else if (edge is HatchBoundaryPath.Polyline hp)
                        {
                            foreach (var v in hp.Vertexes) pts.Add(new Point(v.X, v.Y));
                        }
                        else if (edge is HatchBoundaryPath.Arc ha)
                        {
                            double a0 = ha.StartAngle, a1 = ha.EndAngle;
                            double sweep = Geo2.NormDeg(a1 - a0);
                            if (sweep == 0) sweep = 360;
                            int seg = Math.Max(8, (int)(sweep / 10));
                            for (int i = 0; i <= seg; i++)
                                pts.Add(Geo2.Polar(new Point(ha.Center.X, ha.Center.Y), ha.Radius, a0 + sweep * i / seg));
                        }
                    }
                    if (pts.Count >= 3) loops.Add(pts);
                }
                if (loops.Count > 0) Add(new HatchEnt(loops));
                break;
        }
    }

    public static void Save(CadDocument doc, string path)
    {
        var dxf = new DxfDocument();
        var layerMap = new Dictionary<string, netDxf.Tables.Layer>(StringComparer.OrdinalIgnoreCase);

        foreach (var l in doc.Layers)
        {
            var dl = dxf.Layers.Contains(l.Name) ? dxf.Layers[l.Name] : new netDxf.Tables.Layer(l.Name);
            dl.Color = ToAci(l.Color);
            dl.IsVisible = l.Visible;
            dl.IsFrozen = l.Frozen;
            dl.IsLocked = l.Locked;
            if (!dxf.Layers.Contains(l.Name)) dxf.Layers.Add(dl);
            layerMap[l.Name] = dl;
        }

        netDxf.Tables.Layer GetLayer(string name)
        {
            if (layerMap.TryGetValue(name ?? "0", out var l)) return l;
            var nl = new netDxf.Tables.Layer(name ?? "0");
            dxf.Layers.Add(nl);
            layerMap[nl.Name] = nl;
            return nl;
        }

        void ApplyStyle(EntityObject eo, Model.Entity src)
        {
            eo.Layer = GetLayer(src.Layer);
            eo.Color = src.Color.HasValue ? ToAci(src.Color.Value) : AciColor.ByLayer;
        }

        foreach (var e in doc.Entities)
        {
            switch (e)
            {
                case LineEnt ln:
                    var dln = new Line(new Vector2(ln.P1.X, ln.P1.Y), new Vector2(ln.P2.X, ln.P2.Y));
                    ApplyStyle(dln, ln); dxf.Entities.Add(dln);
                    break;

                case PolylineEnt pl when pl.Points.Count >= 2:
                    var dpl = new Polyline2D(pl.Points.Select(p => new Vector2(p.X, p.Y)), pl.Closed);
                    ApplyStyle(dpl, pl); dxf.Entities.Add(dpl);
                    break;

                case CircleEnt ci:
                    var dci = new Circle(new Vector2(ci.Center.X, ci.Center.Y), ci.Radius);
                    ApplyStyle(dci, ci); dxf.Entities.Add(dci);
                    break;

                case ArcEnt arc:
                    var darc = new Arc(new Vector2(arc.Center.X, arc.Center.Y), arc.Radius, arc.StartAngle, arc.EndAngle);
                    ApplyStyle(darc, arc); dxf.Entities.Add(darc);
                    break;

                case TextEnt tx:
                    var dtx = new Text(tx.Text, new Vector2(tx.Position.X, tx.Position.Y), Math.Max(0.01, tx.Height))
                    { Rotation = tx.Rotation };
                    ApplyStyle(dtx, tx); dxf.Entities.Add(dtx);
                    break;

                case PointEnt pt:
                    var dpt = new netDxf.Entities.Point(new Vector2(pt.Position.X, pt.Position.Y));
                    ApplyStyle(dpt, pt); dxf.Entities.Add(dpt);
                    break;

                case HatchEnt h:
                    var paths = new List<HatchBoundaryPath>();
                    foreach (var l in h.Loops.Where(x => x.Count >= 3))
                    {
                        var boundaryPoly = new Polyline2D(l.Select(p => new Vector2(p.X, p.Y)), true);
                        var hp = new HatchBoundaryPath(new[] { new HatchBoundaryPath.Polyline(boundaryPoly) });
                        paths.Add(hp);
                    }
                    if (paths.Count > 0)
                    {
                        var dh = new Hatch(HatchPattern.Solid, paths, false);
                        ApplyStyle(dh, h); dxf.Entities.Add(dh);
                    }
                    break;
            }
        }

        dxf.Save(path);
        doc.FilePath = path;
        doc.Modified = false;
    }
}
