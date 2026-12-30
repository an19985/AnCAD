using System.Windows;
using System.Windows.Media;

namespace AnCad.Model;

/// <summary>
/// Danh sách hiển thị phẳng gom theo lớp (tương tự Display List / Heidi GS của AutoCAD &amp; BricsCAD):
/// - Dùng tọa độ tương đối (Relative-To-Center — RTC) dạng float 32-bit để giữ chính xác tọa độ VN-2000
///   mà giảm một nửa băng thông RAM/CPU cache.
/// - Chia thành từng khối 1024 đoạn (Chunk) có hộp bao riêng để loại nhanh ngoài màn hình và gộp LOD.
/// - Tách sẵn theo lớp: bật/tắt lớp chỉ cần 1 phép kiểm tra cho cả trăm nghìn đoạn, không cần xây lại cache.
/// </summary>
public sealed class RenderSceneCache
{
    public const int ChunkSize = 1024;

    public struct Seg
    {
        public float X0, Y0, X1, Y1;
        public uint OverrideBgra; // 0 = theo màu lớp (ByLayer)
        public byte Thick;        // 0 = theo lớp/mặc định 1px
    }

    public struct Chunk
    {
        public int Start;
        public int Count;
        public float MinX, MinY, MaxX, MaxY;
    }

    public struct TextRef
    {
        public TextEnt Ent;
        public float X0, Y0, X1, Y1; // Đường gạch đại diện khi phóng xa
        public float Height;
        public uint OverrideBgra;
        public Color OverrideColor;
        public bool HasOverrideColor;
    }

    public struct HatchRef
    {
        public HatchEnt Ent;
        public uint OverrideBgra;
        public Color OverrideColor;
        public bool HasOverrideColor;
    }

    public sealed class LayerGroup
    {
        public string LayerName;
        public Seg[] Segments;
        public Chunk[] Chunks;
        public TextRef[] Texts;
        public HatchRef[] Hatches;
    }

    public double OriginX { get; private set; }
    public double OriginY { get; private set; }
    public LayerGroup[] Groups { get; private set; } = Array.Empty<LayerGroup>();
    public int DocVersion { get; private set; } = -1;
    public int EntityCount { get; private set; }

    public bool IsValid(int entityCount, int docVersion)
        => DocVersion == docVersion && EntityCount == entityCount;

    static uint PackRgb(Color c) => 0xFF000000u | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;

