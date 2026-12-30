using System.Windows;
using System.Windows.Media;

namespace AnCad.Model;

/// <summary>Phép biến đổi giữa tọa độ thế giới (bản vẽ, trục Y hướng lên) và màn hình.</summary>
public struct ViewXf
{
    public double Scale;   // pixel / đơn vị bản vẽ
    public double Tx, Ty;  // dịch chuyển (pixel)

    public Point ToScreen(Point w) => new(w.X * Scale + Tx, -w.Y * Scale + Ty);
    public Point ToWorld(Point s) => new((s.X - Tx) / Scale, -(s.Y - Ty) / Scale);
    public double Len(double worldLen) => worldLen * Scale;
}

public enum SnapKind { End, Mid, Center, Quadrant, Node, Insert, Intersection, Perpendicular, Nearest }

public readonly record struct SnapPoint(Point P, SnapKind Kind);

public abstract class Entity
{
    Rect? _cachedBounds;

    public string Layer { get; set; } = "0";
    /// <summary>null = Theo lớp (ByLayer).</summary>
    public Color? Color { get; set; }
    /// <summary>Độ dày nét (mm); 0 = theo lớp/mặc định.</summary>
    public double LineWeight { get; set; }

    public abstract string TypeName { get; }
    protected abstract Rect ComputeBounds();
    public Rect Bounds => _cachedBounds ??= ComputeBounds();
    public void InvalidateBounds() => _cachedBounds = null;

    public abstract Entity CloneCore();
    public Entity Clone()
    {
        var e = CloneCore();
        e.Layer = Layer; e.Color = Color; e.LineWeight = LineWeight;
        return e;
    }

    /// <summary>Biến đổi hình học bằng hàm ánh xạ điểm. scaleFactor dùng cho bán kính/chiều cao chữ, rotDeg cho góc.</summary>
    public void Transform(Func<Point, Point> f, double scaleFactor, double rotDeg, bool mirror = false)
    {
        TransformCore(f, scaleFactor, rotDeg, mirror);
        InvalidateBounds();
    }
    protected abstract void TransformCore(Func<Point, Point> f, double scaleFactor, double rotDeg, bool mirror);
    public abstract double DistanceTo(Point p);
    public abstract IEnumerable<SnapPoint> SnapPoints();
    public abstract void Render(DrawingContext dc, ViewXf v, Pen pen, Brush fill);

    /// <summary>Gộp nét vẽ vào StreamGeometry chung theo bút (Pen) để giảm số lệnh vẽ WPF xuống O(số bút).</summary>
    public virtual bool AppendTo(StreamGeometryContext ctx, ViewXf v) => false;

    /// <summary>Các đường gấp khúc xấp xỉ hình học (dùng cho xuất KML, chọn bằng cửa sổ...).</summary>
    public abstract IEnumerable<(List<Point> Pts, bool Closed)> Tessellate();

    public virtual bool InsideRect(Rect r) => r.Contains(Bounds.TopLeft) && r.Contains(Bounds.BottomRight);

    public virtual bool CrossesRect(Rect r)
    {
        if (!r.IntersectsWith(Bounds)) return false;
        if (InsideRect(r)) return true;
        foreach (var (pts, closed) in Tessellate())
        {
            int n = pts.Count;
            for (int i = 0; i < n - 1 + (closed ? 1 : 0); i++)
                if (Geo2.SegmentIntersectsRect(pts[i], pts[(i + 1) % n], r)) return true;
        }
        return false;
    }

    public void Move(Vector d) => Transform(p => p + d, 1, 0);
}

public static class Geo2
{
    public static double DistPointSeg(Point p, Point a, Point b)
    {
        Vector ab = b - a, ap = p - a;
        double len2 = ab.LengthSquared;
        if (len2 < 1e-24) return ap.Length;
        double t = Math.Clamp((ap.X * ab.X + ap.Y * ab.Y) / len2, 0, 1);
        return (p - (a + ab * t)).Length;
    }

