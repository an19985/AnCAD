using System.Windows;
using System.Windows.Media;
using AnCad.Model;

namespace AnCad.Controls;

/// <summary>
/// Bộ vẽ CAD trực tiếp ra bộ đệm điểm ảnh BGRA32 (WriteableBitmap) chạy trên luồng nền:
/// - Không đi qua MILCore/StreamGeometry của WPF khi bản vẽ có hàng trăm nghìn đối tượng.
/// - Sub-pixel LOD (&lt; 1.2 px vẽ trực tiếp 1 điểm ảnh O(1)), cắt tỉa Cohen-Sutherland + Bresenham.
/// - Chữ nhỏ khi phóng xa vẽ nét gạch đơn giản; chữ đủ lớn (&gt;= 4.5 px, tối đa 600 chữ) trả về để vẽ ClearType sắc nét.
/// </summary>
internal sealed class CadRasterizer
{
    public readonly record struct LayerStyle(bool Shown, uint Bgra, Color Color, int Thickness);
    public readonly record struct TextItem(TextEnt Ent, Color Color);

    public sealed class RenderResult
    {
        public uint[] Pixels;
        public int Width;
        public int Height;
        public double DpiScale;
        public ViewXf View;
        public int DocVersion;
        public List<TextItem> VisibleTexts;
        public double ElapsedMs;
    }

    public static uint PackPbgra(Color c, byte alpha = 255)
    {
        if (alpha == 255)
            return 0xFF000000u | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
        uint r = (uint)(c.R * alpha / 255);
        uint g = (uint)(c.G * alpha / 255);
        uint b = (uint)(c.B * alpha / 255);
        return ((uint)alpha << 24) | (r << 16) | (g << 8) | b;
    }

    public static Dictionary<string, LayerStyle> SnapshotLayers(CadDocument doc, double dpi)
    {
        var map = new Dictionary<string, LayerStyle>(doc.Layers.Count, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < doc.Layers.Count; i++)
        {
            var l = doc.Layers[i];
            if (l.Name == null || map.ContainsKey(l.Name)) continue;
            int thick = l.LineWeight > 0 ? Math.Clamp((int)Math.Round(l.LineWeight * 3.5 * dpi), 1, 5) : 1;
            map[l.Name] = new LayerStyle(l.IsShown, PackPbgra(l.Color), l.Color, thick);
        }
        return map;
    }

    public static RenderResult Render(
        Entity[] entities,
        SpatialGrid spatial,
        Dictionary<string, LayerStyle> layers,
        ViewXf dipView,
        int pixelW,
        int pixelH,
        double dpiScale,
        int docVersion,
        uint[] reusePixels,
        CancellationToken ct)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        int totalPx = pixelW * pixelH;
        uint[] pixels = (reusePixels != null && reusePixels.Length == totalPx) ? reusePixels : new uint[totalPx];
        Array.Clear(pixels, 0, totalPx);

        // Biến đổi từ thế giới sang tọa độ điểm ảnh vật lý
        double scale = dipView.Scale * dpiScale;
        double tx = dipView.Tx * dpiScale;
        double ty = dipView.Ty * dpiScale;

        double wLeft = (0 - tx) / scale;
        double wRight = (pixelW - tx) / scale;
        double wBottom = -(pixelH - ty) / scale;
        double wTop = -(0 - ty) / scale;
        var vis = new Rect(Math.Min(wLeft, wRight), Math.Min(wBottom, wTop),
            Math.Abs(wRight - wLeft), Math.Abs(wTop - wBottom));
        double pad = 2.0 / scale;
        vis.Inflate(pad, pad);

        double lodWorld = 1.15 / scale;
        var queryIndices = new List<int>(Math.Min(entities.Length, 4096));
        int[] stampBuf = null;
        int stampId = 0;
        bool all = spatial != null && spatial.IsValid(entities.Length, docVersion)
            ? spatial.QueryRectThreadSafe(vis, queryIndices, ref stampBuf, ref stampId, sortResults: false)
            : true;

        int count = all ? entities.Length : queryIndices.Count;
        var texts = new List<TextItem>(256);
        var hatches = new List<(HatchEnt H, Color C)>(64);
        var scanXs = new List<double>(32);

