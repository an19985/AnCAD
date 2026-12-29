using System.Globalization;
using System.Windows;
using System.Windows.Media;
using AnCad.Controls;
using AnCad.Model;

namespace AnCad.Commands;

/// <summary>Lớp cơ sở cho mọi lệnh tương tác.</summary>
public abstract class CadCommand
{
    public CadCanvas C { get; set; }
    public CadDocument D => C.Doc;
    public abstract string Name { get; }
    public bool SelectPhase { get; set; }
    public virtual bool AllowEmptySelection => false;
    public virtual bool UseOrtho => true;
    public virtual bool UseSnap => true;
    public virtual bool UpdatesLastPoint => true;

    public virtual void Start() { }
    public virtual void OnPoint(Point p) { }
    public virtual bool OnText(string t) => false;
    public virtual void OnEnter() => Finish();
    public virtual void OnCancel() { }
    public virtual void OnSelectionDone(List<Entity> sel) { }
    public virtual void OnPicked(Entity e) { }
    public virtual void Preview(DrawingContext dc, ViewXf v, Point cur) { }
    public virtual IEnumerable<Point> TempSnapPoints() { yield break; }

    protected void Finish() => C.EndCommand(this);
    protected void Prompt(string p) => C.RaisePrompt(p);
    protected Pen PPen => CadCanvas.PreviewPenStatic;

    protected static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    protected static bool Num(string t, out double v) => double.TryParse(t.Replace(',', '.'), NumberStyles.Float, Inv, out v);
    protected static string F(double v, int d = 3) => v.ToString("N" + d, CultureInfo.GetCultureInfo("vi-VN"));

    protected void Line(DrawingContext dc, ViewXf v, Point a, Point b) => dc.DrawLine(PPen, v.ToScreen(a), v.ToScreen(b));

    protected void Commit(Action change)
    {
        D.BeginChange();
        change();
        D.EndChange();
    }

    protected Layer AnnoLayer(string name, Color c) => D.EnsureLayer(name, c);
}

/// <summary>Lệnh cần chọn đối tượng trước (dùng tập chọn sẵn nếu có).</summary>
public abstract class SelectCommand : CadCommand
{
    protected List<Entity> Sel = new();
    protected virtual string SelectPrompt => "Chọn đối tượng (Enter để kết thúc chọn):";
    public override void Start()
    {
        var pre = C.Selection.Where(e => !D.IsLocked(e)).ToList();
        if (pre.Count > 0 && UsePreselection) { OnSelectionDone(pre); return; }
        SelectPhase = true;
        Prompt(SelectPrompt);
    }
    protected virtual bool UsePreselection => true;
    public override void OnSelectionDone(List<Entity> sel) { Sel = sel; AfterSelect(); }
    protected abstract void AfterSelect();
}

// ================================ VẼ ================================
public sealed class LineCommand : CadCommand
{
    public override string Name => "LINE";
    Point? _last; Point? _first; readonly List<Entity> _made = new();
    public override void Start() => Prompt("Điểm đầu:");
    public override void OnPoint(Point p)
    {
        if (_last == null) { _first = _last = p; Prompt("Điểm tiếp theo hoặc [Đóng(C)/Hoàn tác(U)]:"); return; }
        var ln = new LineEnt(_last.Value, p);
        Commit(() => D.Add(ln));
        _made.Add(ln); _last = p;
    }
    public override bool OnText(string t)
    {
        t = t.ToUpperInvariant();
        if (t == "C" && _first.HasValue && _made.Count >= 2) { OnPoint(_first.Value); Finish(); return true; }
        if (t == "U" && _made.Count > 0)
        {
            var l = (LineEnt)_made[^1]; _made.RemoveAt(_made.Count - 1);
            D.Undo(); _last = l.P1; C.LastPoint = _last; return true;
        }
        return false;
    }
    public override void Preview(DrawingContext dc, ViewXf v, Point cur) { if (_last.HasValue) Line(dc, v, _last.Value, cur); }
}

