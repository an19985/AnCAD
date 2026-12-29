using System.Windows;
using System.Windows.Media;
using AnCad.Model;

namespace AnCad.Commands;

/// <summary>Chèn mốc trắc địa (ký hiệu tam giác + tâm + nhãn tên mốc & tọa độ X, Y).</summary>
public sealed class InsertBenchmarkCommand : CadCommand
{
    public override string Name => "CHENMOC";
    static int _index = 1;
    public override void Start() => Prompt("Chọn vị trí chèn mốc trắc địa (Enter để kết thúc):");

    public override void OnPoint(Point p)
    {
        string defName = $"M{_index}";
        var r = C.AskFields?.Invoke("Chèn mốc trắc địa",
            new[] { "Tên mốc", "Kích thước ký hiệu", "Ghi nhãn tọa độ (1=Có, 0=Không)" },
            new[] { defName, Math.Max(1.0, D.TextHeight).ToString(Inv), "1" });
        if (r == null) { Finish(); return; }

        string name = string.IsNullOrWhiteSpace(r[0]) ? defName : r[0].Trim();
        double sz = Num(r[1], out var s) && s > 0 ? s : Math.Max(1.0, D.TextHeight);
        bool showCoord = r[2].Trim() != "0";

        Commit(() =>
        {
            var layer = AnnoLayer("MOC_TRAC_DIA", Color.FromRgb(0xFF, 0xD2, 0x3F));
            // Tam giác đều ngoại tiếp tâm p
            var tri = new List<Point>
            {
                Geo2.Polar(p, sz, 90),
                Geo2.Polar(p, sz, 210),
                Geo2.Polar(p, sz, 330)
            };
            D.Entities.Add(new PolylineEnt(tri, true) { Layer = layer.Name });
            D.Entities.Add(new CircleEnt(p, sz * 0.22) { Layer = layer.Name });
            D.Entities.Add(new PointEnt(p) { Layer = layer.Name });
            D.Entities.Add(new TextEnt(new Point(p.X + sz * 1.2, p.Y + sz * 0.4), name, sz * 0.8) { Layer = layer.Name });
            if (showCoord)
            {
                string c1 = $"X={p.Y.ToString("0.000", Inv)}";
                string c2 = $"Y={p.X.ToString("0.000", Inv)}";
                D.Entities.Add(new TextEnt(new Point(p.X + sz * 1.2, p.Y - sz * 0.55), c1, sz * 0.55) { Layer = layer.Name });
                D.Entities.Add(new TextEnt(new Point(p.X + sz * 1.2, p.Y - sz * 1.3), c2, sz * 0.55) { Layer = layer.Name });
            }
        });
        _index++;
        C.Log($"Đã chèn mốc {name} tại X={p.Y.ToString("0.000", Inv)}, Y={p.X.ToString("0.000", Inv)}");
    }
}

/// <summary>Ghi nhãn tọa độ (X, Y) tại điểm chỉ định kèm đường dẫn.</summary>
public sealed class LabelCoordCommand : CadCommand
{
    public override string Name => "GHITOADO";
    Point? _pt;
    public override void Start() => Prompt("Chọn điểm cần ghi tọa độ:");
    public override void OnPoint(Point p)
    {
        if (_pt == null) { _pt = p; Prompt("Chọn vị trí đặt nhãn tọa độ:"); return; }
        var a = _pt.Value;
        double h = Math.Max(0.5, D.TextHeight);
        Commit(() =>
        {
            var layer = AnnoLayer("TOA_DO", Color.FromRgb(0x66, 0xD9, 0xEF));
            D.Entities.Add(new LineEnt(a, p) { Layer = layer.Name });
            double dir = p.X >= a.X ? 1 : -1;
            var p2 = new Point(p.X + dir * h * 8, p.Y);
            D.Entities.Add(new LineEnt(p, p2) { Layer = layer.Name });
            var align = dir > 0 ? TextAlign.Left : TextAlign.Right;
            double tx = p.X + dir * h * 0.4;
            D.Entities.Add(new TextEnt(new Point(tx, p.Y + h * 0.3), $"X={a.Y.ToString("0.000", Inv)}", h * 0.8) { Layer = layer.Name, Align = align });
            D.Entities.Add(new TextEnt(new Point(tx, p.Y - h * 1.1), $"Y={a.X.ToString("0.000", Inv)}", h * 0.8) { Layer = layer.Name, Align = align });
        });
        _pt = null;
        Prompt("Chọn điểm tiếp theo cần ghi tọa độ (Enter để kết thúc):");
    }
    public override void Preview(DrawingContext dc, ViewXf v, Point cur)
    {
        if (_pt.HasValue) Line(dc, v, _pt.Value, cur);
    }
}