    public static bool SegmentIntersectsRect(Point a, Point b, Rect r)
    {
        if (r.Contains(a) || r.Contains(b)) return true;
        var c = new[] { r.TopLeft, r.TopRight, r.BottomRight, r.BottomLeft };
        for (int i = 0; i < 4; i++)
            if (SegSeg(a, b, c[i], c[(i + 1) % 4])) return true;
        return false;
    }

    public static bool SegSeg(Point p1, Point p2, Point p3, Point p4)
    {
        double d1 = Cross(p4 - p3, p1 - p3), d2 = Cross(p4 - p3, p2 - p3);
        double d3 = Cross(p2 - p1, p3 - p1), d4 = Cross(p2 - p1, p4 - p1);
        return ((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) && ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0));
    }

    public static double Cross(Vector a, Vector b) => a.X * b.Y - a.Y * b.X;

    public static Rect BoundsOf(IEnumerable<Point> pts)
    {
        double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
        foreach (var p in pts)
        {
            if (p.X < x0) x0 = p.X; if (p.Y < y0) y0 = p.Y;
            if (p.X > x1) x1 = p.X; if (p.Y > y1) y1 = p.Y;
        }
        if (x0 > x1) return Rect.Empty;
        return new Rect(new Point(x0, y0), new Point(x1, y1));
    }

    public static double NormDeg(double a)
    {
        a %= 360; if (a < 0) a += 360; return a;
    }

    public static double AngleDeg(Point from, Point to) => NormDeg(Math.Atan2(to.Y - from.Y, to.X - from.X) * 180 / Math.PI);

    public static Point Polar(Point c, double r, double deg)
    {
        double a = deg * Math.PI / 180;
        return new Point(c.X + r * Math.Cos(a), c.Y + r * Math.Sin(a));
    }

    /// <summary>Diện tích có dấu (công thức Gauss).</summary>
    public static double SignedArea(IList<Point> pts)
    {
        double s = 0;
        for (int i = 0, n = pts.Count; i < n; i++)
        {
            var a = pts[i]; var b = pts[(i + 1) % n];
            s += a.X * b.Y - b.X * a.Y;
        }
        return s / 2;
    }

    public static Point Centroid(IList<Point> pts)
    {
        double a = SignedArea(pts);
        if (Math.Abs(a) < 1e-12) return new Point(pts.Average(p => p.X), pts.Average(p => p.Y));
        double cx = 0, cy = 0;
        for (int i = 0, n = pts.Count; i < n; i++)
        {
            var p = pts[i]; var q = pts[(i + 1) % n];
            double f = p.X * q.Y - q.X * p.Y;
            cx += (p.X + q.X) * f; cy += (p.Y + q.Y) * f;
        }
        return new Point(cx / (6 * a), cy / (6 * a));
    }

    public static double Perimeter(IList<Point> pts, bool closed)
    {
        double s = 0;
        for (int i = 0; i < pts.Count - 1; i++) s += (pts[i + 1] - pts[i]).Length;
        if (closed && pts.Count > 2) s += (pts[0] - pts[^1]).Length;
        return s;
    }

    /// <summary>Đường tròn qua 3 điểm.</summary>
    public static bool Circle3P(Point a, Point b, Point c, out Point center, out double r)
    {
        double d = 2 * (a.X * (b.Y - c.Y) + b.X * (c.Y - a.Y) + c.X * (a.Y - b.Y));
        center = default; r = 0;
        if (Math.Abs(d) < 1e-12) return false;
        double a2 = a.X * a.X + a.Y * a.Y, b2 = b.X * b.X + b.Y * b.Y, c2 = c.X * c.X + c.Y * c.Y;
        center = new Point((a2 * (b.Y - c.Y) + b2 * (c.Y - a.Y) + c2 * (a.Y - b.Y)) / d,
                           (a2 * (c.X - b.X) + b2 * (a.X - c.X) + c2 * (b.X - a.X)) / d);
        r = (a - center).Length;
        return true;
    }

    /// <summary>Phương vị (độ) theo quy ước trắc địa: từ hướng Bắc, theo chiều kim đồng hồ.</summary>
    public static double Azimuth(Point from, Point to) => NormDeg(90 - AngleDeg(from, to));

    /// <summary>Giao điểm chính xác giữa hai đoạn thẳng (nếu có).</summary>
    public static Point? SegSegIntersection(Point p1, Point p2, Point p3, Point p4)
    {
        var r = p2 - p1; var s = p4 - p3;
        double denom = Cross(r, s);
        if (Math.Abs(denom) < 1e-12) return null;
        var qp = p3 - p1;
        double t = Cross(qp, s) / denom;
        double u = Cross(qp, r) / denom;
        if (t >= -1e-9 && t <= 1 + 1e-9 && u >= -1e-9 && u <= 1 + 1e-9)
            return p1 + r * Math.Clamp(t, 0, 1);
        return null;
    }

    /// <summary>Hình chiếu điểm p lên đoạn thẳng ab (clamp=true cho Nearest, clamp=false cho Perpendicular).</summary>
    public static Point? ProjectPointSeg(Point p, Point a, Point b, bool clamp)
    {
        var ab = b - a;
        double len2 = ab.LengthSquared;
        if (len2 < 1e-18) return null;
        double t = ((p.X - a.X) * ab.X + (p.Y - a.Y) * ab.Y) / len2;
        if (clamp) t = Math.Clamp(t, 0, 1);
        else if (t < 0 || t > 1) return null;
        return a + ab * t;
    }
}