public sealed class PlineCommand : CadCommand
{
    public override string Name => "PLINE";
    readonly List<Point> _pts = new();
    public override void Start() => Prompt("Điểm đầu:");
    public override void OnPoint(Point p)
    {
        _pts.Add(p);
        Prompt(_pts.Count < 3 ? "Điểm tiếp theo hoặc [Hoàn tác(U)] <Enter kết thúc>:" : "Điểm tiếp theo hoặc [Đóng(C)/Hoàn tác(U)] <Enter kết thúc>:");
    }
    public override bool OnText(string t)
    {
        t = t.ToUpperInvariant();
        if (t == "C" && _pts.Count >= 3) { Create(true); return true; }
        if (t == "U" && _pts.Count > 0) { _pts.RemoveAt(_pts.Count - 1); C.LastPoint = _pts.Count > 0 ? _pts[^1] : null; return true; }
        return false;
    }
    public override void OnEnter() => Create(false);
    void Create(bool closed)
    {
        if (_pts.Count >= 2) Commit(() => D.Add(new PolylineEnt(_pts, closed)));
        Finish();
    }
    public override IEnumerable<Point> TempSnapPoints() => _pts;
    public override void Preview(DrawingContext dc, ViewXf v, Point cur)
    {
        for (int i = 0; i < _pts.Count - 1; i++) Line(dc, v, _pts[i], _pts[i + 1]);
        if (_pts.Count > 0) Line(dc, v, _pts[^1], cur);
    }
}

public sealed class CircleCommand : CadCommand
{
    public override string Name => "CIRCLE";
    Point? _c;
    public override void Start() => Prompt("Tâm đường tròn:");
    public override void OnPoint(Point p)
    {
        if (_c == null) { _c = p; Prompt("Bán kính (nhập số hoặc chọn điểm):"); return; }
        Make((p - _c.Value).Length);
    }
    public override bool OnText(string t)
    {
        if (_c.HasValue && Num(t, out var r) && r > 0) { Make(r); return true; }
        return false;
    }
    void Make(double r) { if (r > 0) Commit(() => D.Add(new CircleEnt(_c.Value, r))); Finish(); }
    public override void Preview(DrawingContext dc, ViewXf v, Point cur)
    {
        if (_c == null) return;
        double r = v.Len((cur - _c.Value).Length);
        dc.DrawEllipse(null, PPen, v.ToScreen(_c.Value), r, r);
        Line(dc, v, _c.Value, cur);
    }
}

public sealed class ArcCommand : CadCommand
{
    public override string Name => "ARC";
    readonly List<Point> _p = new();
    public override void Start() => Prompt("Điểm đầu cung:");
    public override void OnPoint(Point p)
    {
        _p.Add(p);
        if (_p.Count == 1) Prompt("Điểm thứ hai trên cung:");
        else if (_p.Count == 2) Prompt("Điểm cuối cung:");
        else
        {
            var a = Make(_p[0], _p[1], _p[2]);
            if (a != null) Commit(() => D.Add(a));
            Finish();
        }
    }
    static ArcEnt Make(Point a, Point b, Point c)
    {
        if (!Geo2.Circle3P(a, b, c, out var ctr, out var r)) return null;
        double a0 = Geo2.AngleDeg(ctr, a), a1 = Geo2.AngleDeg(ctr, b), a2 = Geo2.AngleDeg(ctr, c);
        bool ccw = Geo2.NormDeg(a1 - a0) < Geo2.NormDeg(a2 - a0);
        return ccw ? new ArcEnt(ctr, r, a0, a2) : new ArcEnt(ctr, r, a2, a0);
    }
    public override void Preview(DrawingContext dc, ViewXf v, Point cur)
    {
        if (_p.Count == 1) Line(dc, v, _p[0], cur);
        if (_p.Count == 2) { var a = Make(_p[0], _p[1], cur); a?.Render(dc, v, PPen, null); }
    }
}