/// <summary>Ghi diện tích vào tâm đa tuyến kín được chọn.</summary>
public sealed class LabelAreaCommand : SelectCommand
{
    public override string Name => "GHIDIENTICH";
    protected override string SelectPrompt => "Chọn đa tuyến kín để ghi diện tích:";
    protected override void AfterSelect()
    {
        int n = 0;
        Commit(() =>
        {
            var layer = AnnoLayer("DIEN_TICH", Color.FromRgb(0x7E, 0xE7, 0x87));
            foreach (var e in Sel)
            {
                if (e is PolylineEnt pl && pl.Points.Count >= 3)
                {
                    var ctr = Geo2.Centroid(pl.Points);
                    double area = Math.Abs(Geo2.SignedArea(pl.Points));
                    D.Entities.Add(new TextEnt(ctr, $"{area.ToString("N2", System.Globalization.CultureInfo.GetCultureInfo("vi-VN"))} m²", D.TextHeight)
                    { Layer = layer.Name, Align = TextAlign.Center, VMiddle = true });
                    n++;
                }
            }
        });
        C.Log($"Đã ghi diện tích cho {n} đa tuyến.");
        C.ClearSelection();
        Finish();
    }
}

/// <summary>Vẽ hình Elip (tâm, bán trục lớn, bán trục nhỏ).</summary>
public sealed class EllipseCommand : CadCommand
{
    public override string Name => "ELLIPSE";
    Point? _c, _a;
    public override void Start() => Prompt("Tâm hình Elip:");
    public override void OnPoint(Point p)
    {
        if (_c == null) { _c = p; Prompt("Đầu mút trục thứ nhất:"); return; }
        if (_a == null) { _a = p; Prompt("Độ dài bán trục thứ hai (chọn điểm hoặc nhập số):"); return; }
        Make((p - _c.Value).Length);
    }
    public override bool OnText(string t)
    {
        if (_a.HasValue && Num(t, out var ry) && ry > 0) { Make(ry); return true; }
        return false;
    }
    List<Point> Build(double ry)
    {
        var c = _c.Value; var a = _a.Value;
        double rx = (a - c).Length;
        double ang = Math.Atan2(a.Y - c.Y, a.X - c.X);
        double cs = Math.Cos(ang), sn = Math.Sin(ang);
        var pts = new List<Point>(64);
        for (int i = 0; i < 64; i++)
        {
            double t = 2 * Math.PI * i / 64;
            double lx = rx * Math.Cos(t), ly = ry * Math.Sin(t);
            pts.Add(new Point(c.X + lx * cs - ly * sn, c.Y + lx * sn + ly * cs));
        }
        return pts;
    }
    void Make(double ry)
    {
        if (ry > 1e-6 && (_a.Value - _c.Value).Length > 1e-6) Commit(() => D.Add(new PolylineEnt(Build(ry), true)));
        Finish();
    }
    public override void Preview(DrawingContext dc, ViewXf v, Point cur)
    {
        if (_c.HasValue && _a == null) Line(dc, v, _c.Value, cur);
        else if (_c.HasValue && _a.HasValue)
        {
            double ry = (cur - _c.Value).Length;
            if (ry > 1e-6) new PolylineEnt(Build(ry), true).Render(dc, v, PPen, null);
        }
    }
}