// ===================================================================================
public sealed class LineEnt : Entity
{
    public Point P1 { get; set; }
    public Point P2 { get; set; }
    public LineEnt() { }
    public LineEnt(Point a, Point b) { P1 = a; P2 = b; }
    public override string TypeName => "Đoạn thẳng";
    public double Length => (P2 - P1).Length;
    protected override Rect ComputeBounds() => new(P1, P2);
    public override Entity CloneCore() => new LineEnt(P1, P2);
    protected override void TransformCore(Func<Point, Point> f, double s, double r, bool m) { P1 = f(P1); P2 = f(P2); }
    public override double DistanceTo(Point p) => Geo2.DistPointSeg(p, P1, P2);
    public override IEnumerable<SnapPoint> SnapPoints()
    {
        yield return new(P1, SnapKind.End); yield return new(P2, SnapKind.End);
        yield return new(new Point((P1.X + P2.X) / 2, (P1.Y + P2.Y) / 2), SnapKind.Mid);
    }
    public override void Render(DrawingContext dc, ViewXf v, Pen pen, Brush fill) => dc.DrawLine(pen, v.ToScreen(P1), v.ToScreen(P2));
    public override bool AppendTo(StreamGeometryContext ctx, ViewXf v)
    {
        ctx.BeginFigure(v.ToScreen(P1), false, false);
        ctx.LineTo(v.ToScreen(P2), true, false);
        return true;
    }
    public override IEnumerable<(List<Point>, bool)> Tessellate() { yield return (new List<Point> { P1, P2 }, false); }
}

