using System.Windows;
using System.Windows.Media;
using AnCad.Model;

namespace AnCad.Commands;

/// <summary>Vẽ đường cong mượt Spline (Catmull-Rom) qua các điểm chỉ định.</summary>
public sealed class SplineCommand : CadCommand
{
    public override string Name => "SPLINE";
    readonly List<Point> _pts = new();
    public override bool UseOrtho => false;
    public override void Start() => Prompt("Điểm đầu của Spline:");
    public override void OnPoint(Point p) { _pts.Add(p); Prompt("Điểm tiếp theo (Enter để kết thúc):"); }
    public override void OnEnter()
    {
        if (_pts.Count >= 2) Commit(() => D.Add(new PolylineEnt(Smooth(_pts), false)));
        Finish();
    }
    static List<Point> Smooth(List<Point> pts)
    {
        if (pts.Count < 3) return pts.ToList();
        var res = new List<Point>();
        for (int i = 0; i < pts.Count - 1; i++)
        {
            var p0 = pts[Math.Max(0, i - 1)];
            var p1 = pts[i];
            var p2 = pts[i + 1];
            var p3 = pts[Math.Min(pts.Count - 1, i + 2)];
            const int segs = 12;
            for (int k = 0; k < segs; k++)
            {
                double t = k / (double)segs, t2 = t * t, t3 = t2 * t;
                double x = 0.5 * ((2 * p1.X) + (-p0.X + p2.X) * t + (2 * p0.X - 5 * p1.X + 4 * p2.X - p3.X) * t2 + (-p0.X + 3 * p1.X - 3 * p2.X + p3.X) * t3);
                double y = 0.5 * ((2 * p1.Y) + (-p0.Y + p2.Y) * t + (2 * p0.Y - 5 * p1.Y + 4 * p2.Y - p3.Y) * t2 + (-p0.Y + 3 * p1.Y - 3 * p2.Y + p3.Y) * t3);
                res.Add(new Point(x, y));
            }
        }
        res.Add(pts[^1]);
        return res;
    }
    public override void Preview(DrawingContext dc, ViewXf v, Point cur)
    {
        if (_pts.Count == 0) return;
        new PolylineEnt(Smooth(_pts.Append(cur).ToList()), false).Render(dc, v, PPen, null);
    }
}

/// <summary>Cắt xén (TRIM) đoạn thẳng tại giao điểm gần nhất với các đối tượng khác.</summary>
public sealed class TrimCommand : CadCommand
{
    public override string Name => "TRIM";
    public override bool UseSnap => false;
    public override bool UseOrtho => false;
    public override void Start() => Prompt("Nhấp vào phần đoạn thẳng cần cắt bỏ (Enter để kết thúc):");

    public override void OnPoint(Point click)
    {
        var hit = C.HitTest(click, 10);
        if (hit is not LineEnt ln || D.IsLocked(ln)) { C.Log("Chỉ hỗ trợ cắt trực tiếp trên Đoạn thẳng (hoặc Phá vỡ đa tuyến bằng lệnh X trước)."); return; }

        var cuts = new List<double>();
        var d = ln.P2 - ln.P1;
        double len2 = d.LengthSquared;
        if (len2 < 1e-12) return;

        foreach (var other in D.Entities)
        {
            if (ReferenceEquals(other, ln) || !D.IsVisible(other)) continue;
            if (!other.Bounds.IntersectsWith(ln.Bounds)) continue;
            foreach (var (pts, closed) in other.Tessellate())
            {
                int n = pts.Count;
                int segs = closed ? n : n - 1;
                for (int i = 0; i < segs; i++)
                {
                    var inter = Geo2.SegSegIntersection(ln.P1, ln.P2, pts[i], pts[(i + 1) % n]);
                    if (inter.HasValue)
                    {
                        double t = ((inter.Value.X - ln.P1.X) * d.X + (inter.Value.Y - ln.P1.Y) * d.Y) / len2;
                        if (t > 1e-4 && t < 1 - 1e-4) cuts.Add(t);
                    }
                }
            }
        }
        if (cuts.Count == 0) { C.Log("Không tìm thấy giao điểm cắt."); return; }

        cuts.Add(0); cuts.Add(1); cuts.Sort();
        double tClick = Math.Clamp(((click.X - ln.P1.X) * d.X + (click.Y - ln.P1.Y) * d.Y) / len2, 0, 1);

        int idx = 0;
        for (int i = 0; i < cuts.Count - 1; i++)
            if (tClick >= cuts[i] && tClick <= cuts[i + 1]) { idx = i; break; }

        Commit(() =>
        {
            int pos = D.Entities.IndexOf(ln);
            if (pos < 0) return;
            D.Entities.RemoveAt(pos);
            if (cuts[idx] > 1e-4)
                D.Entities.Add(new LineEnt(ln.P1, ln.P1 + d * cuts[idx]) { Layer = ln.Layer, Color = ln.Color, LineWeight = ln.LineWeight });
            if (cuts[idx + 1] < 1 - 1e-4)
                D.Entities.Add(new LineEnt(ln.P1 + d * cuts[idx + 1], ln.P2) { Layer = ln.Layer, Color = ln.Color, LineWeight = ln.LineWeight });
        });
    }
}