    public void Build(IReadOnlyList<Entity> entities, int docVersion)
    {
        EntityCount = entities.Count;
        DocVersion = docVersion;

        if (EntityCount == 0)
        {
            OriginX = OriginY = 0;
            Groups = Array.Empty<LayerGroup>();
            return;
        }

        // Tính trước Bounds song song trên tất cả nhân CPU
        if (EntityCount >= 2048)
        {
            Parallel.For(0, EntityCount, i => { _ = entities[i].Bounds; });
        }

        // Tìm tâm bản vẽ làm gốc RTC (Relative-To-Center)
        double minX = double.MaxValue, minY = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue;
        for (int i = 0; i < EntityCount; i++)
        {
            var b = entities[i].Bounds;
            if (b.IsEmpty || double.IsNaN(b.X) || double.IsInfinity(b.X)) continue;
            if (b.Left < minX) minX = b.Left;
            if (b.Top < minY) minY = b.Top;
            if (b.Right > maxX) maxX = b.Right;
            if (b.Bottom > maxY) maxY = b.Bottom;
        }
        if (minX <= maxX && minY <= maxY)
        {
            OriginX = (minX + maxX) * 0.5;
            OriginY = (minY + maxY) * 0.5;
        }
        else
        {
            OriginX = OriginY = 0;
        }

        double ox = OriginX, oy = OriginY;
        var segMap = new Dictionary<string, List<Seg>>(StringComparer.OrdinalIgnoreCase);
        var txtMap = new Dictionary<string, List<TextRef>>(StringComparer.OrdinalIgnoreCase);
        var hatchMap = new Dictionary<string, List<HatchRef>>(StringComparer.OrdinalIgnoreCase);
        var layerOrder = new List<string>(32);
        var seenLayers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        List<Seg> GetSegList(string layer)
        {
            if (seenLayers.Add(layer)) layerOrder.Add(layer);
            if (!segMap.TryGetValue(layer, out var l)) segMap[layer] = l = new List<Seg>(256);
            return l;
        }

        for (int i = 0; i < EntityCount; i++)
        {
            var e = entities[i];
            string layer = string.IsNullOrEmpty(e.Layer) ? "0" : e.Layer;
            uint ovBgra = e.Color.HasValue ? PackRgb(e.Color.Value) : 0u;
            byte thick = e.LineWeight > 0 ? (byte)Math.Clamp((int)Math.Round(e.LineWeight * 3.5), 1, 5) : (byte)0;

            switch (e)
            {
                case LineEnt ln:
                {
                    var list = GetSegList(layer);
                    list.Add(new Seg
                    {
                        X0 = (float)(ln.P1.X - ox), Y0 = (float)(ln.P1.Y - oy),
                        X1 = (float)(ln.P2.X - ox), Y1 = (float)(ln.P2.Y - oy),
                        OverrideBgra = ovBgra, Thick = thick
                    });
                    break;
                }

                case PolylineEnt pl:
                {
                    var pts = pl.Points;
                    int n = pts.Count;
                    if (n < 2) break;
                    var list = GetSegList(layer);
                    float px = (float)(pts[0].X - ox), py = (float)(pts[0].Y - oy);
                    float fx = px, fy = py;
                    for (int k = 1; k < n; k++)
                    {
                        float nx = (float)(pts[k].X - ox), ny = (float)(pts[k].Y - oy);
                        list.Add(new Seg { X0 = px, Y0 = py, X1 = nx, Y1 = ny, OverrideBgra = ovBgra, Thick = thick });
                        px = nx; py = ny;
                    }
                    if (pl.Closed && n > 2)
                        list.Add(new Seg { X0 = px, Y0 = py, X1 = fx, Y1 = fy, OverrideBgra = ovBgra, Thick = thick });
                    break;
                }

                case CircleEnt ci:
                {
                    var list = GetSegList(layer);
                    const int segs = 32;
                    double step = 2.0 * Math.PI / segs;
                    double cx = ci.Center.X - ox, cy = ci.Center.Y - oy, r = ci.Radius;
                    float px = (float)(cx + r), py = (float)cy;
                    for (int k = 1; k <= segs; k++)
                    {
                        double a = k * step;
                        float nx = (float)(cx + r * Math.Cos(a)), ny = (float)(cy + r * Math.Sin(a));
                        list.Add(new Seg { X0 = px, Y0 = py, X1 = nx, Y1 = ny, OverrideBgra = ovBgra, Thick = thick });
                        px = nx; py = ny;
                    }
                    break;
                }

                case ArcEnt arc:
                {
                    var list = GetSegList(layer);
                    double sweep = arc.Sweep;
                    int segs = Math.Clamp((int)Math.Ceiling(sweep / 10.0), 4, 36);
                    double a0 = arc.StartAngle * Math.PI / 180.0;
                    double dA = (sweep * Math.PI / 180.0) / segs;
                    double cx = arc.Center.X - ox, cy = arc.Center.Y - oy, r = arc.Radius;
                    float px = (float)(cx + r * Math.Cos(a0)), py = (float)(cy + r * Math.Sin(a0));
                    for (int k = 1; k <= segs; k++)
                    {
                        double a = a0 + k * dA;
                        float nx = (float)(cx + r * Math.Cos(a)), ny = (float)(cy + r * Math.Sin(a));
                        list.Add(new Seg { X0 = px, Y0 = py, X1 = nx, Y1 = ny, OverrideBgra = ovBgra, Thick = thick });
                        px = nx; py = ny;
                    }
                    break;
                }

                case PointEnt pt:
                {
                    var list = GetSegList(layer);
                    float x = (float)(pt.Position.X - ox), y = (float)(pt.Position.Y - oy);
                    // Điểm đánh dấu đặc biệt: X0==X1 && Y0==Y1
                    list.Add(new Seg { X0 = x, Y0 = y, X1 = x, Y1 = y, OverrideBgra = ovBgra, Thick = 255 });
                    break;
                }

                case TextEnt tx:
                {
                    if (seenLayers.Add(layer)) layerOrder.Add(layer);
                    if (!txtMap.TryGetValue(layer, out var tl)) txtMap[layer] = tl = new List<TextRef>(64);
                    var b = tx.Bounds;
                    float cy = (float)(((b.Top + b.Bottom) * 0.5) - oy);
                    tl.Add(new TextRef
                    {
                        Ent = tx,
                        X0 = (float)(b.Left - ox), Y0 = cy,
                        X1 = (float)(b.Right - ox), Y1 = cy,
                        Height = (float)tx.Height,
                        OverrideBgra = ovBgra,
                        OverrideColor = e.Color ?? Colors.White,
                        HasOverrideColor = e.Color.HasValue
                    });
                    break;
                }

                case HatchEnt h:
                {
                    if (seenLayers.Add(layer)) layerOrder.Add(layer);
                    if (!hatchMap.TryGetValue(layer, out var hl)) hatchMap[layer] = hl = new List<HatchRef>(16);
                    hl.Add(new HatchRef
                    {
                        Ent = h,
                        OverrideBgra = ovBgra,
                        OverrideColor = e.Color ?? Colors.White,
                        HasOverrideColor = e.Color.HasValue
                    });
                    break;
                }
            }
        }

        var groups = new LayerGroup[layerOrder.Count];
        Parallel.For(0, layerOrder.Count, gi =>
        {
            string lname = layerOrder[gi];
            Seg[] segs = segMap.TryGetValue(lname, out var sl) ? sl.ToArray() : Array.Empty<Seg>();
            int numChunks = (segs.Length + ChunkSize - 1) / ChunkSize;
            var chunks = new Chunk[numChunks];
            for (int c = 0; c < numChunks; c++)
            {
                int start = c * ChunkSize;
                int count = Math.Min(ChunkSize, segs.Length - start);
                float cMinX = float.MaxValue, cMinY = float.MaxValue, cMaxX = float.MinValue, cMaxY = float.MinValue;
                for (int k = start; k < start + count; k++)
                {
                    ref readonly var s = ref segs[k];
                    if (s.X0 < cMinX) cMinX = s.X0; if (s.X0 > cMaxX) cMaxX = s.X0;
                    if (s.X1 < cMinX) cMinX = s.X1; if (s.X1 > cMaxX) cMaxX = s.X1;
                    if (s.Y0 < cMinY) cMinY = s.Y0; if (s.Y0 > cMaxY) cMaxY = s.Y0;
                    if (s.Y1 < cMinY) cMinY = s.Y1; if (s.Y1 > cMaxY) cMaxY = s.Y1;
                }
                chunks[c] = new Chunk { Start = start, Count = count, MinX = cMinX, MinY = cMinY, MaxX = cMaxX, MaxY = cMaxY };
            }

            groups[gi] = new LayerGroup
            {
                LayerName = lname,
                Segments = segs,
                Chunks = chunks,
                Texts = txtMap.TryGetValue(lname, out var tl) ? tl.ToArray() : Array.Empty<TextRef>(),
                Hatches = hatchMap.TryGetValue(lname, out var hl) ? hl.ToArray() : Array.Empty<HatchRef>()
            };
        });

        Groups = groups;
    }
}