public sealed class PolylineEnt : Entity
{
    public List<Point> Points { get; set; } = new();
    public bool Closed { get; set; }
    public PolylineEnt() { }
    public PolylineEnt(IEnumerable<Point> pts, bool closed) { Points = pts.ToList(); Closed = closed; }
    public override string TypeName => "Đa tuyến";
    public double Length => Geo2.Perimeter(Points, Closed);
    public double Area => Closed ? Math.Abs(Geo2.SignedArea(Points)) : 0;
    protected override Rect ComputeBounds() => Geo2.BoundsOf(Points);
    public override Entity CloneCore() => new PolylineEnt(Points, Closed);
    protected override void TransformCore(Func<Point, Point> f, double s, double r, bool m) { for (int i = 0; i < Points.Count; i++) Points[i] = f(Points[i]); }
    public override double DistanceTo(Point p)
    {
        double d = double.MaxValue; int n = Points.Count;
        if (n == 1) return (p - Points[0]).Length;
        for (int i = 0; i < n - 1; i++) d = Math.Min(d, Geo2.DistPointSeg(p, Points[i], Points[i + 1]));
        if (Closed && n > 2) d = Math.Min(d, Geo2.DistPointSeg(p, Points[^1], Points[0]));
        return d;
    }
    public override IEnumerable<SnapPoint> SnapPoints()
    {
        int n = Points.Count;
        for (int i = 0; i < n; i++)
        {
            yield return new(Points[i], SnapKind.End);
            if (i < n - 1 || (Closed && n > 2))
            {
                var q = Points[(i + 1) % n];
                yield return new(new Point((Points[i].X + q.X) / 2, (Points[i].Y + q.Y) / 2), SnapKind.Mid);
            }
        }
    }
    public override void Render(DrawingContext dc, ViewXf v, Pen pen, Brush fill)
    {
        int n = Points.Count;
        if (n < 2) return;
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            var prev = v.ToScreen(Points[0]);
            ctx.BeginFigure(prev, fill != null && Closed, Closed);
            // Bỏ qua các đỉnh cách nhau < 0.75px trên màn hình khi phóng nhỏ file nặng
            for (int i = 1; i < n; i++)
            {
                var cur = v.ToScreen(Points[i]);
                if (i == n - 1 || Math.Abs(cur.X - prev.X) + Math.Abs(cur.Y - prev.Y) >= 0.75)
                {
                    ctx.LineTo(cur, true, false);
                    prev = cur;
                }
            }
        }
        g.Freeze();
        dc.DrawGeometry(Closed ? fill : null, pen, g);
    }
    public override bool AppendTo(StreamGeometryContext ctx, ViewXf v)
    {
        int n = Points.Count;
        if (n < 2) return true;
        var prev = v.ToScreen(Points[0]);
        ctx.BeginFigure(prev, false, Closed);
        for (int i = 1; i < n; i++)
        {
            var cur = v.ToScreen(Points[i]);
            if (i == n - 1 || Math.Abs(cur.X - prev.X) + Math.Abs(cur.Y - prev.Y) >= 0.75)
            {
                ctx.LineTo(cur, true, false);
                prev = cur;
            }
        }
        return true;
    }
    public override IEnumerable<(List<Point>, bool)> Tessellate() { yield return (Points, Closed); }
}

public sealed class CircleEnt : Entity
{
    public Point Center { get; set; }
    public double Radius { get; set; }
    public CircleEnt() { }
    public CircleEnt(Point c, double r) { Center = c; Radius = r; }
    public override string TypeName => "Đường tròn";
    protected override Rect ComputeBounds() => new(Center.X - Radius, Center.Y - Radius, 2 * Radius, 2 * Radius);
    public override Entity CloneCore() => new CircleEnt(Center, Radius);
    protected override void TransformCore(Func<Point, Point> f, double s, double r, bool m) { Center = f(Center); Radius *= s; }
    public override double DistanceTo(Point p) => Math.Abs((p - Center).Length - Radius);
    public override IEnumerable<SnapPoint> SnapPoints()
    {
        yield return new(Center, SnapKind.Center);
        for (int a = 0; a < 360; a += 90) yield return new(Geo2.Polar(Center, Radius, a), SnapKind.Quadrant);
    }
    public override void Render(DrawingContext dc, ViewXf v, Pen pen, Brush fill)
    {
        double r = v.Len(Radius);
        dc.DrawEllipse(null, pen, v.ToScreen(Center), r, r);
    }
    public override bool AppendTo(StreamGeometryContext ctx, ViewXf v)
    {
        double r = v.Len(Radius);
        var c = v.ToScreen(Center);
        if (r < 0.5)
        {
            ctx.BeginFigure(new Point(c.X - 0.5, c.Y), false, false);
            ctx.LineTo(new Point(c.X + 0.5, c.Y), true, false);
            return true;
        }
        var p0 = new Point(c.X - r, c.Y);
        var p1 = new Point(c.X + r, c.Y);
        var sz = new Size(r, r);
        ctx.BeginFigure(p0, false, true);
        ctx.ArcTo(p1, sz, 0, false, SweepDirection.Clockwise, true, false);
        ctx.ArcTo(p0, sz, 0, false, SweepDirection.Clockwise, true, false);
        return true;
    }
    public override IEnumerable<(List<Point> Pts, bool Closed)> Tessellate()
    {
        var pts = new List<Point>();
        for (int i = 0; i < 72; i++) pts.Add(Geo2.Polar(Center, Radius, i * 5));
        yield return (pts, true);
    }
}

