using System.Windows;
using AnCad.Model;

namespace AnCad.Services;

/// <summary>Công cụ nối Line/Polyline có đầu mút trùng nhau thành một Polyline liên tục.</summary>
public static class JoinTool
{
    public static List<Entity> Join(IEnumerable<Entity> source, double tol = 1e-4)
    {
        var chains = new List<(List<Point> Pts, bool Closed, string Layer, System.Windows.Media.Color? Color, double Lw)>();
        var others = new List<Entity>();

        foreach (var e in source)
        {
            if (e is LineEnt ln)
                chains.Add((new List<Point> { ln.P1, ln.P2 }, false, e.Layer, e.Color, e.LineWeight));
            else if (e is PolylineEnt pl && pl.Points.Count >= 2)
                chains.Add((pl.Points.ToList(), pl.Closed, e.Layer, e.Color, e.LineWeight));
            else if (e is ArcEnt arc)
                chains.Add((arc.Tessellate().First().Pts, false, e.Layer, e.Color, e.LineWeight));
            else
                others.Add(e);
        }

        bool Same(Point a, Point b) => (a - b).Length <= tol;
        var result = new List<Entity>();
        var used = new bool[chains.Count];

        for (int i = 0; i < chains.Count; i++)
        {
            if (used[i]) continue;
            used[i] = true;
            var cur = chains[i];
            if (cur.Closed)
            {
                result.Add(new PolylineEnt(cur.Pts, true) { Layer = cur.Layer, Color = cur.Color, LineWeight = cur.Lw });
                continue;
            }

            var pts = new List<Point>(cur.Pts);
            bool merged;
            do
            {
                merged = false;
                for (int j = 0; j < chains.Count; j++)
                {
                    if (used[j] || chains[j].Closed) continue;
                    if (!string.Equals(chains[j].Layer, cur.Layer, StringComparison.OrdinalIgnoreCase)) continue;
                    var o = chains[j].Pts;
                    if (Same(pts[^1], o[0]))
                    {
                        pts.AddRange(o.Skip(1)); used[j] = true; merged = true;
                    }
                    else if (Same(pts[^1], o[^1]))
                    {
                        for (int k = o.Count - 2; k >= 0; k--) pts.Add(o[k]);
                        used[j] = true; merged = true;
                    }
                    else if (Same(pts[0], o[^1]))
                    {
                        pts.InsertRange(0, o.Take(o.Count - 1)); used[j] = true; merged = true;
                    }
                    else if (Same(pts[0], o[0]))
                    {
                        var rev = o.Skip(1).Reverse().ToList();
                        pts.InsertRange(0, rev); used[j] = true; merged = true;
                    }
                }
            } while (merged);

            bool closed = pts.Count >= 4 && Same(pts[0], pts[^1]);
            if (closed) pts.RemoveAt(pts.Count - 1);
            result.Add(new PolylineEnt(pts, closed) { Layer = cur.Layer, Color = cur.Color, LineWeight = cur.Lw });
        }

        return result;
    }
}

/// <summary>Công cụ tạo đối tượng song song (Offset) cho Đoạn thẳng, Đường tròn, Cung tròn, Đa tuyến.</summary>
public static class OffsetTool
{
    public static Entity Offset(Entity src, double dist, Point sidePoint)
    {
        if (src is LineEnt ln)
        {
            var v = ln.P2 - ln.P1;
            if (v.Length < 1e-12) return null;
            v.Normalize();
            var n = new Vector(-v.Y, v.X);
            double sign = Vector.Multiply(sidePoint - ln.P1, n) >= 0 ? 1 : -1;
            var off = n * (dist * sign);
            return new LineEnt(ln.P1 + off, ln.P2 + off);
        }
        if (src is CircleEnt ci)
        {
            double d = (sidePoint - ci.Center).Length;
            double r = d >= ci.Radius ? ci.Radius + dist : ci.Radius - dist;
            return r > 1e-6 ? new CircleEnt(ci.Center, r) : null;
        }
        if (src is ArcEnt arc)
        {
            double d = (sidePoint - arc.Center).Length;
            double r = d >= arc.Radius ? arc.Radius + dist : arc.Radius - dist;
            return r > 1e-6 ? new ArcEnt(arc.Center, r, arc.StartAngle, arc.EndAngle) : null;
        }
        if (src is PolylineEnt pl && pl.Points.Count >= 2)
        {
            // Tìm đoạn gần sidePoint nhất để xác định phía
            int bestIdx = 0; double bestD = double.MaxValue;
            int segCount = pl.Closed ? pl.Points.Count : pl.Points.Count - 1;
            for (int i = 0; i < segCount; i++)
            {
                var a = pl.Points[i]; var b = pl.Points[(i + 1) % pl.Points.Count];
                double d = Geo2.DistPointSeg(sidePoint, a, b);
                if (d < bestD) { bestD = d; bestIdx = i; }
            }
            var sa = pl.Points[bestIdx]; var sb = pl.Points[(bestIdx + 1) % pl.Points.Count];
            var sv = sb - sa;
            if (sv.Length < 1e-12) return null;
            sv.Normalize();
            var sn = new Vector(-sv.Y, sv.X);
            double sign = Vector.Multiply(sidePoint - sa, sn) >= 0 ? 1 : -1;
            double signedDist = dist * sign;

            // Tính các đoạn dịch song song rồi lấy giao điểm
            var lines = new List<(Point A, Point B)>();
            for (int i = 0; i < segCount; i++)
            {
                var a = pl.Points[i]; var b = pl.Points[(i + 1) % pl.Points.Count];
                var v = b - a;
                if (v.Length < 1e-12) continue;
                v.Normalize();
                var n = new Vector(-v.Y, v.X) * signedDist;
                lines.Add((a + n, b + n));
            }
            if (lines.Count == 0) return null;

            var outPts = new List<Point>();
            if (!pl.Closed) outPts.Add(lines[0].A);
            for (int i = 0; i < lines.Count - 1; i++)
                outPts.Add(Intersect(lines[i].A, lines[i].B, lines[i + 1].A, lines[i + 1].B) ?? lines[i].B);
            if (pl.Closed && lines.Count > 1)
                outPts.Add(Intersect(lines[^1].A, lines[^1].B, lines[0].A, lines[0].B) ?? lines[^1].B);
            else
                outPts.Add(lines[^1].B);

            return new PolylineEnt(outPts, pl.Closed);
        }
        return null;
    }

    static Point? Intersect(Point a1, Point a2, Point b1, Point b2)
    {
        var d1 = a2 - a1; var d2 = b2 - b1;
        double denom = Geo2.Cross(d1, d2);
        if (Math.Abs(denom) < 1e-9) return null;
        double t = Geo2.Cross(b1 - a1, d2) / denom;
        return a1 + d1 * t;
    }
}