/// <summary>Bản đồ tên lệnh và phím tắt dòng lệnh.</summary>
public static class CommandRegistry
{
    static readonly Dictionary<string, Func<CadCommand>> Map = new(StringComparer.OrdinalIgnoreCase)
    {
        ["L"] = () => new LineCommand(),
        ["LINE"] = () => new LineCommand(),
        ["PL"] = () => new PlineCommand(),
        ["PLINE"] = () => new PlineCommand(),
        ["POLYLINE"] = () => new PlineCommand(),
        ["C"] = () => new CircleCommand(),
        ["CIRCLE"] = () => new CircleCommand(),
        ["A"] = () => new ArcCommand(),
        ["ARC"] = () => new ArcCommand(),
        ["EL"] = () => new EllipseCommand(),
        ["ELLIPSE"] = () => new EllipseCommand(),
        ["REC"] = () => new RectCommand(),
        ["RECTANG"] = () => new RectCommand(),
        ["POL"] = () => new PolygonCommand(),
        ["POLYGON"] = () => new PolygonCommand(),
        ["T"] = () => new TextCommand(),
        ["TEXT"] = () => new TextCommand(),
        ["DT"] = () => new TextCommand(),
        ["PO"] = () => new PointCommand(),
        ["POINT"] = () => new PointCommand(),
        ["H"] = () => new HatchCommand(),
        ["HATCH"] = () => new HatchCommand(),
        ["DAL"] = () => new DimCommand(),
        ["DIM"] = () => new DimCommand(),
        ["DIMALIGNED"] = () => new DimCommand(),
        ["M"] = () => new MoveCommand(),
        ["MOVE"] = () => new MoveCommand(),
        ["CO"] = () => new CopyCommand(),
        ["CP"] = () => new CopyCommand(),
        ["COPY"] = () => new CopyCommand(),
        ["RO"] = () => new RotateCommand(),
        ["ROTATE"] = () => new RotateCommand(),
        ["SC"] = () => new ScaleCommand(),
        ["SCALE"] = () => new ScaleCommand(),
        ["MI"] = () => new MirrorCommand(),
        ["MIRROR"] = () => new MirrorCommand(),
        ["E"] = () => new EraseCommand(),
        ["ERASE"] = () => new EraseCommand(),
        ["DEL"] = () => new EraseCommand(),
        ["X"] = () => new ExplodeCommand(),
        ["EXPLODE"] = () => new ExplodeCommand(),
        ["J"] = () => new JoinCommand(),
        ["JOIN"] = () => new JoinCommand(),
        ["O"] = () => new OffsetCommand(),
        ["OFFSET"] = () => new OffsetCommand(),
        ["MA"] = () => new MatchPropCommand(),
        ["MATCHPROP"] = () => new MatchPropCommand(),
        ["LAYMCUR"] = () => new MakeCurrentCommand(),
        ["LAYMCH"] = () => new MatchLayerCommand(),
        ["DI"] = () => new DistCommand(),
        ["DIST"] = () => new DistCommand(),
        ["AA"] = () => new AreaCommand(),
        ["AREA"] = () => new AreaCommand(),
        ["ID"] = () => new IdCommand(),
        ["ZW"] = () => new ZoomWindowCommand(),
        ["ZOOMW"] = () => new ZoomWindowCommand(),
        ["P"] = () => new PanCommand(),
        ["PAN"] = () => new PanCommand(),
        ["MOC"] = () => new InsertBenchmarkCommand(),
        ["CHENMOC"] = () => new InsertBenchmarkCommand(),
        ["TD"] = () => new LabelCoordCommand(),
        ["GHITOADO"] = () => new LabelCoordCommand(),
        ["DTICH"] = () => new LabelAreaCommand(),
        ["GHIDIENTICH"] = () => new LabelAreaCommand(),
        ["SPL"] = () => new SplineCommand(),
        ["SPLINE"] = () => new SplineCommand(),
        ["TR"] = () => new TrimCommand(),
        ["TRIM"] = () => new TrimCommand(),
        ["EX"] = () => new ExtendCommand(),
        ["EXTEND"] = () => new ExtendCommand(),
        ["F"] = () => new FilletCommand(),
        ["FILLET"] = () => new FilletCommand(),
        ["CHA"] = () => new ChamferCommand(),
        ["CHAMFER"] = () => new ChamferCommand(),
        ["AR"] = () => new ArrayCommand(),
        ["ARRAY"] = () => new ArrayCommand(),
        ["LAYISO"] = () => new LayIsoCommand(),
        ["LAYUNISO"] = () => new LayUnIsoCommand(),
    };

    public static CadCommand Create(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        return Map.TryGetValue(name.Trim(), out var f) ? f() : null;
    }

    public static string HelpText =>
        "Lệnh vẽ: L(Line), PL(Pline), SPL(Spline), C(Circle), A(Arc), EL(Ellipse), REC(Rectang), POL(Polygon), T(Text), PO(Point), H(Hatch), DAL(Dim)\n" +
        "Hiệu chỉnh: M(Move), CO(Copy), RO(Rotate), SC(Scale), MI(Mirror), O(Offset), TR(Trim), EX(Extend), F(Fillet), CHA(Chamfer), AR(Array), E(Erase), X(Explode), J(Join), MA(MatchProp)\n" +
        "Lớp & Tra cứu: LAYISO, LAYUNISO, PURGE, DI(Dist), AA(Area), ID(Tọa độ + WGS84), MOC(Chèn mốc), TD(Ghi tọa độ), DTICH(Ghi diện tích), ZW(ZoomW), P(Pan)";
}