public sealed class ArcEnt : Entity
{
    public Point Center { get; set; }
    public double Radius { get; set; }
    /// <summary>Góc đầu/cuối (độ), ngược chiều kim đồng hồ.</summary>
    public double StartAngle { get; set; }
    public double EndAngle { get; set; }
    public ArcEnt() { }
    public ArcEnt(Point c, double r, double a0, double a1) { Center = c; Radius = r; StartAngle = Geo2.NormDeg(a0); EndAngle = Geo2.NormDeg(a1); }
    public override string TypeName => "Cung tròn";
    public double Sweep { get { double s = Geo2.NormDeg(EndAngle - StartAngle); return s == 0 ? 360 : s; } }
    public Point StartPoint => Geo2.Polar(Center, Radius, StartAngle);
    public Point EndPoint => Geo2.Polar(Center, Radius, EndAngle);
    protected override Rect ComputeBounds() => Geo2.BoundsOf(Tessellate().First().Pts);
    public override Entity CloneCore() => new ArcEnt(Center, Radius, StartAngle, EndAngle);
    protected override void TransformCore(Func<Point, Point> f, double s, double r, bool m)
    {
        var sp = f(StartPoint); var ep = f(EndPoint);
        Center = f(Center); Radius *= s;
        if (m) { StartAngle = Geo2.AngleDeg(Center, ep); EndAngle = Geo2.AngleDeg(Center, sp); }
        else { StartAngle = Geo2.AngleDeg(Center, sp); EndAngle = Geo2.AngleDeg(Center, ep); }
    }
    bool AngleOn(double a) => Geo2.NormDeg(a - StartAngle) <= Sweep;
    public override double DistanceTo(Point p)
    {
        double a = Geo2.AngleDeg(Center, p);
        if (AngleOn(a)) return Math.Abs((p - Center).Length - Radius);
        return Math.Min((p - StartPoint).Length, (p - EndPoint).Length);
    }
    public override IEnumerable<SnapPoint> SnapPoints()
    {
        yield return new(StartPoint, SnapKind.End); yield return new(EndPoint, SnapKind.End);
        yield return new(Geo2.Polar(Center, Radius, StartAngle + Sweep / 2), SnapKind.Mid);
        yield return new(Center, SnapKind.Center);
    }
    public override void Render(DrawingContext dc, ViewXf v, Pen pen, Brush fill)
    {
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(v.ToScreen(StartPoint), false, false);
            double r = v.Len(Radius);
            ctx.ArcTo(v.ToScreen(EndPoint), new Size(r, r), 0, Sweep > 180, SweepDirection.Counterclockwise, true, false);
        }
        g.Freeze();
        dc.DrawGeometry(null, pen, g);
    }
    public override bool AppendTo(StreamGeometryContext ctx, ViewXf v)
    {
        double r = v.Len(Radius);
        if (r < 0.3) return true;
        ctx.BeginFigure(v.ToScreen(StartPoint), false, false);
        ctx.ArcTo(v.ToScreen(EndPoint), new Size(r, r), 0, Sweep > 180, SweepDirection.Counterclockwise, true, false);
        return true;
    }
    public override IEnumerable<(List<Point> Pts, bool Closed)> Tessellate()
    {
        int n = Math.Max(4, (int)Math.Ceiling(Sweep / 4));
        var pts = new List<Point>(n + 1);
        for (int i = 0; i <= n; i++) pts.Add(Geo2.Polar(Center, Radius, StartAngle + Sweep * i / n));
        yield return (pts, false);
    }
}