public sealed class RectCommand : CadCommand
{
    public override string Name => "RECTANG";
    Point? _a;
    public override bool UseOrtho => false;
    public override void Start() => Prompt("Góc thứ nhất:");
    public override void OnPoint(Point p)
    {
        if (_a == null) { _a = p; Prompt("Góc đối diện (hoặc @dài,rộng):"); return; }
        Commit(() => D.Add(new PolylineEnt(Corners(_a.Value, p), true)));
        Finish();
    }
    static List<Point> Corners(Point a, Point b) => new() { a, new Point(b.X, a.Y), b, new Point(a.X, b.Y) };
    public override void Preview(DrawingContext dc, ViewXf v, Point cur)
    {
        if (_a.HasValue) new PolylineEnt(Corners(_a.Value, cur), true).Render(dc, v, PPen, null);
    }
}

public sealed class PolygonCommand : CadCommand
{
    public override string Name => "POLYGON";
    int _n = 0; Point? _c;
    public override void Start() => Prompt("Số cạnh <6>:");
    public override bool OnText(string t)
    {
        if (_n == 0 && int.TryParse(t, out var n) && n >= 3 && n <= 1024) { _n = n; Prompt("Tâm đa giác:"); return true; }
        if (_c.HasValue && Num(t, out var r) && r > 0) { Make(Geo2.Polar(_c.Value, r, 90)); return true; }
        return false;
    }
    public override void OnEnter()
    {
        if (_n == 0) { _n = 6; Prompt("Tâm đa giác:"); } else Finish();
    }
    public override void OnPoint(Point p)
    {
        if (_n == 0) { _n = 6; }
        if (_c == null) { _c = p; Prompt("Bán kính đường tròn ngoại tiếp (điểm hoặc số):"); return; }
        Make(p);
    }
    List<Point> Pts(Point vtx)
    {
        double r = (vtx - _c.Value).Length, a0 = Geo2.AngleDeg(_c.Value, vtx);
        return Enumerable.Range(0, _n).Select(i => Geo2.Polar(_c.Value, r, a0 + 360.0 * i / _n)).ToList();
    }
    void Make(Point vtx) { Commit(() => D.Add(new PolylineEnt(Pts(vtx), true))); Finish(); }
    public override void Preview(DrawingContext dc, ViewXf v, Point cur)
    {
        if (_c.HasValue && _n >= 3) new PolylineEnt(Pts(cur), true).Render(dc, v, PPen, null);
    }
}

public sealed class TextCommand : CadCommand
{
    public override string Name => "TEXT";
    public override void Start() => Prompt("Điểm chèn văn bản:");
    public override void OnPoint(Point p)
    {
        var r = C.AskFields?.Invoke("Văn bản", new[] { "Nội dung", "Chiều cao chữ", "Góc xoay (độ)" },
            new[] { "", D.TextHeight.ToString(Inv), "0" });
        if (r != null && r[0].Length > 0)
        {
            Num(r[1], out var h); Num(r[2], out var a);
            if (h <= 0) h = D.TextHeight; else D.TextHeight = h;
            Commit(() => D.Add(new TextEnt(p, r[0], h, a)));
        }
        Finish();
    }
}

public sealed class PointCommand : CadCommand
{
    public override string Name => "POINT";
    public override void Start() => Prompt("Chỉ điểm (Enter để kết thúc):");
    public override void OnPoint(Point p) => Commit(() => D.Add(new PointEnt(p)));
}

public sealed class HatchCommand : SelectCommand
{
    public override string Name => "HATCH";
    protected override string SelectPrompt => "Chọn đường biên kín (đa tuyến kín, đường tròn):";
    protected override void AfterSelect()
    {
        var loops = new List<List<Point>>();
        foreach (var e in Sel)
        {
            if (e is PolylineEnt pl && pl.Points.Count >= 3 && (pl.Closed || (pl.Points[0] - pl.Points[^1]).Length < 1e-6)) loops.Add(pl.Points.ToList());
            else if (e is CircleEnt ci) loops.Add(ci.Tessellate().First().Pts);
        }
        if (loops.Count == 0) { C.Log("Không có đường biên kín hợp lệ."); Finish(); return; }
        Commit(() => { foreach (var l in loops) D.Add(new HatchEnt(new[] { l })); });
        C.Log($"Đã tô {loops.Count} vùng.");
        C.ClearSelection();
        Finish();
    }
}

