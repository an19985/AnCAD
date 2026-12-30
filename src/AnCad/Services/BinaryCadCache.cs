using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Media;
using ACadSharp;
using AnCad.Model;
using Color = System.Windows.Media.Color;

namespace AnCad.Services;

/// <summary>
/// Bộ đệm nhị phân cục bộ tốc độ cao (%LOCALAPPDATA%\AnCAD\Cache) tương tự cơ chế Graphics/Model Cache
/// của AutoCAD/BricsCAD/Civil3D:
/// - Lần đầu mở tệp DWG nặng sẽ tự động ghi bộ đệm ở luồng nền (không làm chậm thao tác).
/// - Các lần mở lại (khi tệp gốc chưa thay đổi dung lượng &amp; thời gian sửa) nạp tức thì trong 0,05–0,2 giây.
/// </summary>
public static class BinaryCadCache
{
    const uint Magic = 0x3143414Eu; // "NAC1"
    const int FormatVersion = 1;

    static string CacheDir
    {
        get
        {
            string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(root)) root = Path.GetTempPath();
            return Path.Combine(root, "AnCAD", "Cache");
        }
    }

    static string CachePathFor(string sourcePath)
    {
        string norm = Path.GetFullPath(sourcePath).ToLowerInvariant();
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(norm));
        string hex = Convert.ToHexString(hash, 0, 12);
        return Path.Combine(CacheDir, hex + ".acache");
    }

    public static bool TryLoad(string sourcePath, out Model.CadDocument doc)
    {
        doc = null;
        try
        {
            var fi = new FileInfo(sourcePath);
            if (!fi.Exists || fi.Length < 128 * 1024) return false; // Chỉ dùng cache cho tệp >= 128 KB

            string cp = CachePathFor(sourcePath);
            if (!File.Exists(cp)) return false;

            using var fs = new FileStream(cp, FileMode.Open, FileAccess.Read, FileShare.Read, 65536);
            using var br = new BinaryReader(fs, Encoding.UTF8);

            if (br.ReadUInt32() != Magic) return false;
            if (br.ReadInt32() != FormatVersion) return false;
            long cachedLen = br.ReadInt64();
            long cachedTicks = br.ReadInt64();
            if (cachedLen != fi.Length || cachedTicks != fi.LastWriteTimeUtc.Ticks) return false;

            bool origDwg = br.ReadBoolean();
            var origVer = (ACadVersion)br.ReadInt32();

            var d = new Model.CadDocument
            {
                FilePath = sourcePath,
                OriginalIsDwg = origDwg,
                OriginalVersion = origVer
            };
            d.Layers.Clear();

            int layerCount = br.ReadInt32();
            var layerNames = new string[layerCount];
            for (int i = 0; i < layerCount; i++)
            {
                string name = br.ReadString();
                layerNames[i] = name;
                byte r = br.ReadByte(), g = br.ReadByte(), b = br.ReadByte();
                byte flags = br.ReadByte();
                double lw = br.ReadDouble();
                d.Layers.Add(new Layer(name, Color.FromRgb(r, g, b))
                {
                    Visible = (flags & 1) != 0,
                    Frozen = (flags & 2) != 0,
                    Locked = (flags & 4) != 0,
                    LineWeight = lw
                });
            }
            if (d.Layers.Count == 0) d.Layers.Add(new Layer("0", Colors.White));
            d.CurrentLayer = d.GetLayer("0") ?? d.Layers[0];

            int entCount = br.ReadInt32();
            d.Entities.Capacity = Math.Max(d.Entities.Capacity, entCount);

            for (int i = 0; i < entCount; i++)
            {
                byte kind = br.ReadByte();
                int layerIdx = br.ReadInt32();
                string layer = (uint)layerIdx < (uint)layerNames.Length ? layerNames[layerIdx] : "0";
                bool hasCol = br.ReadBoolean();
                Color? col = hasCol ? Color.FromRgb(br.ReadByte(), br.ReadByte(), br.ReadByte()) : null;
                double lw = br.ReadDouble();

                Entity ent = null;
                switch (kind)
                {
                    case 1: // Line
                        ent = new LineEnt(new Point(br.ReadDouble(), br.ReadDouble()), new Point(br.ReadDouble(), br.ReadDouble()));
                        break;
                    case 2: // Polyline
                    {
                        bool closed = br.ReadBoolean();
                        int n = br.ReadInt32();
                        var pts = new List<Point>(n);
                        for (int k = 0; k < n; k++) pts.Add(new Point(br.ReadDouble(), br.ReadDouble()));
                        ent = new PolylineEnt { Points = pts, Closed = closed };
                        break;
                    }
                    case 3: // Circle
                        ent = new CircleEnt(new Point(br.ReadDouble(), br.ReadDouble()), br.ReadDouble());
                        break;
                    case 4: // Arc
                        ent = new ArcEnt(new Point(br.ReadDouble(), br.ReadDouble()), br.ReadDouble(), br.ReadDouble(), br.ReadDouble());
                        break;
                    case 5: // Text
                    {
                        var pos = new Point(br.ReadDouble(), br.ReadDouble());
                        string txt = br.ReadString();
                        double h = br.ReadDouble();
                        double rot = br.ReadDouble();
                        var align = (TextAlign)br.ReadByte();
                        bool vm = br.ReadBoolean();
                        string fn = br.ReadString();
                        ent = new TextEnt(pos, txt, h, rot) { Align = align, VMiddle = vm, FontName = fn };
                        break;
                    }
                    case 6: // Point
                        ent = new PointEnt(new Point(br.ReadDouble(), br.ReadDouble()));
                        break;
                    case 7: // Hatch
                    {
                        double op = br.ReadDouble();
                        int lc = br.ReadInt32();
                        var loops = new List<List<Point>>(lc);
                        for (int li = 0; li < lc; li++)
                        {
                            int n = br.ReadInt32();
                            var pts = new List<Point>(n);
                            for (int k = 0; k < n; k++) pts.Add(new Point(br.ReadDouble(), br.ReadDouble()));
                            loops.Add(pts);
                        }
                        ent = new HatchEnt { Loops = loops, Opacity = op };
                        break;
                    }
                }
                if (ent != null)
                {
                    ent.Layer = layer;
                    ent.Color = col;
                    ent.LineWeight = lw;
                    d.Entities.Add(ent);
                }
            }

            d.Modified = false;
            doc = d;
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Ghi bộ đệm nhị phân ở luồng nền để các lần mở sau diễn ra tức thì.</summary>
    public static void SaveInBackground(string sourcePath, Model.CadDocument doc)
    {
        try
        {
            var fi = new FileInfo(sourcePath);
            if (!fi.Exists || fi.Length < 128 * 1024 || doc.Entities.Count < 1000) return;

            // Chụp danh sách lớp & đối tượng trước khi ghi nền
            var layers = doc.Layers.Select(l => l.Clone()).ToList();
            var ents = doc.Entities.ToArray();
            bool origDwg = doc.OriginalIsDwg;
            var origVer = doc.OriginalVersion;
            long len = fi.Length;
            long ticks = fi.LastWriteTimeUtc.Ticks;

            Task.Run(() =>
            {
                try
                {
                    Directory.CreateDirectory(CacheDir);
                    string cp = CachePathFor(sourcePath);
                    string tmp = cp + ".tmp";

                    var layerIdxMap = new Dictionary<string, int>(layers.Count, StringComparer.OrdinalIgnoreCase);
                    for (int i = 0; i < layers.Count; i++)
                        if (layers[i].Name != null && !layerIdxMap.ContainsKey(layers[i].Name))
                            layerIdxMap[layers[i].Name] = i;

                    using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 65536))
                    using (var bw = new BinaryWriter(fs, Encoding.UTF8))
                    {
                        bw.Write(Magic);
                        bw.Write(FormatVersion);
                        bw.Write(len);
                        bw.Write(ticks);
                        bw.Write(origDwg);
                        bw.Write((int)origVer);

                        bw.Write(layers.Count);
                        for (int i = 0; i < layers.Count; i++)
                        {
                            var l = layers[i];
                            bw.Write(l.Name ?? "0");
                            bw.Write(l.Color.R); bw.Write(l.Color.G); bw.Write(l.Color.B);
                            byte flags = (byte)((l.Visible ? 1 : 0) | (l.Frozen ? 2 : 0) | (l.Locked ? 4 : 0));
                            bw.Write(flags);
                            bw.Write(l.LineWeight);
                        }

                        bw.Write(ents.Length);
                        for (int i = 0; i < ents.Length; i++)
                        {
                            var e = ents[i];
                            byte kind = e switch
                            {
                                LineEnt => 1,
                                PolylineEnt => 2,
                                CircleEnt => 3,
                                ArcEnt => 4,
                                TextEnt => 5,
                                PointEnt => 6,
                                HatchEnt => 7,
                                _ => 0
                            };
                            bw.Write(kind);
                            int li = (e.Layer != null && layerIdxMap.TryGetValue(e.Layer, out var found)) ? found : 0;
                            bw.Write(li);
                            bw.Write(e.Color.HasValue);
                            if (e.Color.HasValue) { var c = e.Color.Value; bw.Write(c.R); bw.Write(c.G); bw.Write(c.B); }
                            bw.Write(e.LineWeight);

                            switch (e)
                            {
                                case LineEnt ln:
                                    bw.Write(ln.P1.X); bw.Write(ln.P1.Y); bw.Write(ln.P2.X); bw.Write(ln.P2.Y);
                                    break;
                                case PolylineEnt pl:
                                    bw.Write(pl.Closed);
                                    bw.Write(pl.Points.Count);
                                    for (int k = 0; k < pl.Points.Count; k++) { bw.Write(pl.Points[k].X); bw.Write(pl.Points[k].Y); }
                                    break;
                                case CircleEnt ci:
                                    bw.Write(ci.Center.X); bw.Write(ci.Center.Y); bw.Write(ci.Radius);
                                    break;
                                case ArcEnt arc:
                                    bw.Write(arc.Center.X); bw.Write(arc.Center.Y); bw.Write(arc.Radius);
                                    bw.Write(arc.StartAngle); bw.Write(arc.EndAngle);
                                    break;
                                case TextEnt tx:
                                    bw.Write(tx.Position.X); bw.Write(tx.Position.Y);
                                    bw.Write(tx.Text ?? "");
                                    bw.Write(tx.Height); bw.Write(tx.Rotation);
                                    bw.Write((byte)tx.Align); bw.Write(tx.VMiddle);
                                    bw.Write(tx.FontName ?? "Arial");
                                    break;
                                case PointEnt pt:
                                    bw.Write(pt.Position.X); bw.Write(pt.Position.Y);
                                    break;
                                case HatchEnt h:
                                    bw.Write(h.Opacity);
                                    bw.Write(h.Loops.Count);
                                    for (int j = 0; j < h.Loops.Count; j++)
                                    {
                                        var lp = h.Loops[j];
                                        bw.Write(lp.Count);
                                        for (int k = 0; k < lp.Count; k++) { bw.Write(lp[k].X); bw.Write(lp[k].Y); }
                                    }
                                    break;
                            }
                        }
                    }

                    File.Move(tmp, cp, overwrite: true);
                    TrimCacheDir();
                }
                catch { }
            });
        }
        catch { }
    }

    static void TrimCacheDir()
    {
        try
        {
            var files = new DirectoryInfo(CacheDir).GetFiles("*.acache")
                .OrderByDescending(f => f.LastWriteTimeUtc).ToList();
            long total = 0;
            foreach (var f in files)
            {
                total += f.Length;
                if (total > 512L * 1024 * 1024)
                    try { f.Delete(); } catch { }
            }
        }
        catch { }
    }
}