public enum TextAlign { Left, Center, Right }

public sealed class TextEnt : Entity
{
    string _text = "";
    string _fontName = "Arial";
    string _cachedDisplay;
    Typeface _cachedTypeface;

    public Point Position { get; set; }
    public string Text
    {
        get => _text;
        set { if (_text != value) { _text = value ?? ""; _cachedDisplay = null; InvalidateBounds(); } }
    }
    public double Height { get; set; } = 2.5;
    public double Rotation { get; set; }
    public TextAlign Align { get; set; } = TextAlign.Left;
    /// <summary>true: điểm chèn là giữa theo chiều cao (middle).</summary>
    public bool VMiddle { get; set; }
    /// <summary>Tên font/style gốc của CAD (Arial, .VnTime, VNI-Times, vnsimli.shx...).</summary>
    public string FontName
    {
        get => _fontName;
        set { if (_fontName != value) { _fontName = value ?? "Arial"; _cachedDisplay = null; _cachedTypeface = null; InvalidateBounds(); } }
    }

    public TextEnt() { }
    public TextEnt(Point p, string text, double h, double rot = 0) { Position = p; Text = text; Height = h; Rotation = rot; }
    public override string TypeName => "Văn bản";

    string DisplayText => _cachedDisplay ??= Services.VnFontHelper.DecodeDisplayText(_text, _fontName);
    Typeface GetTypeface() => _cachedTypeface ??= Services.VnFontHelper.ResolveTypeface(_fontName);

    /// <summary>Ước lượng nhanh độ rộng chữ không cần cấp phát FormattedText (dùng cho Bounds).</summary>
    double FastWidth() => Math.Max(1, (DisplayText ?? "").Length) * Height * 0.65;

    FormattedText MakeFt(string text, double emHeight, Brush b) =>
        new(text ?? "", System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, GetTypeface(), Math.Max(emHeight, 0.0001), b, 1.0);

    Vector AlignOffset(double width)
    {
        double dx = Align switch { TextAlign.Center => -width / 2, TextAlign.Right => -width, _ => 0 };
        double dy = VMiddle ? -Height / 2 : 0;
        return new Vector(dx, dy);
    }

    public List<Point> Corners()
    {
        double w = FastWidth();
        var off = AlignOffset(w);
        var local = new[] { new Point(off.X, off.Y), new Point(off.X + w, off.Y), new Point(off.X + w, off.Y + Height), new Point(off.X, off.Y + Height) };
        double a = Rotation * Math.PI / 180, c = Math.Cos(a), s = Math.Sin(a);
        return local.Select(p => new Point(Position.X + p.X * c - p.Y * s, Position.Y + p.X * s + p.Y * c)).ToList();
    }