        // Lượt 1: tách Hatch và vẽ toàn bộ nét (Line/Polyline/Circle/Arc/Point) + chữ nhỏ trực tiếp vào buffer
        for (int k = 0; k < count; k++)
        {
            if ((k & 2047) == 0 && ct.IsCancellationRequested) return null;

            var e = all ? entities[k] : entities[queryIndices[k]];
            LayerStyle ls = default;
            bool hasLayer = e.Layer != null && layers.TryGetValue(e.Layer, out ls);
            if (hasLayer && !ls.Shown) continue;

            var b = e.Bounds;
            if (b.IsEmpty || !vis.IntersectsWith(b)) continue;

            Color col = e.Color ?? (hasLayer ? ls.Color : Colors.White);
            uint bgra = e.Color.HasValue ? PackPbgra(col) : (hasLayer ? ls.Bgra : 0xFFFFFFFFu);

            if (e is HatchEnt h)
            {
                if (b.Width >= lodWorld || b.Height >= lodWorld)
                    hatches.Add((h, col));
                else
                    PlotDot(pixels, pixelW, pixelH, (b.Left + b.Right) * 0.5 * scale + tx, -(b.Top + b.Bottom) * 0.5 * scale + ty, bgra);
                continue;
            }

            if (e is TextEnt t)
            {
                double hPx = t.Height * scale;
                if (hPx >= 4.5 * dpiScale)
                {
                    if (texts.Count < 600) texts.Add(new TextItem(t, col));
                }
                else if (hPx >= 0.8)
                {
                    // Vẽ 1 gạch mảnh đại diện cho văn bản khi phóng xa (nhanh hơn FormattedText 1000x)
                    double x0 = b.Left * scale + tx;
                    double x1 = b.Right * scale + tx;
                    double y = -(b.Top + b.Bottom) * 0.5 * scale + ty;
                    DrawLineClipped(pixels, pixelW, pixelH, x0, y, x1, y, bgra, 1);
                }
                continue;
            }

            // Sub-pixel LOD: đối tượng siêu nhỏ (< 1.15 px) vẽ trực tiếp 1 pixel thay vì duyệt hàng trăm đỉnh
            if (e is not PointEnt && b.Width < lodWorld && b.Height < lodWorld)
            {
                double cx = (b.Left + b.Right) * 0.5 * scale + tx;
                double cy = -(b.Top + b.Bottom) * 0.5 * scale + ty;
                PlotDot(pixels, pixelW, pixelH, cx, cy, bgra);
                continue;
            }

            int thick = e.LineWeight > 0
                ? Math.Clamp((int)Math.Round(e.LineWeight * 3.5 * dpiScale), 1, 5)
                : (hasLayer ? ls.Thickness : 1);

            switch (e)
            {
                case LineEnt ln:
                    DrawLineClipped(pixels, pixelW, pixelH,
                        ln.P1.X * scale + tx, -ln.P1.Y * scale + ty,
                        ln.P2.X * scale + tx, -ln.P2.Y * scale + ty, bgra, thick);
                    break;

                case PolylineEnt pl:
                {
                    var pts = pl.Points;
                    int n = pts.Count;
                    if (n < 2) break;
                    double px = pts[0].X * scale + tx;
                    double py = -pts[0].Y * scale + ty;
                    double firstX = px, firstY = py;
                    for (int i = 1; i < n; i++)
                    {
                        double nx = pts[i].X * scale + tx;
                        double ny = -pts[i].Y * scale + ty;
                        if (i == n - 1 || Math.Abs(nx - px) + Math.Abs(ny - py) >= 0.75)
                        {
                            DrawLineClipped(pixels, pixelW, pixelH, px, py, nx, ny, bgra, thick);
                            px = nx; py = ny;
                        }
                    }
                    if (pl.Closed && n > 2)
                        DrawLineClipped(pixels, pixelW, pixelH, px, py, firstX, firstY, bgra, thick);
                    break;
                }

                case CircleEnt ci:
                {
                    double rPx = ci.Radius * scale;
                    double cx = ci.Center.X * scale + tx;
                    double cy = -ci.Center.Y * scale + ty;
                    int segs = rPx < 6 ? 10 : rPx < 20 ? 20 : rPx < 70 ? 40 : 72;
                    double step = 2.0 * Math.PI / segs;
                    double prevX = cx + rPx, prevY = cy;
                    for (int i = 1; i <= segs; i++)
                    {
                        double a = i * step;
                        double nx = cx + rPx * Math.Cos(a);
                        double ny = cy - rPx * Math.Sin(a);
                        DrawLineClipped(pixels, pixelW, pixelH, prevX, prevY, nx, ny, bgra, thick);
                        prevX = nx; prevY = ny;
                    }
                    break;
                }

                case ArcEnt arc:
                {
                    double rPx = arc.Radius * scale;
                    double cx = arc.Center.X * scale + tx;
                    double cy = -arc.Center.Y * scale + ty;
                    double sweepDeg = arc.Sweep;
                    int segs = Math.Clamp((int)Math.Ceiling(sweepDeg / (rPx < 15 ? 18.0 : rPx < 60 ? 8.0 : 4.0)), 4, 72);
                    double a0 = arc.StartAngle * Math.PI / 180.0;
                    double dA = (sweepDeg * Math.PI / 180.0) / segs;
                    double prevX = cx + rPx * Math.Cos(a0);
                    double prevY = cy - rPx * Math.Sin(a0);
                    for (int i = 1; i <= segs; i++)
                    {
                        double a = a0 + i * dA;
                        double nx = cx + rPx * Math.Cos(a);
                        double ny = cy - rPx * Math.Sin(a);
                        DrawLineClipped(pixels, pixelW, pixelH, prevX, prevY, nx, ny, bgra, thick);
                        prevX = nx; prevY = ny;
                    }
                    break;
                }

                case PointEnt pt:
                {
                    double sx = pt.Position.X * scale + tx;
                    double sy = -pt.Position.Y * scale + ty;
                    double d = 3.0 * dpiScale;
                    DrawLineClipped(pixels, pixelW, pixelH, sx - d, sy - d, sx + d, sy + d, bgra, 1);
                    DrawLineClipped(pixels, pixelW, pixelH, sx - d, sy + d, sx + d, sy - d, bgra, 1);
                    break;
                }
            }
        }