public sealed class DimCommand : CadCommand
{
    public override string Name => "DIMALIGNED";
    readonly List<Point> _p = new();
    public override void Start() => Prompt("Điểm gốc đường gióng thứ nhất:");
    public override void OnPoint(Point p)
    {
        _p.Add(p);
        if (_p.Count == 1) Prompt("Điểm gốc đường gióng thứ hai:");
        else if (_p.Count == 2) Prompt("Vị trí đường kích thước:");
        else { var ents = Build(_p[0], _p[1], p); Commit(() => { foreach (var e in ents) D.Add(e); }); Finish(); }
    }
    List<Entity> Build(Point a, Point b, Point loc)
    {
        var dir = b - a; double len = dir.Length;
        var res = new List<Entity>();
        if (len < 1e-9) return res;
        dir /= len;
        var nrm = new Vector(-dir.Y, dir.X);
        double off = Vector.Multiply(loc - a, nrm);
        var a2 = a + nrm * off; var b2 = b + nrm * off;
        double h = D.TextHeight; double ext = h * 0.5 * Math.Sign(off == 0 ? 1 : off);
        res.Add(new LineEnt(a + nrm * (Math.Sign(off) * h * 0.25), a2 + nrm * ext));
        res.Add(new LineEnt(b + nrm * (Math.Sign(off) * h * 0.25), b2 + nrm * ext));
        res.Add(new LineEnt(a2, b2));
        var tick = (dir + nrm) * (h * 0.35);
        res.Add(new LineEnt(a2 - tick, a2 + tick));
        res.Add(new LineEnt(b2 - tick, b2 + tick));
        double ang = Geo2.AngleDeg(a2, b2);
        if (ang > 90 && ang <= 270) ang -= 180;
        var mid = new Point((a2.X + b2.X) / 2, (a2.Y + b2.Y) / 2);
        var up = Geo2.Polar(new Point(0, 0), 1, ang + 90);
        res.Add(new TextEnt(mid + new Vector(up.X, up.Y) * (h * 0.4), len.ToString("0.00", Inv), h, Geo2.NormDeg(ang)) { Align = TextAlign.Center });
        return res;
    }
    public override void Preview(DrawingContext dc, ViewXf v, Point cur)
    {
        if (_p.Count == 1) Line(dc, v, _p[0], cur);
        if (_p.Count == 2) foreach (var e in Build(_p[0], _p[1], cur)) e.Render(dc, v, PPen, null);
    }
}

// ================================ HIỆU CHỈNH ================================
public class MoveCommand : SelectCommand
{
    public override string Name => "MOVE";
    protected virtual bool IsCopy => false;
    Point? _base;
    protected override void AfterSelect() => Prompt("Điểm gốc:");
    public override void OnPoint(Point p)
    {
        if (_base == null) { _base = p; Prompt("Điểm đến:"); return; }
        var d = p - _base.Value;
        Commit(() =>
        {
            if (IsCopy) foreach (var e in Sel) { var c = e.Clone(); c.Move(d); D.Entities.Add(c); }
            else foreach (var e in Sel) e.Move(d);
        });
        if (IsCopy) { Prompt("Điểm đến tiếp theo (Enter để kết thúc):"); return; }
        Finish();
    }
    public override void Preview(DrawingContext dc, ViewXf v, Point cur)
    {
        if (_base == null) return;
        var d = cur - _base.Value;
        Line(dc, v, _base.Value, cur);
        int n = 0;
        foreach (var e in Sel) { if (n++ > 500) break; var c = e.Clone(); c.Move(d); c.Render(dc, v, PPen, null); }
    }
}