    protected override Rect ComputeBounds() => Geo2.BoundsOf(Corners());
    public override Entity CloneCore() => new TextEnt(Position, _text, Height, Rotation) { Align = Align, VMiddle = VMiddle, FontName = _fontName };
    protected override void TransformCore(Func<Point, Point> f, double s, double r, bool m)
    {
        Position = f(Position); Height *= s; Rotation = Geo2.NormDeg(Rotation + r);
        if (m) Rotation = Geo2.NormDeg(Rotation);
    }
    public override double DistanceTo(Point p)
    {
        var c = Corners();
        if (Geo2_PointInPoly(p, c)) return 0;
        double d = double.MaxValue;
        for (int i = 0; i < 4; i++) d = Math.Min(d, Geo2.DistPointSeg(p, c[i], c[(i + 1) % 4]));
        return d;
    }
    static bool Geo2_PointInPoly(Point p, IList<Point> poly)
    {
        bool inside = false;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
            if ((poly[i].Y > p.Y) != (poly[j].Y > p.Y) &&
                p.X < (poly[j].X - poly[i].X) * (p.Y - poly[i].Y) / (poly[j].Y - poly[i].Y) + poly[i].X) inside = !inside;
        return inside;
    }
    public override IEnumerable<SnapPoint> SnapPoints() { yield return new(Position, SnapKind.Insert); }
    public override void Render(DrawingContext dc, ViewXf v, Pen pen, Brush fill)
    {
        string txt = DisplayText;
        if (string.IsNullOrEmpty(txt)) return;
        double hPx = v.Len(Height);
        if (hPx < 2.2)
        {
            if (hPx > 0.6) { var c = Corners(); dc.DrawLine(pen, v.ToScreen(c[0]), v.ToScreen(c[1])); }
            return;
        }
        var ft = MakeFt(txt, hPx / 0.716, pen.Brush);
        double w = ft.WidthIncludingTrailingWhitespace / v.Scale;
        var off = AlignOffset(w);
        var sp = v.ToScreen(Position);
        if (Math.Abs(Rotation) < 1e-6)
        {
            dc.DrawText(ft, new Point(sp.X + off.X * v.Scale, sp.Y - off.Y * v.Scale - ft.Baseline));
        }
        else
        {
            dc.PushTransform(new TranslateTransform(sp.X, sp.Y));
            dc.PushTransform(new RotateTransform(-Rotation));
            dc.DrawText(ft, new Point(off.X * v.Scale, -off.Y * v.Scale - ft.Baseline));
            dc.Pop(); dc.Pop();
        }
    }
    public override IEnumerable<(List<Point>, bool)> Tessellate() { yield return (Corners(), true); }

    /// <summary>Chuyển chữ thành các đường viền (dùng khi xuất KML "Chuyển text thành polyline").</summary>
    public List<List<Point>> ToOutlines()
    {
        var ft = MakeFt(DisplayText, Height / 0.716, Brushes.Black);
        var geo = ft.BuildGeometry(new Point(0, 0));
        var flat = geo.GetFlattenedPathGeometry(Height * 0.01, ToleranceType.Absolute);
        double w = ft.WidthIncludingTrailingWhitespace;
        var off = AlignOffset(w);
        double a = Rotation * Math.PI / 180, c = Math.Cos(a), s = Math.Sin(a);
        var result = new List<List<Point>>();
        foreach (var fig in flat.Figures)
        {
            var pts = new List<Point>();
            void Add(Point q)
            {
                double lx = q.X + off.X, ly = (ft.Baseline - q.Y) + off.Y;
                pts.Add(new Point(Position.X + lx * c - ly * s, Position.Y + lx * s + ly * c));
            }
            Add(fig.StartPoint);
            foreach (var seg in fig.Segments)
            {
                if (seg is PolyLineSegment pl) foreach (var q in pl.Points) Add(q);
                else if (seg is LineSegment ls) Add(ls.Point);
            }
            if (pts.Count > 1) result.Add(pts);
        }
        return result;
    }
}

public sealed class PointEnt : Entity
{
    public Point Position { get; set; }
    public PointEnt() { }
    public PointEnt(Point p) { Position = p; }
    public override string TypeName => "Điểm";
    protected override Rect ComputeBounds() => new(Position, Position);
    public override Entity CloneCore() => new PointEnt(Position);
    protected override void TransformCore(Func<Point, Point> f, double s, double r, bool m) { Position = f(Position); }
    public override double DistanceTo(Point p) => (p - Position).Length;
    public override IEnumerable<SnapPoint> SnapPoints() { yield return new(Position, SnapKind.Node); }
    public override void Render(DrawingContext dc, ViewXf v, Pen pen, Brush fill)
    {
        var s = v.ToScreen(Position);
        dc.DrawLine(pen, new Point(s.X - 3, s.Y - 3), new Point(s.X + 3, s.Y + 3));
        dc.DrawLine(pen, new Point(s.X - 3, s.Y + 3), new Point(s.X + 3, s.Y - 3));
    }
    public override bool AppendTo(StreamGeometryContext ctx, ViewXf v)
    {
        var s = v.ToScreen(Position);
        ctx.BeginFigure(new Point(s.X - 3, s.Y - 3), false, false);
        ctx.LineTo(new Point(s.X + 3, s.Y + 3), true, false);
        ctx.BeginFigure(new Point(s.X - 3, s.Y + 3), false, false);
        ctx.LineTo(new Point(s.X + 3, s.Y - 3), true, false);
        return true;
    }
    public override IEnumerable<(List<Point>, bool)> Tessellate() { yield return (new List<Point> { Position }, false); }
}