        // Lượt 2: vẽ Hatch (trộn alpha phía sau hoặc hòa trộn lên các pixel trống/có sẵn)
        for (int i = 0; i < hatches.Count; i++)
        {
            if ((i & 63) == 0 && ct.IsCancellationRequested) return null;
            var (h, col) = hatches[i];
            byte alpha = (byte)Math.Clamp((int)Math.Round(h.Opacity * 255), 10, 240);
            FillHatch(pixels, pixelW, pixelH, h, scale, tx, ty, col, alpha, scanXs);
        }

        sw.Stop();
        return new RenderResult
        {
            Pixels = pixels,
            Width = pixelW,
            Height = pixelH,
            DpiScale = dpiScale,
            View = dipView,
            DocVersion = docVersion,
            VisibleTexts = texts,
            ElapsedMs = sw.Elapsed.TotalMilliseconds
        };
    }

    static void PlotDot(uint[] pixels, int w, int h, double x, double y, uint bgra)
    {
        int ix = (int)Math.Round(x), iy = (int)Math.Round(y);
        if ((uint)ix < (uint)w && (uint)iy < (uint)h)
            pixels[iy * w + ix] = bgra;
    }

    // Mã vùng Cohen-Sutherland
    const int OUT_LEFT = 1, OUT_RIGHT = 2, OUT_BOTTOM = 4, OUT_TOP = 8;

    static int OutCode(double x, double y, double maxX, double maxY)
    {
        int c = 0;
        if (x < 0) c |= OUT_LEFT;
        else if (x > maxX) c |= OUT_RIGHT;
        if (y < 0) c |= OUT_TOP;
        else if (y > maxY) c |= OUT_BOTTOM;
        return c;
    }

    static void DrawLineClipped(uint[] pixels, int w, int h, double x0, double y0, double x1, double y1, uint bgra, int thick)
    {
        double maxX = w - 1, maxY = h - 1;
        int c0 = OutCode(x0, y0, maxX, maxY);
        int c1 = OutCode(x1, y1, maxX, maxY);

        while (true)
        {
            if ((c0 | c1) == 0) break;
            if ((c0 & c1) != 0) return;

            int cout = c0 != 0 ? c0 : c1;
            double x = 0, y = 0;
            if ((cout & OUT_BOTTOM) != 0)
            {
                x = x0 + (x1 - x0) * (maxY - y0) / (y1 - y0);
                y = maxY;
            }
            else if ((cout & OUT_TOP) != 0)
            {
                x = x0 + (x1 - x0) * (0 - y0) / (y1 - y0);
                y = 0;
            }
            else if ((cout & OUT_RIGHT) != 0)
            {
                y = y0 + (y1 - y0) * (maxX - x0) / (x1 - x0);
                x = maxX;
            }
            else
            {
                y = y0 + (y1 - y0) * (0 - x0) / (x1 - x0);
                x = 0;
            }

            if (cout == c0) { x0 = x; y0 = y; c0 = OutCode(x0, y0, maxX, maxY); }
            else { x1 = x; y1 = y; c1 = OutCode(x1, y1, maxX, maxY); }
        }

        int ix0 = Math.Clamp((int)Math.Round(x0), 0, w - 1);
        int iy0 = Math.Clamp((int)Math.Round(y0), 0, h - 1);
        int ix1 = Math.Clamp((int)Math.Round(x1), 0, w - 1);
        int iy1 = Math.Clamp((int)Math.Round(y1), 0, h - 1);

        int dx = Math.Abs(ix1 - ix0), sx = ix0 < ix1 ? 1 : -1;
        int dy = -Math.Abs(iy1 - iy0), sy = iy0 < iy1 ? 1 : -1;
        int err = dx + dy;

        if (thick <= 1)
        {
            while (true)
            {
                pixels[iy0 * w + ix0] = bgra;
                if (ix0 == ix1 && iy0 == iy1) break;
                int e2 = err << 1;
                if (e2 >= dy) { err += dy; ix0 += sx; }
                if (e2 <= dx) { err += dx; iy0 += sy; }
            }
        }
        else
        {
            int r = thick >> 1;
            while (true)
            {
                int yMin = Math.Max(0, iy0 - r), yMax = Math.Min(h - 1, iy0 + r);
                int xMin = Math.Max(0, ix0 - r), xMax = Math.Min(w - 1, ix0 + r);
                for (int yy = yMin; yy <= yMax; yy++)
                {
                    int row = yy * w;
                    for (int xx = xMin; xx <= xMax; xx++)
                        pixels[row + xx] = bgra;
                }
                if (ix0 == ix1 && iy0 == iy1) break;
                int e2 = err << 1;
                if (e2 >= dy) { err += dy; ix0 += sx; }
                if (e2 <= dx) { err += dx; iy0 += sy; }
            }
        }
    }

    static void FillHatch(uint[] pixels, int w, int h, HatchEnt hatch, double scale, double tx, double ty, Color col, byte alpha, List<double> xs)
    {
        var b = hatch.Bounds;
        int yStart = Math.Clamp((int)Math.Floor(-b.Bottom * scale + ty), 0, h - 1);
        int yEnd = Math.Clamp((int)Math.Ceiling(-b.Top * scale + ty), 0, h - 1);
        if (yStart > yEnd) return;

        uint sr = (uint)(col.R * alpha / 255);
        uint sg = (uint)(col.G * alpha / 255);
        uint sb = (uint)(col.B * alpha / 255);
        uint invA = 255u - alpha;
        uint premul = ((uint)alpha << 24) | (sr << 16) | (sg << 8) | sb;

        for (int y = yStart; y <= yEnd; y++)
        {
            xs.Clear();
            double sy = y + 0.5;
            for (int li = 0; li < hatch.Loops.Count; li++)
            {
                var loop = hatch.Loops[li];
                int n = loop.Count;
                if (n < 3) continue;
                for (int i = 0, j = n - 1; i < n; j = i++)
                {
                    double y1 = -loop[i].Y * scale + ty;
                    double y2 = -loop[j].Y * scale + ty;
                    if ((y1 <= sy && y2 > sy) || (y2 <= sy && y1 > sy))
                    {
                        double x1 = loop[i].X * scale + tx;
                        double x2 = loop[j].X * scale + tx;
                        xs.Add(x1 + (sy - y1) * (x2 - x1) / (y2 - y1));
                    }
                }
            }
            if (xs.Count < 2) continue;
            xs.Sort();
            int row = y * w;
            for (int i = 0; i + 1 < xs.Count; i += 2)
            {
                int x0 = Math.Clamp((int)Math.Ceiling(xs[i]), 0, w - 1);
                int x1 = Math.Clamp((int)Math.Floor(xs[i + 1]), 0, w - 1);
                for (int x = x0; x <= x1; x++)
                {
                    uint dst = pixels[row + x];
                    if (dst == 0)
                    {
                        pixels[row + x] = premul;
                    }
                    else
                    {
                        // Nếu đã có nét đục (alpha=255) thì giữ nguyên nét nổi trên nền Hatch
                        uint da = dst >> 24;
                        if (da == 255) continue;
                        uint dr = (dst >> 16) & 0xFF, dg = (dst >> 8) & 0xFF, db = dst & 0xFF;
                        uint oa = Math.Min(255u, alpha + (da * invA) / 255u);
                        uint or_ = Math.Min(255u, sr + (dr * invA) / 255u);
                        uint og = Math.Min(255u, sg + (dg * invA) / 255u);
                        uint ob = Math.Min(255u, sb + (db * invA) / 255u);
                        pixels[row + x] = (oa << 24) | (or_ << 16) | (og << 8) | ob;
                    }
                }
            }
        }
    }
}
