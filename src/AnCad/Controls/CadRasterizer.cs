using System.Windows;
using System.Windows.Media;
using AnCad.Model;

namespace AnCad.Controls;

/// <summary>
/// Bộ vẽ CAD đa nhân song song (Parallel.For theo dải ngang không cần khóa) đọc trực tiếp
/// từ RenderSceneCache (mảng phẳng RTC float + Chunk theo lớp):
/// - Tắt/bật lớp bỏ qua cả trăm nghìn đoạn bằng 1 lệnh if.
/// - Khối ngoài màn hình bỏ qua 1024 đoạn trong 1 phép so sánh.
/// - Khối siêu nhỏ (&lt; 1,2 px) vẽ 1 điểm ảnh rồi bỏ qua 1024 đoạn.
/// - Chạy song song trên tất cả nhân CPU: 500.000 đoạn vẽ xong trong ~3–8 ms.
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
        RenderSceneCache scene,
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

        double scale = dipView.Scale * dpiScale;
        double tx = dipView.Tx * dpiScale;
        double ty = dipView.Ty * dpiScale;
        double rtcTx = scene.OriginX * scale + tx;
        double rtcTy = -scene.OriginY * scale + ty;

        var groups = scene.Groups;
        // Lọc sẵn các lớp đang bật + màu lớp
        var activeGroups = new List<(RenderSceneCache.LayerGroup Group, LayerStyle Style)>(groups.Length);
        int totalSegs = 0;
        for (int i = 0; i < groups.Length; i++)
        {
            var g = groups[i];
            LayerStyle ls = default;
            bool hasLayer = g.LayerName != null && layers.TryGetValue(g.LayerName, out ls);
            if (hasLayer && !ls.Shown) continue;
            if (!hasLayer) ls = new LayerStyle(true, 0xFFFFFFFFu, Colors.White, 1);
            activeGroups.Add((g, ls));
            totalSegs += g.Segments.Length;
        }

        // 1. Vẽ toàn bộ nét song song trên mọi nhân CPU bằng chia dải ngang (zero-lock)
        int bands = totalSegs >= 8000 ? Math.Clamp(Environment.ProcessorCount, 1, 16) : 1;
        int bandH = (pixelH + bands - 1) / bands;
        double ptSize = 3.0 * dpiScale;

        if (bands == 1)
        {
            RenderBand(pixels, pixelW, 0, pixelH, activeGroups, scale, rtcTx, rtcTy, ptSize, ct);
        }
        else
        {
            Parallel.For(0, bands, b =>
            {
                int y0 = b * bandH;
                int y1 = Math.Min(pixelH, y0 + bandH);
                if (y0 < y1)
                    RenderBand(pixels, pixelW, y0, y1, activeGroups, scale, rtcTx, rtcTy, ptSize, ct);
            });
        }

        if (ct.IsCancellationRequested) return null;

        // 2. Xử lý chữ (nhỏ vẽ gạch trực tiếp; lớn >= 4.5 px trả về tối đa 600 chữ ClearType)
        var texts = new List<TextItem>(256);
        double minClearTypePx = 4.5 * dpiScale;
        double minTickPx = 0.8;

        for (int gi = 0; gi < activeGroups.Count; gi++)
        {
            var (g, ls) = activeGroups[gi];
            var tArr = g.Texts;
            for (int i = 0; i < tArr.Length; i++)
            {
                if ((i & 2047) == 0 && ct.IsCancellationRequested) return null;
                ref readonly var t = ref tArr[i];
                double sx0 = t.X0 * scale + rtcTx;
                double sx1 = t.X1 * scale + rtcTx;
                double sy = -t.Y0 * scale + rtcTy;
                if ((sx0 < 0 && sx1 < 0) || (sx0 >= pixelW && sx1 >= pixelW) || sy < -50 || sy >= pixelH + 50)
                    continue;

                double hPx = t.Height * scale;
                if (hPx >= minClearTypePx)
                {
                    if (texts.Count < 600)
                        texts.Add(new TextItem(t.Ent, t.HasOverrideColor ? t.OverrideColor : ls.Color));
                }
                else if (hPx >= minTickPx && sy >= 0 && sy < pixelH)
                {
                    uint bgra = t.OverrideBgra != 0 ? t.OverrideBgra : ls.Bgra;
                    DrawLineBandClipped(pixels, pixelW, 0, pixelH, sx0, sy, sx1, sy, bgra, 1);
                }
            }
        }

        // 3. Vẽ Hatch (scanline alpha blending)
        var scanXs = new List<double>(32);
        double wLeft = (0 - tx) / scale, wRight = (pixelW - tx) / scale;
        double wBottom = -(pixelH - ty) / scale, wTop = -(0 - ty) / scale;
        var visWorld = new Rect(Math.Min(wLeft, wRight), Math.Min(wBottom, wTop),
            Math.Abs(wRight - wLeft), Math.Abs(wTop - wBottom));
        double lodWorld = 1.15 / scale;

        for (int gi = 0; gi < activeGroups.Count; gi++)
        {
            var (g, ls) = activeGroups[gi];
            var hArr = g.Hatches;
            for (int i = 0; i < hArr.Length; i++)
            {
                if ((i & 63) == 0 && ct.IsCancellationRequested) return null;
                ref readonly var hr = ref hArr[i];
                var h = hr.Ent;
                var hb = h.Bounds;
                if (hb.IsEmpty || !visWorld.IntersectsWith(hb)) continue;
                Color col = hr.HasOverrideColor ? hr.OverrideColor : ls.Color;
                if (hb.Width < lodWorld && hb.Height < lodWorld)
                {
                    uint bgra = hr.OverrideBgra != 0 ? hr.OverrideBgra : ls.Bgra;
                    PlotDot(pixels, pixelW, 0, pixelH, (hb.Left + hb.Right) * 0.5 * scale + tx, -(hb.Top + hb.Bottom) * 0.5 * scale + ty, bgra);
                    continue;
                }
                byte alpha = (byte)Math.Clamp((int)Math.Round(h.Opacity * 255), 10, 240);
                FillHatch(pixels, pixelW, pixelH, h, scale, tx, ty, col, alpha, scanXs);
            }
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

    static void RenderBand(
        uint[] pixels, int w, int yMin, int yMax,
        List<(RenderSceneCache.LayerGroup Group, LayerStyle Style)> activeGroups,
        double scale, double rtcTx, double rtcTy, double ptSize, CancellationToken ct)
    {
        for (int gi = 0; gi < activeGroups.Count; gi++)
        {
            if (ct.IsCancellationRequested) return;
            var (g, ls) = activeGroups[gi];
            var segs = g.Segments;
            var chunks = g.Chunks;
            uint layerBgra = ls.Bgra;
            int layerThick = ls.Thickness;

            for (int ci = 0; ci < chunks.Length; ci++)
            {
                if ((ci & 7) == 0 && ct.IsCancellationRequested) return;
                ref readonly var ch = ref chunks[ci];

                // Cắt tỉa cả khối 1024 đoạn trong 1 phép kiểm tra
                double cx0 = ch.MinX * scale + rtcTx;
                double cx1 = ch.MaxX * scale + rtcTx;
                if (cx1 < 0 || cx0 >= w) continue;

                double cy0 = -ch.MaxY * scale + rtcTy;
                double cy1 = -ch.MinY * scale + rtcTy;
                if (cy1 < yMin || cy0 >= yMax) continue;

                // LOD mức khối: nếu cả khối 1024 đoạn nằm gọn trong < 1.2 px -> chấm 1 pixel rồi bỏ qua!
                if (cx1 - cx0 < 1.2 && cy1 - cy0 < 1.2)
                {
                    PlotDot(pixels, w, yMin, yMax, (cx0 + cx1) * 0.5, (cy0 + cy1) * 0.5, layerBgra);
                    continue;
                }

                int end = ch.Start + ch.Count;
                for (int k = ch.Start; k < end; k++)
                {
                    ref readonly var s = ref segs[k];
                    double sy0 = -s.Y0 * scale + rtcTy;
                    double sy1 = -s.Y1 * scale + rtcTy;
                    if ((sy0 < yMin && sy1 < yMin) || (sy0 >= yMax && sy1 >= yMax)) continue;

                    double sx0 = s.X0 * scale + rtcTx;
                    double sx1 = s.X1 * scale + rtcTx;
                    if ((sx0 < 0 && sx1 < 0) || (sx0 >= w && sx1 >= w)) continue;

                    uint bgra = s.OverrideBgra != 0 ? s.OverrideBgra : layerBgra;

                    if (s.Thick == 255) // PointEnt
                    {
                        DrawLineBandClipped(pixels, w, yMin, yMax, sx0 - ptSize, sy0 - ptSize, sx0 + ptSize, sy0 + ptSize, bgra, 1);
                        DrawLineBandClipped(pixels, w, yMin, yMax, sx0 - ptSize, sy0 + ptSize, sx0 + ptSize, sy0 - ptSize, bgra, 1);
                        continue;
                    }

                    // Đoạn siêu nhỏ < 1 px -> chấm 1 pixel cực nhanh
                    if (Math.Abs(sx1 - sx0) + Math.Abs(sy1 - sy0) < 1.0)
                    {
                        PlotDot(pixels, w, yMin, yMax, sx0, sy0, bgra);
                        continue;
                    }

                    int thick = s.Thick > 0 ? s.Thick : layerThick;
                    DrawLineBandClipped(pixels, w, yMin, yMax, sx0, sy0, sx1, sy1, bgra, thick);
                }
            }
        }
    }

    static void PlotDot(uint[] pixels, int w, int yMin, int yMax, double x, double y, uint bgra)
    {
        int ix = (int)(x + 0.5), iy = (int)(y + 0.5);
        if ((uint)ix < (uint)w && iy >= yMin && iy < yMax)
            pixels[iy * w + ix] = bgra;
    }

    const int OUT_LEFT = 1, OUT_RIGHT = 2, OUT_BOTTOM = 4, OUT_TOP = 8;

    static int OutCode(double x, double y, double maxX, double minY, double maxY)
    {
        int c = 0;
        if (x < 0) c |= OUT_LEFT;
        else if (x > maxX) c |= OUT_RIGHT;
        if (y < minY) c |= OUT_TOP;
        else if (y > maxY) c |= OUT_BOTTOM;
        return c;
    }

    static void DrawLineBandClipped(uint[] pixels, int w, int yMin, int yMax, double x0, double y0, double x1, double y1, uint bgra, int thick)
    {
        double maxX = w - 1, minY = yMin, maxY = yMax - 1;
        int c0 = OutCode(x0, y0, maxX, minY, maxY);
        int c1 = OutCode(x1, y1, maxX, minY, maxY);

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
                x = x0 + (x1 - x0) * (minY - y0) / (y1 - y0);
                y = minY;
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

            if (cout == c0) { x0 = x; y0 = y; c0 = OutCode(x0, y0, maxX, minY, maxY); }
            else { x1 = x; y1 = y; c1 = OutCode(x1, y1, maxX, minY, maxY); }
        }

        int ix0 = Math.Clamp((int)Math.Round(x0), 0, w - 1);
        int iy0 = Math.Clamp((int)Math.Round(y0), yMin, yMax - 1);
        int ix1 = Math.Clamp((int)Math.Round(x1), 0, w - 1);
        int iy1 = Math.Clamp((int)Math.Round(y1), yMin, yMax - 1);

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
                int yy0 = Math.Max(yMin, iy0 - r), yy1 = Math.Min(yMax - 1, iy0 + r);
                int xx0 = Math.Max(0, ix0 - r), xx1 = Math.Min(w - 1, ix0 + r);
                for (int yy = yy0; yy <= yy1; yy++)
                {
                    int row = yy * w;
                    for (int xx = xx0; xx <= xx1; xx++)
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
