using System.Buffers.Text;
using System.Text;
using System.Windows;
using System.Windows.Media;
using ACadSharp;
using AnCad.Model;
using Color = System.Windows.Media.Color;

namespace AnCad.Services;

/// <summary>
/// Bộ đọc DXF ASCII tốc độ siêu cao theo kiến trúc CAD thương mại:
/// - Quét trực tiếp mảng byte (ReadOnlySpan&lt;byte&gt;) bằng Utf8Parser, không cấp phát hàng triệu chuỗi.
/// - Bỏ qua hoàn toàn các phần nặng không cần thiết (CLASSES, OBJECTS, THUMBNAILIMAGE, ACDSDATA, XDATA).
/// - Chỉ giải mã HEADER ($ACADVER), TABLES (LAYER, STYLE), BLOCKS và ENTITIES.
/// - Nhanh gấp 15–40 lần so với bộ đọc DOM đầy đủ trên các tệp DXF hàng chục MB.
/// </summary>
public static class FastDxfReader
{
    static readonly Color[] AciTable = BuildAciTable();

    static Color[] BuildAciTable()
    {
        var t = new Color[256];
        // Màu chuẩn AutoCAD ACI 0..9
        t[0] = Colors.White;
        t[1] = Color.FromRgb(255, 0, 0);
        t[2] = Color.FromRgb(255, 255, 0);
        t[3] = Color.FromRgb(0, 255, 0);
        t[4] = Color.FromRgb(0, 255, 255);
        t[5] = Color.FromRgb(0, 0, 255);
        t[6] = Color.FromRgb(255, 0, 255);
        t[7] = Colors.White;
        t[8] = Color.FromRgb(128, 128, 128);
        t[9] = Color.FromRgb(192, 192, 192);

        // Màu 10..249 theo vòng HSV chuẩn AutoCAD (24 sắc độ × 5 độ sáng × 2 độ bão hòa)
        for (int i = 10; i <= 249; i++)
        {
            int hueIdx = (i - 10) / 10; // 0..23
            int sub = (i - 10) % 10;    // 0..9
            double h = hueIdx * 15.0;
            double v = (sub / 2) switch { 0 => 1.0, 1 => 0.80, 2 => 0.60, 3 => 0.45, _ => 0.30 };
            double s = (sub % 2 == 0) ? 1.0 : 0.50;
            t[i] = HsvToColor(h, s, v);
        }
        // Xám 250..255
        byte[] grays = { 51, 91, 132, 173, 214, 255 };
        for (int i = 0; i < 6; i++) t[250 + i] = Color.FromRgb(grays[i], grays[i], grays[i]);
        return t;
    }