public sealed class CopyCommand : MoveCommand
{
    public override string Name => "COPY";
    protected override bool IsCopy => true;
}

public sealed class RotateCommand : SelectCommand
{
    public override string Name => "ROTATE";
    Point? _base;
    protected override void AfterSelect() => Prompt("Điểm gốc xoay:");
    public override void OnPoint(Point p)
    {
        if (_base == null) { _base = p; Prompt("Góc xoay (độ, nhập số hoặc chọn điểm):"); return; }
        Apply(Geo2.AngleDeg(_base.Value, p));
    }
    public override bool OnText(string t)
    {
        if (_base.HasValue && Num(t, out var a)) { Apply(a); return true; }
        return false;
    }
    static Func<Point, Point> Rot(Point c, double deg)
    {
        double r = deg * Math.PI / 180, cs = Math.Cos(r), sn = Math.Sin(r);
        return p => new Point(c.X + (p.X - c.X) * cs - (p.Y - c.Y) * sn, c.Y + (p.X - c.X) * sn + (p.Y - c.Y) * cs);
    }
    void Apply(double deg)
    {
        var f = Rot(_base.Value, deg);
        Commit(() => { foreach (var e in Sel) e.Transform(f, 1, deg); });
        Finish();
    }
    public override void Preview(DrawingContext dc, ViewXf v, Point cur)
    {
        if (_base == null) return;
        Line(dc, v, _base.Value, cur);
        double a = Geo2.AngleDeg(_base.Value, cur); var f = Rot(_base.Value, a); int n = 0;
        foreach (var e in Sel) { if (n++ > 500) break; var c = e.Clone(); c.Transform(f, 1, a); c.Render(dc, v, PPen, null); }
    }
}

public sealed class ScaleCommand : SelectCommand
{
    public override string Name => "SCALE";
    Point? _base;
    protected override void AfterSelect() => Prompt("Điểm gốc tỷ lệ:");
    public override void OnPoint(Point p)
    {
        if (_base == null) { _base = p; Prompt("Hệ số tỷ lệ (nhập số hoặc chọn điểm):"); return; }
        Apply((p - _base.Value).Length);
    }
    public override bool OnText(string t)
    {
        if (_base.HasValue && Num(t, out var s) && s > 0) { Apply(s); return true; }
        return false;
    }
    void Apply(double s)
    {
        if (s <= 0) { Finish(); return; }
        var b = _base.Value;
        Commit(() => { foreach (var e in Sel) e.Transform(p => new Point(b.X + (p.X - b.X) * s, b.Y + (p.Y - b.Y) * s), s, 0); });
        Finish();
    }
}

public sealed class MirrorCommand : SelectCommand
{
    public override string Name => "MIRROR";
    Point? _a, _b;
    protected override void AfterSelect() => Prompt("Điểm thứ nhất của trục đối xứng:");
    public override void OnPoint(Point p)
    {
        if (_a == null) { _a = p; Prompt("Điểm thứ hai của trục đối xứng:"); return; }
        if (_b == null) { _b = p; Prompt("Xóa đối tượng gốc? [Có(Y)/Không(N)] <N>:"); }
    }
    public override bool OnText(string t)
    {
        if (_b == null) return false;
        t = t.ToUpperInvariant();
        if (t == "Y" || t == "C") { Apply(true); return true; }
        if (t == "N" || t == "K") { Apply(false); return true; }
        return false;
    }
    public override void OnEnter() { if (_b != null) Apply(false); else Finish(); }
    static Func<Point, Point> Mir(Point a, Point b)
    {
        var d = b - a; d.Normalize();
        return p => { var ap = p - a; double t = ap.X * d.X + ap.Y * d.Y; var proj = a + d * t; return proj + (proj - p); };
    }
    void Apply(bool erase)
    {
        var f = Mir(_a.Value, _b.Value); double axis = Geo2.AngleDeg(_a.Value, _b.Value);
        Commit(() =>
        {
            foreach (var e in Sel)
            {
                var c = erase ? e : e.Clone();
                if (c is TextEnt te)
                {
                    // Giữ chữ đọc được: chỉ lấy đối xứng điểm chèn
                    te.Position = f(te.Position);
                }
                else c.Transform(f, 1, 0, true);
                if (!erase) D.Entities.Add(c);
            }
        });
        _ = axis;
        Finish();
    }
    public override void Preview(DrawingContext dc, ViewXf v, Point cur)
    {
        if (_a == null || _b != null || (cur - _a.Value).Length < 1e-9) return;
        Line(dc, v, _a.Value, cur);
        var f = Mir(_a.Value, cur); int n = 0;
        foreach (var e in Sel) { if (n++ > 500) break; var c = e.Clone(); c.Transform(f, 1, 0, true); c.Render(dc, v, PPen, null); }
    }
}

