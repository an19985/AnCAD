using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using AnCad.Commands;
using AnCad.Model;

namespace AnCad.Controls;

[Flags]
public enum OsnapFlags
{
    None = 0,
    End = 1 << 0,
    Mid = 1 << 1,
    Center = 1 << 2,
    Quadrant = 1 << 3,
    Node = 1 << 4,
    Insert = 1 << 5,
    Intersection = 1 << 6,
    Perpendicular = 1 << 7,
    Nearest = 1 << 8,
    Default = End | Mid | Center | Quadrant | Node | Insert | Intersection | Perpendicular
}

/// <summary>Vùng vẽ CAD hiệu năng cao: chống răng cưa, thu phóng, kéo, bắt điểm OSNAP đầy đủ, Polar Tracking, chọn đối tượng.</summary>
public sealed class CadCanvas : FrameworkElement
{
    public static readonly Color BackColor = Color.FromRgb(0x22, 0x26, 0x30);
    static readonly Pen GridMinor = MkPen(Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF), 1);
    static readonly Pen GridMajor = MkPen(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF), 1);
    static readonly Pen CrossPen = MkPen(Color.FromRgb(0xE0, 0xE0, 0xE0), 1);
    static readonly Pen UcsPen = MkPen(Color.FromRgb(0xD0, 0xD0, 0xD0), 1);
    static readonly Pen SnapPen = MkPen(Color.FromRgb(0x2E, 0xE5, 0x5C), 2);
    static readonly Pen PolarPen = MkDashPen(Color.FromRgb(0x4E, 0xE0, 0xA0), 1);
    public static readonly Pen PreviewPenStatic = MkPen(Color.FromRgb(0xFF, 0xFF, 0xFF), 1.15);
    static readonly Brush GripBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x2F, 0x7B, 0xFF)));
    static readonly Brush WinBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x30, 0x3A, 0x7B, 0xFF)));
    static readonly Brush CrossBrush = Freeze(new SolidColorBrush(Color.FromArgb(0x30, 0x3A, 0xD0, 0x5A)));
    static readonly Brush SnapTipBg = Freeze(new SolidColorBrush(Color.FromArgb(0xD8, 0x1A, 0x20, 0x2C)));
    static readonly Pen SnapTipBorder = MkPen(Color.FromRgb(0x2E, 0xE5, 0x5C), 1);
    static readonly Pen WinPen = MkPen(Color.FromRgb(0x5A, 0x9B, 0xFF), 1);
    static readonly Pen CrossWinPen = MkDashPen(Color.FromRgb(0x5A, 0xE0, 0x7A), 1);
    static readonly Typeface UiFace = new("Segoe UI");

    static Pen MkPen(Color c, double w)
    {
        var p = new Pen(new SolidColorBrush(c), w)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
            LineJoin = PenLineJoin.Round,
            MiterLimit = 2
        };
        p.Freeze();
        return p;
    }
    static Pen MkDashPen(Color c, double w)
    {
        var p = new Pen(new SolidColorBrush(c), w) { DashStyle = new DashStyle(new double[] { 4, 3 }, 0) };
        p.Freeze();
        return p;
    }
    static Brush Freeze(Brush b) { b.Freeze(); return b; }

    public CadDocument Doc { get; }
    public ViewXf View;
    public HashSet<Entity> Selection { get; } = new();
    public bool OrthoOn { get; set; }
    public bool PolarOn { get; set; } = true;
    public bool SnapOn { get; set; } = true;
    public bool GridOn { get; set; } = true;
    public OsnapFlags Osnap { get; set; } = OsnapFlags.Default;

    public CadCommand ActiveCommand { get; private set; }
    public Point? LastPoint { get; set; }
    public string LastCommandName { get; private set; }

    Point _mouse;
    Point _cursorWorld;
    SnapPoint? _snap;
    double? _polarAngleDeg;
    Point? _winStart;
    bool _panning; Point _panLast;
    bool _mouseInside;
    Entity _hover;

    readonly Dictionary<Color, Pen> _penCache = new();
    readonly Dictionary<(Color, int), Pen> _lwPenCache = new();

    public event Action<string> PromptChanged;
    public event Action<string> Message;
    public event Action<Point> CursorMoved;
    public event Action SelectionChanged;
    public event Action CommandStateChanged;

    public Func<string, string[], string[], string[]> AskFields { get; set; }

    public CadCanvas(CadDocument doc)
    {
        Doc = doc;
        View = new ViewXf { Scale = 2, Tx = 100, Ty = 500 };
        ClipToBounds = true;
        Focusable = true;
        // Chống răng cưa mượt mà cho mọi đường nét và chữ CAD
        SnapsToDevicePixels = false;
        RenderOptions.SetEdgeMode(this, EdgeMode.Unspecified);
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.ClearType);

        doc.Changed += () =>
        {
            Selection.RemoveWhere(e => !Doc.Entities.Contains(e));
            InvalidateVisual();
            SelectionChanged?.Invoke();
        };
        Loaded += (_, _) => { if (Doc.Entities.Count > 0) ZoomExtents(); else ResetView(); };
    }

    void ResetView()
    {
        View.Scale = 2;
        View.Tx = 60; View.Ty = Math.Max(200, ActualHeight - 60);
        InvalidateVisual();
    }

    public Pen PenFor(Color c, double lw = 0)
    {
        if (lw > 0)
        {
            int keyW = (int)Math.Round(Math.Clamp(lw * 4, 1.2, 8) * 10);
            if (!_lwPenCache.TryGetValue((c, keyW), out var pp))
            {
                pp = MkPen(c, keyW / 10.0);
                _lwPenCache[(c, keyW)] = pp;
            }
            return pp;
        }
        if (!_penCache.TryGetValue(c, out var p))
        {
            p = MkPen(c, 1.15);
            _penCache[c] = p;
        }
        return p;
    }

    public void RaisePrompt(string p) => PromptChanged?.Invoke(p);
    public void Log(string m) => Message?.Invoke(m);
    public double PixelToWorld(double px) => px / View.Scale;
    public Point CursorWorld => _cursorWorld;

    // =============================== Lệnh =====================================
    public void StartCommand(CadCommand cmd)
    {
        if (ActiveCommand != null) CancelCommand(silent: true);
        ActiveCommand = cmd;
        cmd.C = this;
        LastCommandName = cmd.Name;
        Log("Lệnh: " + cmd.Name);
        cmd.Start();
        CommandStateChanged?.Invoke();
        InvalidateVisual();
    }

    public void EndCommand(CadCommand cmd)
    {
        if (ActiveCommand != cmd) return;
        ActiveCommand = null;
        RaisePrompt("Lệnh:");
        CommandStateChanged?.Invoke();
        InvalidateVisual();
    }

    public void CancelCommand(bool silent = false)
    {
        if (ActiveCommand != null)
        {
            var c = ActiveCommand;
            c.OnCancel();
            ActiveCommand = null;
            if (!silent) Log("*Hủy*");
            RaisePrompt("Lệnh:");
            CommandStateChanged?.Invoke();
        }
        else if (Selection.Count > 0) ClearSelection();
        _winStart = null;
        _polarAngleDeg = null;
        InvalidateVisual();
    }

    bool InSelectMode => ActiveCommand == null || ActiveCommand.SelectPhase;

    public void SubmitInput(string text)
    {
        text = (text ?? "").Trim();
        if (ActiveCommand == null)
        {
            if (text.Length == 0)
            {
                if (LastCommandName != null) { var c = CommandRegistry.Create(LastCommandName); if (c != null) StartCommand(c); }
                return;
            }
            var cmd = CommandRegistry.Create(text);
            if (cmd != null) StartCommand(cmd);
            else Log($"Lệnh không xác định: \"{text}\". Gõ HELP để xem danh sách lệnh.");
            return;
        }

        var ac = ActiveCommand;
        if (text.Length == 0)
        {
            if (ac.SelectPhase) FinishSelectPhase();
            else ac.OnEnter();
            InvalidateVisual();
            return;
        }
        Log(text);
        if (ac.OnText(text)) { InvalidateVisual(); return; }
        if (!ac.SelectPhase && TryParsePoint(text, out var p))
        {
            DeliverPoint(p);
            return;
        }
        Log("Giá trị không hợp lệ.");
    }

    public bool TryParsePoint(string t, out Point p)
    {
        p = default;
        var inv = CultureInfo.InvariantCulture;
        bool rel = t.StartsWith("@");
        if (rel) t = t[1..];
        if (t.Contains('<'))
        {
            var parts = t.Split('<');
            if (parts.Length == 2 && double.TryParse(parts[0], NumberStyles.Float, inv, out var d) && double.TryParse(parts[1], NumberStyles.Float, inv, out var a))
            {
                var b = LastPoint ?? new Point(0, 0);
                p = Geo2.Polar(b, d, a); return true;
            }
            return false;
        }
        var xy = t.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries);
        if (xy.Length >= 2 && double.TryParse(xy[0], NumberStyles.Float, inv, out var x) && double.TryParse(xy[1], NumberStyles.Float, inv, out var y))
        {
            if (rel) { var b = LastPoint ?? new Point(0, 0); p = new Point(b.X + x, b.Y + y); }
            else p = new Point(x, y);
            return true;
        }
        if (xy.Length == 1 && LastPoint.HasValue && double.TryParse(xy[0], NumberStyles.Float, inv, out var dist))
        {
            var dir = _cursorWorld - LastPoint.Value;
            if (dir.Length < 1e-12) return false;
            dir.Normalize();
            p = LastPoint.Value + dir * dist;
            return true;
        }
        return false;
    }

    void DeliverPoint(Point p)
    {
        var ac = ActiveCommand;
        if (ac == null) return;
        ac.OnPoint(p);
        if (ActiveCommand == ac && ac.UpdatesLastPoint) LastPoint = p;
        InvalidateVisual();
    }

    void FinishSelectPhase()
    {
        var ac = ActiveCommand;
        if (ac == null || !ac.SelectPhase) return;
        ac.SelectPhase = false;
        var sel = Selection.Where(e => !Doc.IsLocked(e)).ToList();
        if (sel.Count == 0 && !ac.AllowEmptySelection) { Log("Không có đối tượng nào được chọn."); EndCommand(ac); return; }
        ac.OnSelectionDone(sel);
    }

    // =============================== Chọn đối tượng ===============================
    public void ClearSelection()
    {
        if (Selection.Count == 0) return;
        Selection.Clear(); SelectionChanged?.Invoke(); InvalidateVisual();
    }

    public void SelectAll()
    {
        Selection.Clear();
        foreach (var e in Doc.Entities) if (Doc.IsVisible(e)) Selection.Add(e);
        SelectionChanged?.Invoke(); InvalidateVisual();
    }

    public void SetSelection(IEnumerable<Entity> ents)
    {
        Selection.Clear();
        foreach (var e in ents) Selection.Add(e);
        SelectionChanged?.Invoke(); InvalidateVisual();
    }

    public Entity HitTest(Point world, double tolPx = 6)
    {
        double tol = tolPx / View.Scale;
        Entity best = null; double bestD = double.MaxValue;
        for (int i = Doc.Entities.Count - 1; i >= 0; i--)
        {
            var e = Doc.Entities[i];
            if (!Doc.IsVisible(e)) continue;
            var b = e.Bounds;
            if (b.IsEmpty) continue;
            if (world.X < b.Left - tol || world.X > b.Right + tol || world.Y < b.Top - tol || world.Y > b.Bottom + tol) continue;
            double d = e.DistanceTo(world);
            if (d <= tol && d < bestD) { bestD = d; best = e; }
        }
        return best;
    }

    // =============================== Khung nhìn ===============================
    public void ZoomExtents()
    {
        var r = Doc.Extents();
        if (r.IsEmpty) { ResetView(); return; }
        ZoomToRect(r);
    }

    public void ZoomToRect(Rect r)
    {
        double w = Math.Max(ActualWidth, 200), h = Math.Max(ActualHeight, 200);
        if (r.Width < 1e-9 && r.Height < 1e-9) r.Inflate(10, 10);
        double s = Math.Min((w - 40) / Math.Max(r.Width, 1e-9), (h - 40) / Math.Max(r.Height, 1e-9));
        if (double.IsInfinity(s) || s <= 0) s = 1;
        View.Scale = Math.Clamp(s, 1e-7, 1e7);
        var c = new Point(r.X + r.Width / 2, r.Y + r.Height / 2);
        View.Tx = w / 2 - c.X * View.Scale;
        View.Ty = h / 2 + c.Y * View.Scale;
        InvalidateVisual();
    }

    public void ZoomAt(Point screen, double factor)
    {
        var w = View.ToWorld(screen);
        View.Scale = Math.Clamp(View.Scale * factor, 1e-7, 1e7);
        View.Tx = screen.X - w.X * View.Scale;
        View.Ty = screen.Y + w.Y * View.Scale;
        InvalidateVisual();
    }

    public void ZoomBy(double factor) => ZoomAt(new Point(ActualWidth / 2, ActualHeight / 2), factor);

    // =============================== Chuột ===============================
    protected override void OnMouseEnter(MouseEventArgs e) { _mouseInside = true; Cursor = Cursors.None; InvalidateVisual(); }
    protected override void OnMouseLeave(MouseEventArgs e) { _mouseInside = false; Cursor = Cursors.Arrow; InvalidateVisual(); }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        ZoomAt(e.GetPosition(this), e.Delta > 0 ? 1.2 : 1 / 1.2);
        UpdateCursor(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        var pos = e.GetPosition(this);
        if (e.ChangedButton == MouseButton.Middle || (e.ChangedButton == MouseButton.Left && ActiveCommand is PanCommand))
        {
            if (e.ClickCount == 2 && e.ChangedButton == MouseButton.Middle) { ZoomExtents(); return; }
            _panning = true; _panLast = pos; CaptureMouse(); e.Handled = true; return;
        }
        if (e.ChangedButton == MouseButton.Right)
        {
            SubmitInput("");
            e.Handled = true; return;
        }
        if (e.ChangedButton != MouseButton.Left) return;

        UpdateCursor(pos);
        if (InSelectMode)
        {
            if (e.ClickCount == 2 && ActiveCommand == null)
            {
                var hitD = HitTest(View.ToWorld(pos));
                if (hitD is TextEnt te) { EditText(te); return; }
            }
            if (_winStart.HasValue)
            {
                CompleteWindow(pos);
                return;
            }
            var hit = HitTest(View.ToWorld(pos));
            if (hit != null)
            {
                bool shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
                if (shift) Selection.Remove(hit); else Selection.Add(hit);
                SelectionChanged?.Invoke();
                ActiveCommand?.OnPicked(hit);
                InvalidateVisual();
            }
            else
            {
                _winStart = pos;
            }
        }
        else
        {
            DeliverPoint(_cursorWorld);
        }
        e.Handled = true;
    }

    void CompleteWindow(Point pos)
    {
        var a = View.ToWorld(_winStart.Value); var b = View.ToWorld(pos);
        bool crossing = pos.X < _winStart.Value.X;
        var r = new Rect(a, b);
        bool remove = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        foreach (var en in Doc.Entities)
        {
            if (!Doc.IsVisible(en)) continue;
            bool ok = crossing ? en.CrossesRect(r) : en.InsideRect(r);
            if (!ok) continue;
            if (remove) Selection.Remove(en); else Selection.Add(en);
        }
        _winStart = null;
        SelectionChanged?.Invoke();
        InvalidateVisual();
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (_panning && (e.ChangedButton == MouseButton.Middle || e.ChangedButton == MouseButton.Left))
        {
            _panning = false; ReleaseMouseCapture(); e.Handled = true; return;
        }
        if (e.ChangedButton == MouseButton.Left && _winStart.HasValue)
        {
            var pos = e.GetPosition(this);
            if ((pos - _winStart.Value).Length > 6) CompleteWindow(pos);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var pos = e.GetPosition(this);
        if (_panning)
        {
            View.Tx += pos.X - _panLast.X; View.Ty += pos.Y - _panLast.Y;
            _panLast = pos;
        }
        UpdateCursor(pos);
    }

    void UpdateCursor(Point pos)
    {
        _mouse = pos;
        var w = View.ToWorld(pos);
        _snap = null;
        _polarAngleDeg = null;

        bool wantsPoint = ActiveCommand != null && !ActiveCommand.SelectPhase && !(ActiveCommand is PanCommand);
        if (wantsPoint && SnapOn && ActiveCommand.UseSnap)
        {
            _snap = FindSnap(pos);
            if (_snap.HasValue) w = _snap.Value.P;
        }
        if (wantsPoint && !_snap.HasValue && ActiveCommand.UseOrtho && LastPoint.HasValue)
        {
            var lp = LastPoint.Value;
            if (OrthoOn)
            {
                w = Math.Abs(w.X - lp.X) > Math.Abs(w.Y - lp.Y) ? new Point(w.X, lp.Y) : new Point(lp.X, w.Y);
            }
            else if (PolarOn)
            {
                double dist = (w - lp).Length;
                if (dist > 1e-9)
                {
                    double ang = Geo2.AngleDeg(lp, w);
                    double nearest = Math.Round(ang / 45.0) * 45.0;
                    if (Math.Abs(ang - nearest) <= 3.5)
                    {
                        _polarAngleDeg = Geo2.NormDeg(nearest);
                        w = Geo2.Polar(lp, dist, _polarAngleDeg.Value);
                    }
                }
            }
        }
        _cursorWorld = w;
        _hover = InSelectMode && !_winStart.HasValue && !_panning ? HitTest(View.ToWorld(pos)) : null;
        CursorMoved?.Invoke(w);
        InvalidateVisual();
    }

    bool IsSnapEnabled(SnapKind k) => k switch
    {
        SnapKind.End => Osnap.HasFlag(OsnapFlags.End),
        SnapKind.Mid => Osnap.HasFlag(OsnapFlags.Mid),
        SnapKind.Center => Osnap.HasFlag(OsnapFlags.Center),
        SnapKind.Quadrant => Osnap.HasFlag(OsnapFlags.Quadrant),
        SnapKind.Node => Osnap.HasFlag(OsnapFlags.Node),
        SnapKind.Insert => Osnap.HasFlag(OsnapFlags.Insert),
        SnapKind.Intersection => Osnap.HasFlag(OsnapFlags.Intersection),
        SnapKind.Perpendicular => Osnap.HasFlag(OsnapFlags.Perpendicular),
        SnapKind.Nearest => Osnap.HasFlag(OsnapFlags.Nearest),
        _ => false
    };

    SnapPoint? FindSnap(Point screen)
    {
        if (Osnap == OsnapFlags.None) return null;
        const double aperture = 11;
        var w = View.ToWorld(screen);
        double tol = aperture / View.Scale;
        SnapPoint? best = null; double bestD = double.MaxValue;
        var nearbySegs = new List<(Point A, Point B)>();

        bool needSegs = Osnap.HasFlag(OsnapFlags.Intersection) || Osnap.HasFlag(OsnapFlags.Perpendicular) || Osnap.HasFlag(OsnapFlags.Nearest);

        foreach (var e in Doc.Entities)
        {
            if (!Doc.IsVisible(e)) continue;
            var b = e.Bounds;
            if (b.IsEmpty) continue;
            if (w.X < b.Left - tol || w.X > b.Right + tol || w.Y < b.Top - tol || w.Y > b.Bottom + tol) continue;

            foreach (var sp in e.SnapPoints())
            {
                if (!IsSnapEnabled(sp.Kind)) continue;
                double d = (sp.P - w).Length;
                if (d < tol && d < bestD) { bestD = d; best = sp; }
            }

            if (needSegs && nearbySegs.Count < 80)
            {
                if (e is LineEnt ln) nearbySegs.Add((ln.P1, ln.P2));
                else if (e is PolylineEnt pl)
                {
                    int n = pl.Points.Count;
                    int segs = pl.Closed ? n : n - 1;
                    for (int i = 0; i < segs && nearbySegs.Count < 80; i++)
                    {
                        var a = pl.Points[i]; var q = pl.Points[(i + 1) % n];
                        if (Geo2.DistPointSeg(w, a, q) <= tol * 1.5) nearbySegs.Add((a, q));
                    }
                }
            }
        }

        // Giao điểm (Intersection) giữa các đoạn gần con trỏ
        if (Osnap.HasFlag(OsnapFlags.Intersection) && nearbySegs.Count >= 2)
        {
            for (int i = 0; i < nearbySegs.Count; i++)
            {
                for (int j = i + 1; j < nearbySegs.Count; j++)
                {
                    var inter = Geo2.SegSegIntersection(nearbySegs[i].A, nearbySegs[i].B, nearbySegs[j].A, nearbySegs[j].B);
                    if (inter.HasValue)
                    {
                        double d = (inter.Value - w).Length;
                        if (d < tol && d < bestD) { bestD = d; best = new SnapPoint(inter.Value, SnapKind.Intersection); }
                    }
                }
            }
        }

        // Vuông góc (Perpendicular) từ điểm cuối cùng (LastPoint) xuống đoạn gần con trỏ
        if (Osnap.HasFlag(OsnapFlags.Perpendicular) && LastPoint.HasValue && nearbySegs.Count > 0)
        {
            foreach (var (a, b) in nearbySegs)
            {
                var foot = Geo2.ProjectPointSeg(LastPoint.Value, a, b, clamp: false);
                if (foot.HasValue)
                {
                    double d = (foot.Value - w).Length;
                    if (d < tol && d < bestD) { bestD = d; best = new SnapPoint(foot.Value, SnapKind.Perpendicular); }
                }
            }
        }

        // Bắt điểm vào đỉnh tạm của lệnh đang vẽ
        if (ActiveCommand != null && Osnap.HasFlag(OsnapFlags.End))
        {
            foreach (var p in ActiveCommand.TempSnapPoints())
            {
                double d = (p - w).Length;
                if (d < tol && d < bestD) { bestD = d; best = new SnapPoint(p, SnapKind.End); }
            }
        }

        // Điểm gần nhất (Nearest) — ưu tiên thấp nhất, chỉ dùng nếu không có điểm bắt chính xác nào khác
        if (!best.HasValue && Osnap.HasFlag(OsnapFlags.Nearest) && nearbySegs.Count > 0)
        {
            foreach (var (a, b) in nearbySegs)
            {
                var near = Geo2.ProjectPointSeg(w, a, b, clamp: true);
                if (near.HasValue)
                {
                    double d = (near.Value - w).Length;
                    if (d < tol && d < bestD) { bestD = d; best = new SnapPoint(near.Value, SnapKind.Nearest); }
                }
            }
        }

        return best;
    }

    public void EditText(TextEnt te)
    {
        if (AskFields == null) return;
        var r = AskFields("Sửa văn bản", new[] { "Nội dung", "Chiều cao chữ", "Góc xoay (độ)", "Font chữ" },
            new[] { te.Text, te.Height.ToString(CultureInfo.InvariantCulture), te.Rotation.ToString(CultureInfo.InvariantCulture), te.FontName ?? "Arial" });
        if (r == null) return;
        Doc.BeginChange();
        var target = Doc.Entities.OfType<TextEnt>().FirstOrDefault(x => ReferenceEquals(x, te)) ?? te;
        target.Text = r[0];
        if (double.TryParse(r[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var h) && h > 0) target.Height = h;
        if (double.TryParse(r[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var a)) target.Rotation = a;
        if (!string.IsNullOrWhiteSpace(r[3])) target.FontName = r[3].Trim();
        target.InvalidateBounds();
        Doc.EndChange();
    }

    // =============================== Vẽ ===============================
    protected override void OnRender(DrawingContext dc)
    {
        var rect = new Rect(0, 0, ActualWidth, ActualHeight);
        dc.DrawRectangle(new SolidColorBrush(BackColor), null, rect);
        if (GridOn) DrawGrid(dc, rect);

        var vis = new Rect(View.ToWorld(new Point(0, ActualHeight)), View.ToWorld(new Point(ActualWidth, 0)));
        double pad = 2 / View.Scale; vis.Inflate(pad, pad);
        double minWorldSize = 0.5 / View.Scale; // LOD: bỏ qua chi tiết siêu nhỏ < 0.5px khi phóng xa bản vẽ nặng

        foreach (var pass in new[] { 0, 1 })
            foreach (var e in Doc.Entities)
            {
                if ((e is HatchEnt) != (pass == 0)) continue;
                if (!Doc.IsVisible(e)) continue;
                var b = e.Bounds;
                if (b.IsEmpty || !vis.IntersectsWith(b)) continue;
                if (e is not PointEnt && b.Width < minWorldSize && b.Height < minWorldSize) continue;

                var col = Doc.ColorOf(e);
                double lw = e.LineWeight > 0 ? e.LineWeight : (Doc.GetLayer(e.Layer)?.LineWeight ?? 0);
                e.Render(dc, View, PenFor(col, lw), null);
            }

        int grips = 0;
        foreach (var e in Selection)
        {
            if (!Doc.IsVisible(e)) continue;
            var col = Doc.ColorOf(e);
            var dash = new Pen(new SolidColorBrush(Color.FromRgb((byte)((col.R + 255) / 2), (byte)((col.G + 255) / 2), (byte)((col.B + 255) / 2))), 2)
            { DashStyle = new DashStyle(new double[] { 3, 2 }, 0) };
            e.Render(dc, View, dash, null);
            if (grips < 400)
                foreach (var sp in e.SnapPoints())
                {
                    if (sp.Kind == SnapKind.Mid) continue;
                    var s = View.ToScreen(sp.P);
                    dc.DrawRectangle(GripBrush, null, new Rect(s.X - 3.5, s.Y - 3.5, 7, 7));
                    if (++grips >= 400) break;
                }
        }
        if (_hover != null && !Selection.Contains(_hover))
            _hover.Render(dc, View, PenFor(Doc.ColorOf(_hover), 0.6), null);

        // Đường gióng Polar Tracking (F10)
        if (_polarAngleDeg.HasValue && LastPoint.HasValue && ActiveCommand != null && !ActiveCommand.SelectPhase)
        {
            var p0 = View.ToScreen(LastPoint.Value);
            var dir = View.ToScreen(Geo2.Polar(LastPoint.Value, 100, _polarAngleDeg.Value)) - p0;
            if (dir.Length > 1e-6)
            {
                dir.Normalize();
                dc.DrawLine(PolarPen, p0 - dir * 2000, p0 + dir * 2000);
            }
        }

        ActiveCommand?.Preview(dc, View, _cursorWorld);

        if (_winStart.HasValue && _mouseInside)
        {
            var r = new Rect(_winStart.Value, _mouse);
            bool crossing = _mouse.X < _winStart.Value.X;
            dc.DrawRectangle(crossing ? CrossBrush : WinBrush, crossing ? CrossWinPen : WinPen, r);
        }

        DrawUcs(dc);

        if (_mouseInside && !_panning)
        {
            if (_snap.HasValue)
            {
                var sc = View.ToScreen(_snap.Value.P);
                DrawSnapMarker(dc, sc, _snap.Value.Kind);
            }
            var m = (ActiveCommand != null && !ActiveCommand.SelectPhase) ? View.ToScreen(_cursorWorld) : _mouse;
            double L = 4000;
            dc.DrawLine(CrossPen, new Point(m.X - L, m.Y), new Point(m.X + L, m.Y));
            dc.DrawLine(CrossPen, new Point(m.X, m.Y - L), new Point(m.X, m.Y + L));
            if (InSelectMode) dc.DrawRectangle(null, CrossPen, new Rect(m.X - 5, m.Y - 5, 10, 10));
        }
    }

    void DrawGrid(DrawingContext dc, Rect rect)
    {
        double target = 50 / View.Scale;
        double p10 = Math.Pow(10, Math.Floor(Math.Log10(target)));
        double step = p10;
        foreach (var k in new[] { 1.0, 2.0, 5.0, 10.0 }) { if (p10 * k >= target) { step = p10 * k; break; } }
        var w0 = View.ToWorld(new Point(0, rect.Height));
        var w1 = View.ToWorld(new Point(rect.Width, 0));
        long i0 = (long)Math.Floor(w0.X / step), i1 = (long)Math.Ceiling(w1.X / step);
        long j0 = (long)Math.Floor(w0.Y / step), j1 = (long)Math.Ceiling(w1.Y / step);
        if (i1 - i0 > 400 || j1 - j0 > 400) return;
        for (long i = i0; i <= i1; i++)
        {
            double x = Math.Round(i * step * View.Scale + View.Tx) + 0.5;
            dc.DrawLine(i % 5 == 0 ? GridMajor : GridMinor, new Point(x, 0), new Point(x, rect.Height));
        }
        for (long j = j0; j <= j1; j++)
        {
            double y = Math.Round(-j * step * View.Scale + View.Ty) + 0.5;
            dc.DrawLine(j % 5 == 0 ? GridMajor : GridMinor, new Point(0, y), new Point(rect.Width, y));
        }
    }

    void DrawUcs(DrawingContext dc)
    {
        double ox = 50, oy = ActualHeight - 45;
        dc.DrawLine(UcsPen, new Point(ox, oy), new Point(ox + 52, oy));
        dc.DrawLine(UcsPen, new Point(ox, oy), new Point(ox, oy - 52));
        dc.DrawRectangle(null, UcsPen, new Rect(ox - 4, oy - 4, 8, 8));
        var ftx = new FormattedText("X", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, UiFace, 14, UcsPen.Brush, 1.0);
        var fty = new FormattedText("Y", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, UiFace, 14, UcsPen.Brush, 1.0);
        dc.DrawText(ftx, new Point(ox + 56, oy - 10));
        dc.DrawText(fty, new Point(ox - 4, oy - 74));
    }

    static string SnapLabel(SnapKind k) => k switch
    {
        SnapKind.End => "Đầu mút",
        SnapKind.Mid => "Trung điểm",
        SnapKind.Center => "Tâm",
        SnapKind.Quadrant => "Phần tư",
        SnapKind.Node => "Điểm",
        SnapKind.Insert => "Điểm chèn",
        SnapKind.Intersection => "Giao điểm",
        SnapKind.Perpendicular => "Vuông góc",
        SnapKind.Nearest => "Gần nhất",
        _ => ""
    };

    static void DrawSnapMarker(DrawingContext dc, Point c, SnapKind k)
    {
        const double s = 6;
        switch (k)
        {
            case SnapKind.Mid:
                var tri = new StreamGeometry();
                using (var ctx = tri.Open())
                {
                    ctx.BeginFigure(new Point(c.X, c.Y - s), false, true);
                    ctx.LineTo(new Point(c.X + s, c.Y + s), true, false);
                    ctx.LineTo(new Point(c.X - s, c.Y + s), true, false);
                }
                dc.DrawGeometry(null, SnapPen, tri); break;
            case SnapKind.Center:
                dc.DrawEllipse(null, SnapPen, c, s, s); break;
            case SnapKind.Quadrant:
                var dia = new StreamGeometry();
                using (var ctx = dia.Open())
                {
                    ctx.BeginFigure(new Point(c.X, c.Y - s), false, true);
                    ctx.LineTo(new Point(c.X + s, c.Y), true, false);
                    ctx.LineTo(new Point(c.X, c.Y + s), true, false);
                    ctx.LineTo(new Point(c.X - s, c.Y), true, false);
                }
                dc.DrawGeometry(null, SnapPen, dia); break;
            case SnapKind.Intersection:
                dc.DrawLine(SnapPen, new Point(c.X - s, c.Y - s), new Point(c.X + s, c.Y + s));
                dc.DrawLine(SnapPen, new Point(c.X - s, c.Y + s), new Point(c.X + s, c.Y - s)); break;
            case SnapKind.Perpendicular:
                dc.DrawLine(SnapPen, new Point(c.X - s, c.Y + s), new Point(c.X + s, c.Y + s));
                dc.DrawLine(SnapPen, new Point(c.X - s, c.Y - s), new Point(c.X - s, c.Y + s));
                dc.DrawLine(SnapPen, new Point(c.X - s, c.Y), new Point(c.X, c.Y));
                dc.DrawLine(SnapPen, new Point(c.X, c.Y), new Point(c.X, c.Y + s)); break;
            case SnapKind.Nearest:
                var hg = new StreamGeometry();
                using (var ctx = hg.Open())
                {
                    ctx.BeginFigure(new Point(c.X - s, c.Y - s), false, true);
                    ctx.LineTo(new Point(c.X + s, c.Y - s), true, false);
                    ctx.LineTo(new Point(c.X - s, c.Y + s), true, false);
                    ctx.LineTo(new Point(c.X + s, c.Y + s), true, false);
                }
                dc.DrawGeometry(null, SnapPen, hg); break;
            case SnapKind.Node:
                dc.DrawEllipse(null, SnapPen, c, s, s);
                dc.DrawLine(SnapPen, new Point(c.X - s, c.Y - s), new Point(c.X + s, c.Y + s));
                dc.DrawLine(SnapPen, new Point(c.X - s, c.Y + s), new Point(c.X + s, c.Y - s)); break;
            case SnapKind.Insert:
                dc.DrawRectangle(null, SnapPen, new Rect(c.X - s, c.Y - s, s * 2, s));
                dc.DrawRectangle(null, SnapPen, new Rect(c.X - s, c.Y, s, s)); break;
            default:
                dc.DrawRectangle(null, SnapPen, new Rect(c.X - s, c.Y - s, s * 2, s * 2)); break;
        }

        // Nhãn loại bắt điểm ngay cạnh con trỏ
        string label = SnapLabel(k);
        if (!string.IsNullOrEmpty(label))
        {
            var ft = new FormattedText(label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, UiFace, 11, SnapPen.Brush, 1.0);
            var tipRect = new Rect(c.X + 11, c.Y - 22, ft.Width + 10, ft.Height + 4);
            dc.DrawRoundedRectangle(SnapTipBg, SnapTipBorder, tipRect, 2, 2);
            dc.DrawText(ft, new Point(tipRect.X + 5, tipRect.Y + 2));
        }
    }
}