/// <summary>Mặt tô đặc (Hatch SOLID) gồm một hoặc nhiều vòng biên.</summary>
public sealed class HatchEnt : Entity
{
    static readonly Dictionary<(Color, int), Brush> _brushCache = new();

    public List<List<Point>> Loops { get; set; } = new();
    public double Opacity { get; set; } = 0.35;
    public HatchEnt() { }
    public HatchEnt(IEnumerable<List<Point>> loops) { Loops = loops.Select(l => l.ToList()).ToList(); }
    public override string TypeName => "Mặt tô (Hatch)";
    protected override Rect ComputeBounds() => Geo2.BoundsOf(Loops.SelectMany(l => l));
    public override Entity CloneCore() => new HatchEnt(Loops) { Opacity = Opacity };
    protected override void TransformCore(Func<Point, Point> f, double s, double r, bool m)
    {
        foreach (var l in Loops) for (int i = 0; i < l.Count; i++) l[i] = f(l[i]);
    }
    public override double DistanceTo(Point p)
    {
        foreach (var l in Loops)
        {
            bool inside = false;
            for (int i = 0, j = l.Count - 1; i < l.Count; j = i++)
                if ((l[i].Y > p.Y) != (l[j].Y > p.Y) && p.X < (l[j].X - l[i].X) * (p.Y - l[i].Y) / (l[j].Y - l[i].Y) + l[i].X) inside = !inside;
            if (inside) return 0;
        }
        double d = double.MaxValue;
        foreach (var l in Loops) for (int i = 0; i < l.Count; i++) d = Math.Min(d, Geo2.DistPointSeg(p, l[i], l[(i + 1) % l.Count]));
        return d;
    }
    public override IEnumerable<SnapPoint> SnapPoints() { foreach (var l in Loops) foreach (var p in l) yield return new(p, SnapKind.End); }
    static Brush CachedBrush(Brush src, double opacity)
    {
        if (src is SolidColorBrush scb)
        {
            var key = (scb.Color, (int)Math.Round(opacity * 1000));
            if (!_brushCache.TryGetValue(key, out var b))
            {
                var nb = new SolidColorBrush(scb.Color) { Opacity = opacity };
                nb.Freeze();
                _brushCache[key] = b = nb;
            }
            return b;
        }
        var fb = src.Clone(); fb.Opacity = opacity; fb.Freeze();
        return fb;
    }
    public override void Render(DrawingContext dc, ViewXf v, Pen pen, Brush fill)
    {
        var g = new StreamGeometry { FillRule = FillRule.EvenOdd };
        using (var ctx = g.Open())
        {
            for (int li = 0; li < Loops.Count; li++)
            {
                var l = Loops[li];
                int n = l.Count;
                if (n < 3) continue;
                var prev = v.ToScreen(l[0]);
                ctx.BeginFigure(prev, true, true);
                for (int i = 1; i < n; i++)
                {
                    var cur = v.ToScreen(l[i]);
                    if (i == n - 1 || Math.Abs(cur.X - prev.X) + Math.Abs(cur.Y - prev.Y) >= 0.75)
                    {
                        ctx.LineTo(cur, false, false);
                        prev = cur;
                    }
                }
            }
        }
        g.Freeze();
        dc.DrawGeometry(CachedBrush(pen.Brush, Opacity), null, g);
    }
    public override IEnumerable<(List<Point>, bool)> Tessellate() { foreach (var l in Loops) yield return (l, true); }
}