public sealed class EraseCommand : SelectCommand
{
    public override string Name => "ERASE";
    protected override void AfterSelect()
    {
        var set = new HashSet<Entity>(Sel);
        Commit(() => D.Entities.RemoveAll(set.Contains));
        C.Log($"Đã xóa {set.Count} đối tượng.");
        C.ClearSelection();
        Finish();
    }
}

public sealed class ExplodeCommand : SelectCommand
{
    public override string Name => "EXPLODE";
    protected override void AfterSelect()
    {
        int n = 0;
        Commit(() =>
        {
            foreach (var e in Sel)
            {
                List<Entity> parts = null;
                if (e is PolylineEnt pl)
                {
                    parts = new();
                    for (int i = 0; i < pl.Points.Count - 1; i++) parts.Add(new LineEnt(pl.Points[i], pl.Points[i + 1]));
                    if (pl.Closed && pl.Points.Count > 2) parts.Add(new LineEnt(pl.Points[^1], pl.Points[0]));
                }
                else if (e is HatchEnt h) parts = h.Loops.Select(l => (Entity)new PolylineEnt(l, true)).ToList();
                if (parts == null) continue;
                int idx = D.Entities.IndexOf(e);
                D.Entities.RemoveAt(idx);
                foreach (var p in parts) { p.Layer = e.Layer; p.Color = e.Color; p.LineWeight = e.LineWeight; }
                D.Entities.InsertRange(idx, parts);
                n++;
            }
        });
        C.Log($"Đã phá {n} đối tượng.");
        C.ClearSelection();
        Finish();
    }
}

public sealed class JoinCommand : SelectCommand
{
    public override string Name => "JOIN";
    protected override void AfterSelect()
    {
        int before = Sel.Count, after = 0;
        Commit(() =>
        {
            var joined = Services.JoinTool.Join(Sel, D.TextHeight * 1e-4 + 1e-6);
            var set = new HashSet<Entity>(Sel.Where(e => e is LineEnt || e is PolylineEnt || e is ArcEnt));
            D.Entities.RemoveAll(set.Contains);
            D.Entities.AddRange(joined);
            after = joined.Count;
        });
        C.Log($"Nối {before} đối tượng thành {after} đa tuyến.");
        C.ClearSelection();
        Finish();
    }
}