/// <summary>Kéo dài (EXTEND) đầu đoạn thẳng gần điểm nhấp tới đối tượng cắt gần nhất.</summary>
public sealed class ExtendCommand : CadCommand
{
    public override string Name => "EXTEND";
    public override bool UseSnap => false;
    public override bool UseOrtho => false;
    public override void Start() => Prompt("Nhấp gần đầu đoạn thẳng cần kéo dài (Enter để kết thúc):");

    public override void OnPoint(Point click)
    {
        var hit = C.HitTest(click, 10);
        if (hit is not LineEnt ln || D.IsLocked(ln)) { C.Log("Chọn gần một đầu của Đoạn thẳng cần kéo dài."); return; }

        bool extendEnd = (click - ln.P2).Length < (click - ln.P1).Length;
        Point origin = extendEnd ? ln.P2 : ln.P1;
        Vector dir = extendEnd ? (ln.P2 - ln.P1) : (ln.P1 - ln.P2);
        if (dir.Length < 1e-12) return;
        dir.Normalize();

        double bestDist = double.MaxValue;
        Point? bestHit = null;

        foreach (var other in D.Entities)
        {
            if (ReferenceEquals(other, ln) || !D.IsVisible(other)) continue;
            foreach (var (pts, closed) in other.Tessellate())
            {
                int n = pts.Count;
                int segs = closed ? n : n - 1;
                for (int i = 0; i < segs; i++)
                {
                    var a = pts[i]; var b = pts[(i + 1) % n];
                    var s = b - a;
                    double denom = Geo2.Cross(dir, s);
                    if (Math.Abs(denom) < 1e-12) continue;
                    var ao = a - origin;
                    double t = Geo2.Cross(ao, s) / denom;
                    double u = Geo2.Cross(ao, dir) / denom;
                    if (t > 1e-5 && u >= -1e-6 && u <= 1 + 1e-6 && t < bestDist)
                    {
                        bestDist = t;
                        bestHit = origin + dir * t;
                    }
                }
            }
        }

        if (!bestHit.HasValue) { C.Log("Không tìm thấy biên chặn để kéo dài."); return; }
        Commit(() =>
        {
            if (extendEnd) ln.P2 = bestHit.Value; else ln.P1 = bestHit.Value;
            ln.InvalidateBounds();
        });
    }
}

