using System.Windows;

namespace AnCad.Model;

/// <summary>
/// Chỉ mục không gian dạng lưới đều lưu phẳng (CSR — Compressed Sparse Row):
/// không cấp phát hàng trăm nghìn List&lt;int&gt;, xây dựng &lt;10 ms cho 300.000 đối tượng,
/// hỗ trợ cắt tỉa viewport, HitTest, bắt điểm OSNAP và chọn cửa sổ tốc độ O(1).
/// </summary>
public sealed class SpatialGrid
{
    Rect _bounds = Rect.Empty;
    int _nx, _ny;
    double _invCellW, _invCellH;

    // Dữ liệu phẳng CSR: ô c chứa các chỉ số đối tượng trong _cellData[_cellStart[c] .. _cellStart[c+1]]
    int[] _cellStart = Array.Empty<int>();
    int[] _cellData = Array.Empty<int>();
    int[] _big = Array.Empty<int>();

    int _entityCount;
    int _docVersion;

    // Mảng đánh dấu tái sử dụng để khử trùng lặp không cấp phát bộ nhớ
    int[] _stamp = Array.Empty<int>();
    int _stampId;

    public bool IsValid(int entityCount, int docVersion)
        => _cellStart.Length > 0 && _entityCount == entityCount && _docVersion == docVersion;

    public void Build(IReadOnlyList<Entity> entities, int docVersion)
    {
        _entityCount = entities.Count;
        _docVersion = docVersion;

        if (_entityCount == 0)
        {
            _bounds = Rect.Empty;
            _nx = _ny = 0;
            _cellStart = new int[1];
            _cellData = Array.Empty<int>();
            _big = Array.Empty<int>();
            return;
        }

        double minX = double.MaxValue, minY = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue;
        for (int i = 0; i < _entityCount; i++)
        {
            var b = entities[i].Bounds;
            if (!IsValidRect(b)) continue;
            if (b.Left < minX) minX = b.Left;
            if (b.Top < minY) minY = b.Top;
            if (b.Right > maxX) maxX = b.Right;
            if (b.Bottom > maxY) maxY = b.Bottom;
        }

        if (minX > maxX || minY > maxY)
        {
            _bounds = Rect.Empty;
            _nx = _ny = 0;
            _cellStart = new int[1];
            _cellData = Array.Empty<int>();
            _big = Array.Empty<int>();
            return;
        }

        double w = Math.Max(maxX - minX, 1e-6);
        double h = Math.Max(maxY - minY, 1e-6);
        _bounds = new Rect(minX, minY, w, h);

        double targetCells = Math.Clamp(_entityCount / 10.0, 16.0, 256.0 * 256.0);
        double aspect = Math.Clamp(w / h, 0.05, 20.0);
        _nx = Math.Clamp((int)Math.Sqrt(targetCells * aspect), 4, 256);
        _ny = Math.Clamp((int)Math.Sqrt(targetCells / aspect), 4, 256);
        _invCellW = _nx / w;
        _invCellH = _ny / h;

        int numCells = _nx * _ny;
        var counts = new int[numCells];
        var bigList = new List<int>();

        // Lượt 1: đếm số phần tử mỗi ô
        for (int i = 0; i < _entityCount; i++)
        {
            var b = entities[i].Bounds;
            if (!IsValidRect(b)) continue;
            int ix0 = Math.Clamp((int)((b.Left - minX) * _invCellW), 0, _nx - 1);
            int ix1 = Math.Clamp((int)((b.Right - minX) * _invCellW), 0, _nx - 1);
            int iy0 = Math.Clamp((int)((b.Top - minY) * _invCellH), 0, _ny - 1);
            int iy1 = Math.Clamp((int)((b.Bottom - minY) * _invCellH), 0, _ny - 1);

            if ((long)(ix1 - ix0 + 1) * (iy1 - iy0 + 1) > 48)
            {
                bigList.Add(i);
                continue;
            }
            for (int iy = iy0; iy <= iy1; iy++)
            {
                int row = iy * _nx;
                for (int ix = ix0; ix <= ix1; ix++)
                    counts[row + ix]++;
            }
        }

        // Prefix sum -> _cellStart
        var start = new int[numCells + 1];
        int total = 0;
        for (int c = 0; c < numCells; c++)
        {
            start[c] = total;
            total += counts[c];
        }
        start[numCells] = total;

        var data = new int[total];
        Array.Copy(start, counts, numCells); // tái sử dụng counts làm con trỏ ghi

        // Lượt 2: điền chỉ số đối tượng vào mảng phẳng
        for (int i = 0; i < _entityCount; i++)
        {
            var b = entities[i].Bounds;
            if (!IsValidRect(b)) continue;
            int ix0 = Math.Clamp((int)((b.Left - minX) * _invCellW), 0, _nx - 1);
            int ix1 = Math.Clamp((int)((b.Right - minX) * _invCellW), 0, _nx - 1);
            int iy0 = Math.Clamp((int)((b.Top - minY) * _invCellH), 0, _ny - 1);
            int iy1 = Math.Clamp((int)((b.Bottom - minY) * _invCellH), 0, _ny - 1);

            if ((long)(ix1 - ix0 + 1) * (iy1 - iy0 + 1) > 48) continue;
            for (int iy = iy0; iy <= iy1; iy++)
            {
                int row = iy * _nx;
                for (int ix = ix0; ix <= ix1; ix++)
                    data[counts[row + ix]++] = i;
            }
        }

        _cellStart = start;
        _cellData = data;
        _big = bigList.Count > 0 ? bigList.ToArray() : Array.Empty<int>();
    }