public sealed class OffsetCommand : CadCommand
{
    public override string Name => "OFFSET";
    double _d = -1; Entity _src;
    public override bool UseOrtho => false;
    public override void Start() => Prompt("Khoảng cách offset:");
    public override bool OnText(string t)
    {
        if (_d < 0 && Num(t, out var d) && d > 0) { _d = d; SelectPhase = true; Prompt("Chọn đối tượng cần offset:"); return true; }
        return false;
    }
    public override void OnPoint(Point p)
    {
        if (_d < 0)
        {
            // Cho phép chọn 2 điểm làm khoảng cách
            return;
        }
        if (_src == null) return;
        var res = Services.OffsetTool.Offset(_src, _d, p);
        if (res != null) Commit(() => { res.Layer = _src.Layer; res.Color = _src.Color; D.Entities.Add(res); });
        _src = null; C.ClearSelection(); SelectPhase = true;
        Prompt("Chọn đối tượng cần offset (Enter để kết thúc):");
    }
    public override void OnPicked(Entity e)
    {
        if (!SelectPhase) return;
        _src = e; SelectPhase = false;
        Prompt("Chỉ điểm về phía cần offset:");
    }
    public override void OnEnter() { C.ClearSelection(); Finish(); }
    public override void Preview(DrawingContext dc, ViewXf v, Point cur)
    {
        if (_src != null && !SelectPhase) Services.OffsetTool.Offset(_src, _d, cur)?.Render(dc, v, PPen, null);
    }
}

public sealed class MatchPropCommand : CadCommand
{
    public override string Name => "MATCHPROP";
    Entity _src;
    public override void Start() { C.ClearSelection(); SelectPhase = true; Prompt("Chọn đối tượng nguồn:"); }
    public override bool AllowEmptySelection => true;
    public override void OnPicked(Entity e)
    {
        if (_src == null) { _src = e; C.ClearSelection(); Prompt("Chọn đối tượng đích (Enter để kết thúc):"); return; }
        Commit(() => { e.Layer = _src.Layer; e.Color = _src.Color; e.LineWeight = _src.LineWeight; if (e is TextEnt t && _src is TextEnt st) t.Height = st.Height; });
        C.Selection.Remove(e);
    }
    public override void OnSelectionDone(List<Entity> sel) { C.ClearSelection(); Finish(); }
}

public sealed class MakeCurrentCommand : CadCommand
{
    public override string Name => "LAYMCUR";
    public override void Start() { C.ClearSelection(); SelectPhase = true; Prompt("Chọn đối tượng để đặt lớp của nó làm lớp hiện hành:"); }
    public override bool AllowEmptySelection => true;
    public override void OnPicked(Entity e)
    {
        var l = D.GetLayer(e.Layer);
        if (l != null) { D.CurrentLayer = l; C.Log($"Lớp hiện hành: {l.Name}"); }
        C.ClearSelection(); Finish();
    }
    public override void OnSelectionDone(List<Entity> sel) => Finish();
}

public sealed class MatchLayerCommand : SelectCommand
{
    public override string Name => "LAYMCH";
    bool _picking;
    protected override void AfterSelect()
    {
        _picking = true; C.ClearSelection(); SelectPhase = true;
        Prompt("Chọn đối tượng trên lớp đích:");
    }
    public override bool AllowEmptySelection => _picking;
    public override void OnPicked(Entity e)
    {
        if (!_picking) return;
        Commit(() => { foreach (var s in Sel) s.Layer = e.Layer; });
        C.Log($"Đã chuyển {Sel.Count} đối tượng sang lớp {e.Layer}.");
        C.ClearSelection(); Finish();
    }
    public override void OnSelectionDone(List<Entity> sel)
    {
        if (_picking) { Finish(); return; }
        base.OnSelectionDone(sel);
    }
}

// ================================ TRA CỨU ================================
public sealed class DistCommand : CadCommand
{
    public override string Name => "DIST";
    Point? _a;
    public override void Start() => Prompt("Điểm thứ nhất:");
    public override void OnPoint(Point p)
    {
        if (_a == null) { _a = p; Prompt("Điểm thứ hai:"); return; }
        var d = p - _a.Value;
        C.Log($"Khoảng cách = {F(d.Length)} m;  ΔY(E) = {F(d.X)};  ΔX(N) = {F(d.Y)};  Phương vị = {Geo.Geodesy.FormatDMS(Geo2.Azimuth(_a.Value, p), 0)}");
        Finish();
    }
    public override void Preview(DrawingContext dc, ViewXf v, Point cur) { if (_a.HasValue) Line(dc, v, _a.Value, cur); }
}