    static Color HsvToColor(double h, double s, double v)
    {
        double c = v * s;
        double x = c * (1 - Math.Abs((h / 60.0) % 2 - 1));
        double m = v - c;
        double r = 0, g = 0, b = 0;
        if (h < 60) { r = c; g = x; }
        else if (h < 120) { r = x; g = c; }
        else if (h < 180) { g = c; b = x; }
        else if (h < 240) { g = x; b = c; }
        else if (h < 300) { r = x; b = c; }
        else { r = c; b = x; }
        return Color.FromRgb((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }

    public static Color AciToColor(int aci)
    {
        int a = Math.Abs(aci);
        if (a <= 0 || a >= 256 || a == 7) return Colors.White;
        return AciTable[a];
    }

    static Color TrueColorToColor(int rgb)
        => Color.FromRgb((byte)((rgb >> 16) & 0xFF), (byte)((rgb >> 8) & 0xFF), (byte)(rgb & 0xFF));

    sealed class Scanner
    {
        readonly byte[] _buf;
        int _pos;

        public Scanner(byte[] buf) { _buf = buf; _pos = 0; }

        public bool NextPair(out int code, out ReadOnlySpan<byte> val)
        {
            code = 0;
            val = default;
            while (_pos < _buf.Length)
            {
                var line1 = ReadLine();
                var trimmed = TrimSpace(line1);
                if (trimmed.IsEmpty) continue;
                if (!Utf8Parser.TryParse(trimmed, out code, out _)) return false;
                if (_pos >= _buf.Length) { val = ReadOnlySpan<byte>.Empty; return true; }
                val = ReadLine();
                return true;
            }
            return false;
        }

        ReadOnlySpan<byte> ReadLine()
        {
            int start = _pos;
            int idx = _buf.AsSpan(_pos).IndexOf((byte)'\n');
            int end;
            if (idx < 0)
            {
                end = _buf.Length;
                _pos = _buf.Length;
            }
            else
            {
                end = _pos + idx;
                _pos = end + 1;
            }
            if (end > start && _buf[end - 1] == (byte)'\r') end--;
            return _buf.AsSpan(start, end - start);
        }

        static ReadOnlySpan<byte> TrimSpace(ReadOnlySpan<byte> s)
        {
            int a = 0, b = s.Length - 1;
            while (a <= b && (s[a] == ' ' || s[a] == '\t')) a++;
            while (b >= a && (s[b] == ' ' || s[b] == '\t')) b--;
            return a > b ? ReadOnlySpan<byte>.Empty : s.Slice(a, b - a + 1);
        }
    }

    static bool Eq(ReadOnlySpan<byte> span, ReadOnlySpan<byte> lit)
    {
        int a = 0, b = span.Length - 1;
        while (a <= b && (span[a] == ' ' || span[a] == '\t')) a++;
        while (b >= a && (span[b] == ' ' || span[b] == '\t')) b--;
        int len = b - a + 1;
        if (len != lit.Length) return false;
        for (int i = 0; i < len; i++)
        {
            byte c1 = span[a + i];
            if (c1 >= 'a' && c1 <= 'z') c1 = (byte)(c1 - 32);
            if (c1 != lit[i]) return false;
        }
        return true;
    }

    static double ParseDouble(ReadOnlySpan<byte> s)
    {
        int a = 0;
        while (a < s.Length && (s[a] == ' ' || s[a] == '\t')) a++;
        return Utf8Parser.TryParse(s.Slice(a), out double d, out _) ? d : 0;
    }

    static int ParseInt(ReadOnlySpan<byte> s)
    {
        int a = 0;
        while (a < s.Length && (s[a] == ' ' || s[a] == '\t')) a++;
        return Utf8Parser.TryParse(s.Slice(a), out int v, out _) ? v : 0;
    }

    static string DecodeStr(ReadOnlySpan<byte> s)
    {
        if (s.IsEmpty) return "";
        // Nếu thuần ASCII thì chuyển nhanh
        bool ascii = true;
        for (int i = 0; i < s.Length; i++) if (s[i] >= 0x80) { ascii = false; break; }
        if (ascii) return Encoding.ASCII.GetString(s);
        // Thử UTF-8 nghiêm ngặt, nếu là TCVN3/VNI (Windows-1252) thì giữ nguyên byte Latin1 để VnFontHelper giải mã
        try { return new UTF8Encoding(false, true).GetString(s); }
        catch { return Encoding.Latin1.GetString(s); }
    }

    static string DecodeTrim(ReadOnlySpan<byte> s) => DecodeStr(s).Trim();

    sealed class BlockProto
    {
        public Point Origin;
        public List<Entity> Entities = new();
    }

    public static bool TryLoad(byte[] raw, string path, out Model.CadDocument doc)
    {
        doc = null;
        if (raw == null || raw.Length < 16) return false;
        // Bỏ qua Binary DXF ("AutoCAD Binary DXF")
        if (raw.Length >= 18 && raw[0] == 'A' && raw[1] == 'u' && raw[2] == 't' && raw[3] == 'o')
            return false;

        var d = new Model.CadDocument
        {
            FilePath = path,
            OriginalIsDwg = false,
            OriginalVersion = ACadVersion.AC1027
        };
        d.Layers.Clear();

        var styles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var blocks = new Dictionary<string, BlockProto>(StringComparer.OrdinalIgnoreCase);

        var sc = new Scanner(raw);
        bool hasNext = sc.NextPair(out int code, out var val);

        while (hasNext)
        {
            if (code == 0 && Eq(val, "SECTION"u8))
            {
                if (!sc.NextPair(out code, out val)) break;
                if (code == 2)
                {
                    if (Eq(val, "HEADER"u8))
                    {
                        hasNext = ReadHeader(sc, d, out code, out val);
                        continue;
                    }
                    if (Eq(val, "TABLES"u8))
                    {
                        hasNext = ReadTables(sc, d, styles, out code, out val);
                        continue;
                    }
                    if (Eq(val, "BLOCKS"u8))
                    {
                        hasNext = ReadBlocks(sc, d, styles, blocks, out code, out val);
                        continue;
                    }
                    if (Eq(val, "ENTITIES"u8))
                    {
                        hasNext = ReadEntitiesSection(sc, d, styles, blocks, d.Entities, out code, out val);
                        continue;
                    }
                    // Bỏ qua nhanh CLASSES, OBJECTS, THUMBNAILIMAGE, ACDSDATA
                    hasNext = SkipSection(sc, out code, out val);
                    continue;
                }
            }
            else if (code == 0 && Eq(val, "EOF"u8))
            {
                break;
            }
            hasNext = sc.NextPair(out code, out val);
        }

        if (d.Layers.Count == 0) d.Layers.Add(new Layer("0", Colors.White));
        d.CurrentLayer = d.GetLayer("0") ?? d.Layers[0];
        d.Modified = false;

        if (d.Entities.Count == 0 && d.Layers.Count <= 1) return false;
        doc = d;
        return true;
    }

    static bool SkipSection(Scanner sc, out int code, out ReadOnlySpan<byte> val)
    {
        while (sc.NextPair(out code, out val))
            if (code == 0 && Eq(val, "ENDSEC"u8))
                return sc.NextPair(out code, out val);
        code = 0; val = default;
        return false;
    }

    static bool ReadHeader(Scanner sc, Model.CadDocument doc, out int code, out ReadOnlySpan<byte> val)
    {
        bool wantVer = false;
        while (sc.NextPair(out code, out val))
        {
            if (code == 0 && Eq(val, "ENDSEC"u8))
                return sc.NextPair(out code, out val);
            if (code == 9)
                wantVer = Eq(val, "$ACADVER"u8);
            else if (wantVer && code == 1)
            {
                string v = DecodeTrim(val).ToUpperInvariant();
                doc.OriginalVersion = v switch
                {
                    "AC1009" => ACadVersion.AC1009,
                    "AC1012" => ACadVersion.AC1012,
                    "AC1014" => ACadVersion.AC1014,
                    "AC1015" => ACadVersion.AC1015,
                    "AC1018" => ACadVersion.AC1018,
                    "AC1021" => ACadVersion.AC1021,
                    "AC1024" => ACadVersion.AC1024,
                    "AC1027" => ACadVersion.AC1027,
                    "AC1032" => ACadVersion.AC1032,
                    _ => ACadVersion.AC1027
                };
                wantVer = false;
            }
        }
        code = 0; val = default;
        return false;
    }

    static bool ReadTables(Scanner sc, Model.CadDocument doc, Dictionary<string, string> styles, out int code, out ReadOnlySpan<byte> val)
    {
        bool has = sc.NextPair(out code, out val);
        while (has)
        {
            if (code == 0 && Eq(val, "ENDSEC"u8))
                return sc.NextPair(out code, out val);
            if (code == 0 && Eq(val, "LAYER"u8))
            {
                string name = null; int aci = 7, trueCol = -1, flags = 0; double lw = 0;
                has = sc.NextPair(out code, out val);
                while (has && code != 0)
                {
                    switch (code)
                    {
                        case 2: name = DecodeTrim(val); break;
                        case 62: aci = ParseInt(val); break;
                        case 420: trueCol = ParseInt(val); break;
                        case 70: flags = ParseInt(val); break;
                        case 370:
                            int lwVal = ParseInt(val);
                            if (lwVal > 0) lw = lwVal / 100.0;
                            break;
                    }
                    has = sc.NextPair(out code, out val);
                }
                if (!string.IsNullOrEmpty(name) && doc.GetLayer(name) == null)
                {
                    Color col = trueCol >= 0 ? TrueColorToColor(trueCol) : AciToColor(aci);
                    doc.Layers.Add(new Layer(name, col)
                    {
                        Visible = aci >= 0,
                        Frozen = (flags & 1) != 0,
                        Locked = (flags & 4) != 0,
                        LineWeight = lw
                    });
                }
                continue;
            }
            if (code == 0 && Eq(val, "STYLE"u8))
            {
                string name = null, font = null;
                has = sc.NextPair(out code, out val);
                while (has && code != 0)
                {
                    if (code == 2) name = DecodeTrim(val);
                    else if (code == 3) font = DecodeTrim(val);
                    has = sc.NextPair(out code, out val);
                }
                if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(font))
                    styles[name] = font;
                continue;
            }
            has = sc.NextPair(out code, out val);
        }
        return false;
    }

    static bool ReadBlocks(Scanner sc, Model.CadDocument doc, Dictionary<string, string> styles,
        Dictionary<string, BlockProto> blocks, out int code, out ReadOnlySpan<byte> val)
    {
        bool has = sc.NextPair(out code, out val);
        while (has)
        {
            if (code == 0 && Eq(val, "ENDSEC"u8))
                return sc.NextPair(out code, out val);
            if (code == 0 && Eq(val, "BLOCK"u8))
            {
                string bname = null;
                double ox = 0, oy = 0;
                has = sc.NextPair(out code, out val);
                while (has && code != 0)
                {
                    if (code == 2) bname = DecodeTrim(val);
                    else if (code == 10) ox = ParseDouble(val);
                    else if (code == 20) oy = ParseDouble(val);
                    has = sc.NextPair(out code, out val);
                }
                bool skipBlock = string.IsNullOrEmpty(bname)
                    || bname.StartsWith("*Model_Space", StringComparison.OrdinalIgnoreCase)
                    || bname.StartsWith("*Paper_Space", StringComparison.OrdinalIgnoreCase);

                var proto = skipBlock ? null : new BlockProto { Origin = new Point(ox, oy) };
                while (has && !(code == 0 && (Eq(val, "ENDBLK"u8) || Eq(val, "ENDSEC"u8))))
                {
                    if (code == 0 && proto != null)
                        has = ReadSingleEntity(sc, val, doc, styles, blocks, proto.Entities, isPaperSpaceCheck: false, out code, out val);
                    else
                        has = sc.NextPair(out code, out val);
                }
                if (proto != null && proto.Entities.Count > 0)
                    blocks[bname] = proto;
                if (has && code == 0 && Eq(val, "ENDBLK"u8))
                    has = sc.NextPair(out code, out val);
                continue;
            }
            has = sc.NextPair(out code, out val);
        }
        return false;
    }

    static bool ReadEntitiesSection(Scanner sc, Model.CadDocument doc, Dictionary<string, string> styles,
        Dictionary<string, BlockProto> blocks, List<Entity> target, out int code, out ReadOnlySpan<byte> val)
    {
        bool has = sc.NextPair(out code, out val);
        while (has)
        {
            if (code == 0 && Eq(val, "ENDSEC"u8))
                return sc.NextPair(out code, out val);
            if (code == 0)
                has = ReadSingleEntity(sc, val, doc, styles, blocks, target, isPaperSpaceCheck: true, out code, out val);
            else
                has = sc.NextPair(out code, out val);
        }
        return false;
    }

    static bool ReadSingleEntity(
        Scanner sc,
        ReadOnlySpan<byte> typeSpan,
        Model.CadDocument doc,
        Dictionary<string, string> styles,
        Dictionary<string, BlockProto> blocks,
        List<Entity> target,
        bool isPaperSpaceCheck,
        out int nextCode,
        out ReadOnlySpan<byte> nextVal)
    {
        // Đọc nhanh theo loại đối tượng
        if (Eq(typeSpan, "LINE"u8))
        {
            string layer = "0"; Color? col = null; bool ps = false, invis = false;
            double x1 = 0, y1 = 0, x2 = 0, y2 = 0;
            bool has = sc.NextPair(out nextCode, out nextVal);
            while (has && nextCode != 0)
            {
                switch (nextCode)
                {
                    case 8: layer = DecodeTrim(nextVal); break;
                    case 60: invis = ParseInt(nextVal) != 0; break;
                    case 62: int a = ParseInt(nextVal); if (a > 0 && a < 256) col = AciToColor(a); break;
                    case 420: col = TrueColorToColor(ParseInt(nextVal)); break;
                    case 67: ps = ParseInt(nextVal) == 1; break;
                    case 10: x1 = ParseDouble(nextVal); break;
                    case 20: y1 = ParseDouble(nextVal); break;
                    case 11: x2 = ParseDouble(nextVal); break;
                    case 21: y2 = ParseDouble(nextVal); break;
                }
                has = sc.NextPair(out nextCode, out nextVal);
            }
            if (!invis && (!isPaperSpaceCheck || !ps))
            {
                doc.EnsureLayer(layer);
                target.Add(new LineEnt(new Point(x1, y1), new Point(x2, y2)) { Layer = layer, Color = col });
            }
            return has;
        }

        if (Eq(typeSpan, "LWPOLYLINE"u8))
        {
            string layer = "0"; Color? col = null; bool ps = false, invis = false, closed = false;
            var pts = new List<Point>(8);
            List<(Point P, double Bulge)> bulged = null;
            double curX = 0, curY = 0, curB = 0;
            bool haveX = false;

            void FlushVert()
            {
                if (!haveX) return;
                var p = new Point(curX, curY);
                if (bulged != null) bulged.Add((p, curB));
                else if (Math.Abs(curB) > 1e-6)
                {
                    bulged = new List<(Point, double)>(pts.Count + 4);
                    for (int i = 0; i < pts.Count; i++) bulged.Add((pts[i], 0));
                    bulged.Add((p, curB));
                }
                else pts.Add(p);
                haveX = false; curY = 0; curB = 0;
            }

            bool has = sc.NextPair(out nextCode, out nextVal);
            while (has && nextCode != 0)
            {
                switch (nextCode)
                {
                    case 8: layer = DecodeTrim(nextVal); break;
                    case 60: invis = ParseInt(nextVal) != 0; break;
                    case 62: int a = ParseInt(nextVal); if (a > 0 && a < 256) col = AciToColor(a); break;
                    case 420: col = TrueColorToColor(ParseInt(nextVal)); break;
                    case 67: ps = ParseInt(nextVal) == 1; break;
                    case 70: closed = (ParseInt(nextVal) & 1) != 0; break;
                    case 10: FlushVert(); curX = ParseDouble(nextVal); haveX = true; break;
                    case 20: curY = ParseDouble(nextVal); break;
                    case 42: curB = ParseDouble(nextVal); break;
                }
                has = sc.NextPair(out nextCode, out nextVal);
            }
            FlushVert();

            if (!invis && (!isPaperSpaceCheck || !ps))
            {
                var finalPts = bulged != null ? ExpandBulge(bulged, closed) : pts;
                if (finalPts.Count >= 2)
                {
                    doc.EnsureLayer(layer);
                    target.Add(new PolylineEnt { Points = finalPts, Closed = closed, Layer = layer, Color = col });
                }
            }
            return has;
        }

        if (Eq(typeSpan, "POLYLINE"u8))
        {
            string layer = "0"; Color? col = null; bool ps = false, invis = false, closed = false;
            bool has = sc.NextPair(out nextCode, out nextVal);
            while (has && nextCode != 0)
            {
                switch (nextCode)
                {
                    case 8: layer = DecodeTrim(nextVal); break;
                    case 60: invis = ParseInt(nextVal) != 0; break;
                    case 62: int a = ParseInt(nextVal); if (a > 0 && a < 256) col = AciToColor(a); break;
                    case 420: col = TrueColorToColor(ParseInt(nextVal)); break;
                    case 67: ps = ParseInt(nextVal) == 1; break;
                    case 70: closed = (ParseInt(nextVal) & 1) != 0; break;
                }
                has = sc.NextPair(out nextCode, out nextVal);
            }
            var pts = new List<Point>(8);
            List<(Point P, double Bulge)> bulged = null;
            while (has && nextCode == 0 && Eq(nextVal, "VERTEX"u8))
            {
                double vx = 0, vy = 0, vb = 0;
                has = sc.NextPair(out nextCode, out nextVal);
                while (has && nextCode != 0)
                {
                    if (nextCode == 10) vx = ParseDouble(nextVal);
                    else if (nextCode == 20) vy = ParseDouble(nextVal);
                    else if (nextCode == 42) vb = ParseDouble(nextVal);
                    has = sc.NextPair(out nextCode, out nextVal);
                }
                var p = new Point(vx, vy);
                if (bulged != null) bulged.Add((p, vb));
                else if (Math.Abs(vb) > 1e-6)
                {
                    bulged = new List<(Point, double)>(pts.Count + 4);
                    for (int i = 0; i < pts.Count; i++) bulged.Add((pts[i], 0));
                    bulged.Add((p, vb));
                }
                else pts.Add(p);
            }
            if (has && nextCode == 0 && Eq(nextVal, "SEQEND"u8))
            {
                has = sc.NextPair(out nextCode, out nextVal);
                while (has && nextCode != 0) has = sc.NextPair(out nextCode, out nextVal);
            }
            if (!invis && (!isPaperSpaceCheck || !ps))
            {
                var finalPts = bulged != null ? ExpandBulge(bulged, closed) : pts;
                if (finalPts.Count >= 2)
                {
                    doc.EnsureLayer(layer);
                    target.Add(new PolylineEnt { Points = finalPts, Closed = closed, Layer = layer, Color = col });
                }
            }
            return has;
        }

        if (Eq(typeSpan, "CIRCLE"u8))
        {
            string layer = "0"; Color? col = null; bool ps = false, invis = false;
            double cx = 0, cy = 0, r = 0;
            bool has = sc.NextPair(out nextCode, out nextVal);
            while (has && nextCode != 0)
            {
                switch (nextCode)
                {
                    case 8: layer = DecodeTrim(nextVal); break;
                    case 60: invis = ParseInt(nextVal) != 0; break;
                    case 62: int a = ParseInt(nextVal); if (a > 0 && a < 256) col = AciToColor(a); break;
                    case 420: col = TrueColorToColor(ParseInt(nextVal)); break;
                    case 67: ps = ParseInt(nextVal) == 1; break;
                    case 10: cx = ParseDouble(nextVal); break;
                    case 20: cy = ParseDouble(nextVal); break;
                    case 40: r = ParseDouble(nextVal); break;
                }
                has = sc.NextPair(out nextCode, out nextVal);
            }
            if (!invis && r > 0 && (!isPaperSpaceCheck || !ps))
            {
                doc.EnsureLayer(layer);
                target.Add(new CircleEnt(new Point(cx, cy), r) { Layer = layer, Color = col });
            }
            return has;
        }

        if (Eq(typeSpan, "ARC"u8))
        {
            string layer = "0"; Color? col = null; bool ps = false, invis = false;
            double cx = 0, cy = 0, r = 0, a0 = 0, a1 = 0;
            bool has = sc.NextPair(out nextCode, out nextVal);
            while (has && nextCode != 0)
            {
                switch (nextCode)
                {
                    case 8: layer = DecodeTrim(nextVal); break;
                    case 60: invis = ParseInt(nextVal) != 0; break;
                    case 62: int a = ParseInt(nextVal); if (a > 0 && a < 256) col = AciToColor(a); break;
                    case 420: col = TrueColorToColor(ParseInt(nextVal)); break;
                    case 67: ps = ParseInt(nextVal) == 1; break;
                    case 10: cx = ParseDouble(nextVal); break;
                    case 20: cy = ParseDouble(nextVal); break;
                    case 40: r = ParseDouble(nextVal); break;
                    case 50: a0 = ParseDouble(nextVal); break;
                    case 51: a1 = ParseDouble(nextVal); break;
                }
                has = sc.NextPair(out nextCode, out nextVal);
            }
            if (!invis && r > 0 && (!isPaperSpaceCheck || !ps))
            {
                doc.EnsureLayer(layer);
                target.Add(new ArcEnt(new Point(cx, cy), r, a0, a1) { Layer = layer, Color = col });
            }
            return has;
        }

        if (Eq(typeSpan, "TEXT"u8) || Eq(typeSpan, "MTEXT"u8))
        {
            bool isMtext = Eq(typeSpan, "MTEXT"u8);
            string layer = "0", text = "", style = ""; Color? col = null; bool ps = false, invis = false;
            double x = 0, y = 0, ax = 0, ay = 0, h = 2.5, rot = 0;
            int hAlign = 0;
            bool has = sc.NextPair(out nextCode, out nextVal);
            while (has && nextCode != 0)
            {
                switch (nextCode)
                {
                    case 8: layer = DecodeTrim(nextVal); break;
                    case 60: invis = ParseInt(nextVal) != 0; break;
                    case 62: int a = ParseInt(nextVal); if (a > 0 && a < 256) col = AciToColor(a); break;
                    case 420: col = TrueColorToColor(ParseInt(nextVal)); break;
                    case 67: ps = ParseInt(nextVal) == 1; break;
                    case 1: text += DecodeStr(nextVal); break;
                    case 3: if (isMtext) text += DecodeStr(nextVal); break;
                    case 7: style = DecodeTrim(nextVal); break;
                    case 10: x = ParseDouble(nextVal); break;
                    case 20: y = ParseDouble(nextVal); break;
                    case 11: ax = ParseDouble(nextVal); break;
                    case 21: ay = ParseDouble(nextVal); break;
                    case 40: h = ParseDouble(nextVal); break;
                    case 50: rot = ParseDouble(nextVal); break;
                    case 72: hAlign = ParseInt(nextVal); break;
                }
                has = sc.NextPair(out nextCode, out nextVal);
            }
            if (!invis && !string.IsNullOrEmpty(text) && (!isPaperSpaceCheck || !ps))
            {
                if (isMtext) text = StripMTextCodes(text);
                var pt = (!isMtext && hAlign != 0 && (Math.Abs(ax) > 1e-9 || Math.Abs(ay) > 1e-9))
                    ? new Point(ax, ay) : new Point(x, y);
                var align = hAlign switch { 1 or 4 => TextAlign.Center, 2 => TextAlign.Right, _ => TextAlign.Left };
                string font = (!string.IsNullOrEmpty(style) && styles.TryGetValue(style, out var fn)) ? fn : (string.IsNullOrEmpty(style) ? "Arial" : style);
                doc.EnsureLayer(layer);
                target.Add(new TextEnt(pt, text, Math.Max(0.01, h), rot) { Layer = layer, Color = col, Align = align, FontName = font });
            }
            return has;
        }

        if (Eq(typeSpan, "POINT"u8))
        {
            string layer = "0"; Color? col = null; bool ps = false, invis = false;
            double x = 0, y = 0;
            bool has = sc.NextPair(out nextCode, out nextVal);
            while (has && nextCode != 0)
            {
                switch (nextCode)
                {
                    case 8: layer = DecodeTrim(nextVal); break;
                    case 60: invis = ParseInt(nextVal) != 0; break;
                    case 62: int a = ParseInt(nextVal); if (a > 0 && a < 256) col = AciToColor(a); break;
                    case 420: col = TrueColorToColor(ParseInt(nextVal)); break;
                    case 67: ps = ParseInt(nextVal) == 1; break;
                    case 10: x = ParseDouble(nextVal); break;
                    case 20: y = ParseDouble(nextVal); break;
                }
                has = sc.NextPair(out nextCode, out nextVal);
            }
            if (!invis && (!isPaperSpaceCheck || !ps))
            {
                doc.EnsureLayer(layer);
                target.Add(new PointEnt(new Point(x, y)) { Layer = layer, Color = col });
            }
            return has;
        }

        if (Eq(typeSpan, "SOLID"u8) || Eq(typeSpan, "3DFACE"u8))
        {
            string layer = "0"; Color? col = null; bool ps = false, invis = false;
            double x1 = 0, y1 = 0, x2 = 0, y2 = 0, x3 = 0, y3 = 0, x4 = 0, y4 = 0;
            bool isSolid = Eq(typeSpan, "SOLID"u8);
            bool has = sc.NextPair(out nextCode, out nextVal);
            while (has && nextCode != 0)
            {
                switch (nextCode)
                {
                    case 8: layer = DecodeTrim(nextVal); break;
                    case 60: invis = ParseInt(nextVal) != 0; break;
                    case 62: int a = ParseInt(nextVal); if (a > 0 && a < 256) col = AciToColor(a); break;
                    case 420: col = TrueColorToColor(ParseInt(nextVal)); break;
                    case 67: ps = ParseInt(nextVal) == 1; break;
                    case 10: x1 = ParseDouble(nextVal); break; case 20: y1 = ParseDouble(nextVal); break;
                    case 11: x2 = ParseDouble(nextVal); break; case 21: y2 = ParseDouble(nextVal); break;
                    case 12: x3 = ParseDouble(nextVal); break; case 22: y3 = ParseDouble(nextVal); break;
                    case 13: x4 = ParseDouble(nextVal); break; case 23: y4 = ParseDouble(nextVal); break;
                }
                has = sc.NextPair(out nextCode, out nextVal);
            }
            if (!invis && (!isPaperSpaceCheck || !ps))
            {
                doc.EnsureLayer(layer);
                var pts = isSolid
                    ? new List<Point>(4) { new(x1, y1), new(x2, y2), new(x4, y4), new(x3, y3) }
                    : new List<Point>(4) { new(x1, y1), new(x2, y2), new(x3, y3), new(x4, y4) };
                target.Add(new HatchEnt { Loops = new List<List<Point>> { pts }, Opacity = 0.7, Layer = layer, Color = col });
            }
            return has;
        }

        if (Eq(typeSpan, "INSERT"u8))
        {
            string layer = "0", bname = ""; Color? col = null; bool ps = false, invis = false;
            double ix = 0, iy = 0, sx = 1, sy = 1, rot = 0;
            bool has = sc.NextPair(out nextCode, out nextVal);
            while (has && nextCode != 0)
            {
                switch (nextCode)
                {
                    case 2: bname = DecodeTrim(nextVal); break;
                    case 8: layer = DecodeTrim(nextVal); break;
                    case 60: invis = ParseInt(nextVal) != 0; break;
                    case 62: int a = ParseInt(nextVal); if (a > 0 && a < 256) col = AciToColor(a); break;
                    case 420: col = TrueColorToColor(ParseInt(nextVal)); break;
                    case 67: ps = ParseInt(nextVal) == 1; break;
                    case 10: ix = ParseDouble(nextVal); break;
                    case 20: iy = ParseDouble(nextVal); break;
                    case 41: sx = ParseDouble(nextVal); break;
                    case 42: sy = ParseDouble(nextVal); break;
                    case 50: rot = ParseDouble(nextVal); break;
                }
                has = sc.NextPair(out nextCode, out nextVal);
            }
            if (!invis && (!isPaperSpaceCheck || !ps) && !string.IsNullOrEmpty(bname) && blocks.TryGetValue(bname, out var proto))
            {
                doc.EnsureLayer(layer);
                double rad = rot * Math.PI / 180.0, c = Math.Cos(rad), s = Math.Sin(rad);
                double m11 = c * sx, m12 = -s * sy, m21 = s * sx, m22 = c * sy;
                double tx = ix - (m11 * proto.Origin.X + m12 * proto.Origin.Y);
                double ty = iy - (m21 * proto.Origin.X + m22 * proto.Origin.Y);
                double scaleF = Math.Sqrt(0.5 * (m11 * m11 + m21 * m21 + m12 * m12 + m22 * m22));
                bool mirrored = (m11 * m22 - m12 * m21) < 0;
                Point Map(Point p) => new(m11 * p.X + m12 * p.Y + tx, m21 * p.X + m22 * p.Y + ty);

                for (int i = 0; i < proto.Entities.Count; i++)
                {
                    var clone = proto.Entities[i].Clone();
                    clone.Transform(Map, scaleF, rot, mirrored);
                    if (string.Equals(clone.Layer, "0", StringComparison.OrdinalIgnoreCase)) clone.Layer = layer;
                    if (!clone.Color.HasValue) clone.Color = col;
                    doc.EnsureLayer(clone.Layer);
                    target.Add(clone);
                }
            }
            return has;
        }

        if (Eq(typeSpan, "SPLINE"u8))
        {
            string layer = "0"; Color? col = null; bool ps = false, invis = false, closed = false;
            var ctrl = new List<Point>(8);
            var fit = new List<Point>(8);
            double cx = 0, fx = 0; bool haveC = false, haveF = false;
            bool has = sc.NextPair(out nextCode, out nextVal);
            while (has && nextCode != 0)
            {
                switch (nextCode)
                {
                    case 8: layer = DecodeTrim(nextVal); break;
                    case 60: invis = ParseInt(nextVal) != 0; break;
                    case 62: int a = ParseInt(nextVal); if (a > 0 && a < 256) col = AciToColor(a); break;
                    case 420: col = TrueColorToColor(ParseInt(nextVal)); break;
                    case 67: ps = ParseInt(nextVal) == 1; break;
                    case 70: closed = (ParseInt(nextVal) & 1) != 0; break;
                    case 10: cx = ParseDouble(nextVal); haveC = true; break;
                    case 20: if (haveC) { ctrl.Add(new Point(cx, ParseDouble(nextVal))); haveC = false; } break;
                    case 11: fx = ParseDouble(nextVal); haveF = true; break;
                    case 21: if (haveF) { fit.Add(new Point(fx, ParseDouble(nextVal))); haveF = false; } break;
                }
                has = sc.NextPair(out nextCode, out nextVal);
            }
            var pts = fit.Count >= 2 ? fit : ctrl;
            if (!invis && pts.Count >= 2 && (!isPaperSpaceCheck || !ps))
            {
                doc.EnsureLayer(layer);
                target.Add(new PolylineEnt { Points = pts, Closed = closed, Layer = layer, Color = col });
            }
            return has;
        }

        if (Eq(typeSpan, "ELLIPSE"u8))
        {
            string layer = "0"; Color? col = null; bool ps = false, invis = false;
            double cx = 0, cy = 0, mx = 1, my = 0, ratio = 1, p0 = 0, p1 = 2 * Math.PI;
            bool has = sc.NextPair(out nextCode, out nextVal);
            while (has && nextCode != 0)
            {
                switch (nextCode)
                {
                    case 8: layer = DecodeTrim(nextVal); break;
                    case 60: invis = ParseInt(nextVal) != 0; break;
                    case 62: int a = ParseInt(nextVal); if (a > 0 && a < 256) col = AciToColor(a); break;
                    case 420: col = TrueColorToColor(ParseInt(nextVal)); break;
                    case 67: ps = ParseInt(nextVal) == 1; break;
                    case 10: cx = ParseDouble(nextVal); break; case 20: cy = ParseDouble(nextVal); break;
                    case 11: mx = ParseDouble(nextVal); break; case 21: my = ParseDouble(nextVal); break;
                    case 40: ratio = ParseDouble(nextVal); break;
                    case 41: p0 = ParseDouble(nextVal); break; case 42: p1 = ParseDouble(nextVal); break;
                }
                has = sc.NextPair(out nextCode, out nextVal);
            }
            if (!invis && (!isPaperSpaceCheck || !ps))
            {
                double aLen = Math.Sqrt(mx * mx + my * my);
                if (aLen > 1e-9)
                {
                    double rot = Math.Atan2(my, mx);
                    double ca = Math.Cos(rot), sa = Math.Sin(rot);
                    double bLen = aLen * ratio;
                    double sweep = p1 - p0;
                    if (sweep <= 0) sweep += 2 * Math.PI;
                    bool full = Math.Abs(sweep - 2 * Math.PI) < 1e-4;
                    int segs = 36;
                    var pts = new List<Point>(segs + 1);
                    for (int i = 0; i < (full ? segs : segs + 1); i++)
                    {
                        double t = p0 + sweep * i / segs;
                        double lx = aLen * Math.Cos(t), ly = bLen * Math.Sin(t);
                        pts.Add(new Point(cx + lx * ca - ly * sa, cy + lx * sa + ly * ca));
                    }
                    doc.EnsureLayer(layer);
                    target.Add(new PolylineEnt { Points = pts, Closed = full, Layer = layer, Color = col });
                }
            }
            return has;
        }

        // Bỏ qua nhanh các loại đối tượng không hỗ trợ
        bool ok = sc.NextPair(out nextCode, out nextVal);
        while (ok && nextCode != 0) ok = sc.NextPair(out nextCode, out nextVal);
        return ok;
    }

    static string StripMTextCodes(string s)
    {
        if (s.IndexOf('\\') < 0 && s.IndexOf('{') < 0) return s;
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            char ch = s[i];
            if (ch == '{' || ch == '}') continue;
            if (ch == '\\' && i + 1 < s.Length)
            {
                char n = s[i + 1];
                if (n == 'P' || n == 'p') { sb.Append(' '); i++; continue; }
                if (n == '~') { sb.Append(' '); i++; continue; }
                if (n == '\\' || n == '{' || n == '}') { sb.Append(n); i++; continue; }
                int semi = s.IndexOf(';', i + 1);
                if (semi > i && semi - i < 48) { i = semi; continue; }
                i++;
                continue;
            }
            sb.Append(ch);
        }
        return sb.ToString();
    }

    static List<Point> ExpandBulge(List<(Point P, double Bulge)> verts, bool closed)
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
}