    /// <summary>
    /// Truy vấn chỉ số các đối tượng có thể giao với hình chữ nhật thế giới <paramref name="r"/>.
    /// Trả về <c>true</c> nếu vùng truy vấn phủ phần lớn bản vẽ (người gọi duyệt trực tiếp 0..Count-1).
    /// </summary>
    public bool QueryRect(Rect r, List<int> results, bool sortResults = false)
        => QueryRectCore(r, results, ref _stamp, ref _stampId, sortResults);

    /// <summary>Phiên bản an toàn đa luồng (dùng bộ đệm đánh dấu riêng của luồng gọi).</summary>
    public bool QueryRectThreadSafe(Rect r, List<int> results, ref int[] stampBuf, ref int stampId, bool sortResults = false)
        => QueryRectCore(r, results, ref stampBuf, ref stampId, sortResults);

    bool QueryRectCore(Rect r, List<int> results, ref int[] stampBuf, ref int stampId, bool sortResults)
    {
        results.Clear();
        if (_entityCount == 0 || _nx == 0 || _bounds.IsEmpty) return false;
        if (!r.IntersectsWith(_bounds)) return false;

        int ix0 = Math.Clamp((int)((r.Left - _bounds.Left) * _invCellW), 0, _nx - 1);
        int ix1 = Math.Clamp((int)((r.Right - _bounds.Left) * _invCellW), 0, _nx - 1);
        int iy0 = Math.Clamp((int)((r.Top - _bounds.Top) * _invCellH), 0, _ny - 1);
        int iy1 = Math.Clamp((int)((r.Bottom - _bounds.Top) * _invCellH), 0, _ny - 1);

        long covered = (long)(ix1 - ix0 + 1) * (iy1 - iy0 + 1);
        if (covered * 4 >= (long)_nx * _ny * 3) return true;

        if (stampBuf == null || stampBuf.Length < _entityCount) stampBuf = new int[_entityCount];
        if (++stampId == int.MaxValue)
        {
            Array.Clear(stampBuf);
            stampId = 1;
        }
        int stamp = stampId;

        for (int i = 0; i < _big.Length; i++)
        {
            int idx = _big[i];
            stampBuf[idx] = stamp;
            results.Add(idx);
        }

        for (int iy = iy0; iy <= iy1; iy++)
        {
            int row = iy * _nx;
            for (int ix = ix0; ix <= ix1; ix++)
            {
                int ci = row + ix;
                int s = _cellStart[ci], e = _cellStart[ci + 1];
                for (int k = s; k < e; k++)
                {
                    int idx = _cellData[k];
                    if (stampBuf[idx] != stamp)
                    {
                        stampBuf[idx] = stamp;
                        results.Add(idx);
                    }
                }
            }
        }

        if (sortResults && results.Count > 1) results.Sort();
        return false;
    }

    static bool IsValidRect(Rect b)
        => !b.IsEmpty && !double.IsNaN(b.X) && !double.IsInfinity(b.X)
           && !double.IsNaN(b.Y) && !double.IsInfinity(b.Y)
           && !double.IsNaN(b.Width) && !double.IsInfinity(b.Width)
           && !double.IsNaN(b.Height) && !double.IsInfinity(b.Height);
}