public sealed class AreaCommand : CadCommand
{
    public override string Name => "AREA";
    readonly List<Point> _pts = new();
    public override void Start() => Prompt("Chỉ các đỉnh (Enter để tính) hoặc [Đối tượng(O)]:");
    public override bool OnText(string t)
    {
        if (t.Equals("O", StringComparison.OrdinalIgnoreCase)) { SelectPhase = true; C.ClearSelection(); Prompt("Chọn đa tuyến kín / đường tròn:"); return true; }
        return false;
    }
    public override bool AllowEmptySelection => true;
    public override void OnPicked(Entity e)
    {
        if (e is PolylineEnt pl) Report(pl.Points, true);
        else if (e is CircleEnt c) C.Log($"Diện tích = {F(Math.PI * c.Radius * c.Radius)} m²;  Chu vi = {F(2 * Math.PI * c.Radius)} m");
        else if (e is HatchEnt h) Report(h.Loops[0], true);
        else C.Log("Đối tượng không có diện tích.");
        C.ClearSelection(); Finish();
    }
    public override void OnSelectionDone(List<Entity> sel) => Finish();
    public override void OnPoint(Point p) { _pts.Add(p); }
    public override void OnEnter()
    {
        if (_pts.Count >= 3) Report(_pts, true);
        Finish();
    }
    void Report(IList<Point> pts, bool closed) =>
        C.Log($"Diện tích = {F(Math.Abs(Geo2.SignedArea(pts)), 2)} m²;  Chu vi = {F(Geo2.Perimeter(pts, closed))} m");
    public override IEnumerable<Point> TempSnapPoints() => _pts;
    public override void Preview(DrawingContext dc, ViewXf v, Point cur)
    {
        if (_pts.Count == 0) return;
        var all = _pts.Append(cur).ToList();
        var br = new SolidColorBrush(Color.FromArgb(0x40, 0x3A, 0xA0, 0xFF));
        new PolylineEnt(all, true).Render(dc, v, PPen, br);
    }
}

public sealed class IdCommand : CadCommand
{
    public override string Name => "ID";
    public override void Start() => Prompt("Chỉ điểm cần tra tọa độ:");
    public override void OnPoint(Point p)
    {
        var crs = D.Crs;
        string msg = $"X(N) = {p.Y.ToString("0.000", Inv)};  Y(E) = {p.X.ToString("0.000", Inv)}";
        try
        {
            if (!crs.IsGeographic)
            {
                var (lat, lon) = Geo.Geodesy.ToWgs84(crs, p.X, p.Y);
                msg += $"   →  WGS84: B = {Geo.Geodesy.FormatDMS(lat)} ({lat.ToString("0.0000000", Inv)}), L = {Geo.Geodesy.FormatDMS(lon)} ({lon.ToString("0.0000000", Inv)})   [{crs}]";
            }
        }
        catch { }
        C.Log(msg);
        Finish();
    }
}

public sealed class ZoomWindowCommand : CadCommand
{
    public override string Name => "ZOOMW";
    Point? _a;
    public override bool UseSnap => false;
    public override bool UseOrtho => false;
    public override bool UpdatesLastPoint => false;
    public override void Start() => Prompt("Góc thứ nhất của khung phóng:");
    public override void OnPoint(Point p)
    {
        if (_a == null) { _a = p; Prompt("Góc đối diện:"); return; }
        C.ZoomToRect(new Rect(_a.Value, p)); Finish();
    }
    public override void Preview(DrawingContext dc, ViewXf v, Point cur)
    {
        if (_a.HasValue) dc.DrawRectangle(null, PPen, new Rect(v.ToScreen(_a.Value), v.ToScreen(cur)));
    }
}

public sealed class PanCommand : CadCommand
{
    public override string Name => "PAN";
    public override bool UpdatesLastPoint => false;
    public override void Start() => Prompt("Kéo chuột để di chuyển khung nhìn (Esc/Enter để thoát):");
}