/// <summary>Bo góc (FILLET) giữa 2 đoạn thẳng (R=0 nối góc vuông sắc, R>0 tạo cung bo tròn).</summary>
public sealed class FilletCommand : CadCommand
{
    public override string Name => "FILLET";
    static double _radius = 0;
    LineEnt _l1; Point _p1Click;
    public override bool UseSnap => false;
    public override void Start() => Prompt($"Chọn đoạn thẳng thứ nhất hoặc nhập bán kính [R={_radius.ToString("0.##", Inv)}]:");

    public override bool OnText(string t)
    {
        if (Num(t, out var r) && r >= 0) { _radius = r; Prompt($"Đã đặt R = {_radius.ToString("0.##", Inv)}. Chọn đoạn thẳng thứ nhất:"); return true; }
        return false;
    }

    public override void OnPoint(Point click)
    {
        var hit = C.HitTest(click, 10) as LineEnt;
        if (hit == null || D.IsLocked(hit)) { C.Log("Vui lòng chọn Đoạn thẳng hợp lệ."); return; }
        if (_l1 == null) { _l1 = hit; _p1Click = click; Prompt("Chọn đoạn thẳng thứ hai:"); return; }
        if (ReferenceEquals(_l1, hit)) return;

        var d1 = _l1.P2 - _l1.P1; var d2 = hit.P2 - hit.P1;
        double denom = Geo2.Cross(d1, d2);
        if (Math.Abs(denom) < 1e-9) { C.Log("Hai đoạn thẳng song song."); Finish(); return; }
        double t1 = Geo2.Cross(hit.P1 - _l1.P1, d2) / denom;
        Point inter = _l1.P1 + d1 * t1;

        // Xác định đầu giữ lại (đầu gần điểm click hơn)
        Point keep1 = (_p1Click - _l1.P1).Length < (_p1Click - _l1.P2).Length ? _l1.P1 : _l1.P2;
        Point keep2 = (click - hit.P1).Length < (click - hit.P2).Length ? hit.P1 : hit.P2;

        Commit(() =>
        {
            if (_radius <= 1e-6)
            {
                if ((_p1Click - _l1.P1).Length < (_p1Click - _l1.P2).Length) _l1.P2 = inter; else _l1.P1 = inter;
                if ((click - hit.P1).Length < (click - hit.P2).Length) hit.P2 = inter; else hit.P1 = inter;
                _l1.InvalidateBounds(); hit.InvalidateBounds();
            }
            else
            {
                var u1 = keep1 - inter; var u2 = keep2 - inter;
                u1.Normalize(); u2.Normalize();
                double cosA = Math.Clamp(Vector.Multiply(u1, u2), -0.999999, 0.999999);
                double half = Math.Acos(cosA) / 2.0;
                double tanDist = _radius / Math.Tan(half);
                var tp1 = inter + u1 * tanDist;
                var tp2 = inter + u2 * tanDist;
                var bis = u1 + u2; bis.Normalize();
                var ctr = inter + bis * (_radius / Math.Sin(half));

                if ((_p1Click - _l1.P1).Length < (_p1Click - _l1.P2).Length) _l1.P2 = tp1; else _l1.P1 = tp1;
                if ((click - hit.P1).Length < (click - hit.P2).Length) hit.P2 = tp2; else hit.P1 = tp2;
                _l1.InvalidateBounds(); hit.InvalidateBounds();

                double a1 = Geo2.AngleDeg(ctr, tp1), a2 = Geo2.AngleDeg(ctr, tp2);
                double sw = Geo2.NormDeg(a2 - a1);
                var arc = sw <= 180 ? new ArcEnt(ctr, _radius, a1, a2) : new ArcEnt(ctr, _radius, a2, a1);
                arc.Layer = _l1.Layer; arc.Color = _l1.Color;
                D.Entities.Add(arc);
            }
        });
        Finish();
    }
}

/// <summary>Vát góc (CHAMFER) giữa 2 đoạn thẳng.</summary>
public sealed class ChamferCommand : CadCommand
{
    public override string Name => "CHAMFER";
    static double _dist = 2.0;
    LineEnt _l1; Point _p1Click;
    public override bool UseSnap => false;
    public override void Start() => Prompt($"Chọn đoạn thẳng thứ nhất hoặc nhập khoảng vát [D={_dist.ToString("0.##", Inv)}]:");

    public override bool OnText(string t)
    {
        if (Num(t, out var d) && d >= 0) { _dist = d; Prompt($"Đã đặt D = {_dist.ToString("0.##", Inv)}. Chọn đoạn thẳng thứ nhất:"); return true; }
        return false;
    }

    public override void OnPoint(Point click)
    {
        var hit = C.HitTest(click, 10) as LineEnt;
        if (hit == null || D.IsLocked(hit)) { C.Log("Vui lòng chọn Đoạn thẳng hợp lệ."); return; }
        if (_l1 == null) { _l1 = hit; _p1Click = click; Prompt("Chọn đoạn thẳng thứ hai:"); return; }
        if (ReferenceEquals(_l1, hit)) return;

        var d1 = _l1.P2 - _l1.P1; var d2 = hit.P2 - hit.P1;
        double denom = Geo2.Cross(d1, d2);
        if (Math.Abs(denom) < 1e-9) { C.Log("Hai đoạn thẳng song song."); Finish(); return; }
        double t1 = Geo2.Cross(hit.P1 - _l1.P1, d2) / denom;
        Point inter = _l1.P1 + d1 * t1;
        Point keep1 = (_p1Click - _l1.P1).Length < (_p1Click - _l1.P2).Length ? _l1.P1 : _l1.P2;
        Point keep2 = (click - hit.P1).Length < (click - hit.P2).Length ? hit.P1 : hit.P2;
        var u1 = keep1 - inter; var u2 = keep2 - inter;
        u1.Normalize(); u2.Normalize();
        var cp1 = inter + u1 * _dist;
        var cp2 = inter + u2 * _dist;

        Commit(() =>
        {
            if ((_p1Click - _l1.P1).Length < (_p1Click - _l1.P2).Length) _l1.P2 = cp1; else _l1.P1 = cp1;
            if ((click - hit.P1).Length < (click - hit.P2).Length) hit.P2 = cp2; else hit.P1 = cp2;
            _l1.InvalidateBounds(); hit.InvalidateBounds();
            if (_dist > 1e-6) D.Entities.Add(new LineEnt(cp1, cp2) { Layer = _l1.Layer, Color = _l1.Color });
        });
        Finish();
    }
}

/// <summary>Sao chép dãy chữ nhật (ARRAY).</summary>
public sealed class ArrayCommand : SelectCommand
{
    public override string Name => "ARRAY";
    protected override void AfterSelect()
    {
        var r = C.AskFields?.Invoke("Sao chép dãy (Rectangular Array)",
            new[] { "Số hàng (Rows)", "Số cột (Columns)", "Khoảng cách cột (ΔX)", "Khoảng cách hàng (ΔY)" },
            new[] { "2", "3", "10", "10" });
        if (r == null) { Finish(); return; }
        int rows = int.TryParse(r[0], out var rw) ? Math.Clamp(rw, 1, 50) : 1;
        int cols = int.TryParse(r[1], out var cl) ? Math.Clamp(cl, 1, 50) : 1;
        Num(r[2], out var dx); Num(r[3], out var dy);

        Commit(() =>
        {
            for (int i = 0; i < rows; i++)
                for (int j = 0; j < cols; j++)
                {
                    if (i == 0 && j == 0) continue;
                    var v = new Vector(j * dx, i * dy);
                    foreach (var e in Sel) { var copy = e.Clone(); copy.Move(v); D.Entities.Add(copy); }
                }
        });
        C.Log($"Đã tạo dãy {rows}×{cols} từ {Sel.Count} đối tượng.");
        Finish();
    }
}

/// <summary>Cô lập lớp (LAYISO) — chỉ giữ hiện các lớp của đối tượng đang chọn.</summary>
public sealed class LayIsoCommand : SelectCommand
{
    public override string Name => "LAYISO";
    protected override string SelectPrompt => "Chọn đối tượng thuộc lớp muốn giữ lại (cô lập):";
    protected override void AfterSelect()
    {
        var keep = new HashSet<string>(Sel.Select(e => e.Layer), StringComparer.OrdinalIgnoreCase);
        Commit(() =>
        {
            foreach (var l in D.Layers) l.Visible = keep.Contains(l.Name);
        });
        C.Log($"Đã cô lập {keep.Count} lớp. Gõ LAYUNISO để hiện lại tất cả.");
        C.ClearSelection();
        Finish();
    }
}

/// <summary>Hiện lại toàn bộ các lớp (LAYUNISO).</summary>
public sealed class LayUnIsoCommand : CadCommand
{
    public override string Name => "LAYUNISO";
    public override void Start()
    {
        Commit(() => { foreach (var l in D.Layers) l.Visible = true; });
        C.Log("Đã bật hiển thị toàn bộ các lớp.");
        Finish();
    }
}
