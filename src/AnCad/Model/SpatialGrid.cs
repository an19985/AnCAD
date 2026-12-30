using System.Windows;

namespace AnCad.Model;

/// <summary>
/// Chỉ mục không gian dạng lưới đều (uniform grid) giúp cắt tỉa viewport, HitTest, bắt điểm (OSNAP)
/// và chọn bằng cửa sổ đạt tốc độ O(1) trên bản vẽ hàng trăm nghìn đối tượng.
/// </summary>
public sealed class SpatialGrid
{
    Rect _bounds = Rect.Empty;
    int _nx, _ny;
    double _invCellW, _invCellH;
    List<int>[] _cells;
    readonly List<int> _big = new();
    int _entityCount;
    int _docVersion;

    // Mảng đánh dấu tái sử dụng để khử trùng lặp không cấp phát bộ nhớ
    int[] _stamp = Array.Empty<int>();
    int _stampId;

    public bool IsValid(int entityCount, int docVersion)
        => _cells != null && _entityCount == entityCount && _docVersion == docVersion;

    public void Build(IReadOnlyList<Entity> entities, int docVersion)
    {
        _entityCount = entities.Count;
        _docVersion = docVersion;
        _big.Clear();

        if (_entityCount == 0)
        {
            _bounds = Rect.Empty;
            _nx = _ny = 0;
            _cells = Array.Empty<List<int>>();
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
            _cells = Array.Empty<List<int>>();
            return;
        }

        double w = Math.Max(maxX - minX, 1e-6);
        double h = Math.Max(maxY - minY, 1e-6);
        _bounds = new Rect(minX, minY, w, h);

        double targetCells = Math.Clamp(_entityCount / 8.0, 16.0, 1024.0 * 1024.0);
        double aspect = Math.Clamp(w / h, 0.05, 20.0);
        _nx = Math.Clamp((int)Math.Sqrt(targetCells * aspect), 4, 1024);
        _ny = Math.Clamp((int)Math.Sqrt(targetCells / aspect), 4, 1024);
        _invCellW = _nx / w;
        _invCellH = _ny / h;
        _cells = new List<int>[_nx * _ny];

        for (int i = 0; i < _entityCount; i++)
        {
            var b = entities[i].Bounds;
            if (!IsValidRect(b)) continue;
            int ix0 = Math.Clamp((int)((b.Left - minX) * _invCellW), 0, _nx - 1);
            int ix1 = Math.Clamp((int)((b.Right - minX) * _invCellW), 0, _nx - 1);
            int iy0 = Math.Clamp((int)((b.Top - minY) * _invCellH), 0, _ny - 1);
            int iy1 = Math.Clamp((int)((b.Bottom - minY) * _invCellH), 0, _ny - 1);

            long span = (long)(ix1 - ix0 + 1) * (iy1 - iy0 + 1);
            if (span > 64)
            {
                _big.Add(i);
                continue;
            }
            for (int iy = iy0; iy <= iy1; iy++)
            {
                int row = iy * _nx;
                for (int ix = ix0; ix <= ix1; ix++)
                {
                    int ci = row + ix;
                    var list = _cells[ci];
                    if (list == null) _cells[ci] = list = new List<int>(4);
                    list.Add(i);
                }
            }
        }
    }

    /// <summary>
    /// Truy vấn chỉ số các đối tượng có thể giao với hình chữ nhật thế giới <paramref name="r"/>.
    /// Trả về <c>true</c> nếu vùng truy vấn phủ phần lớn bản vẽ (người gọi nên duyệt trực tiếp 0..Count-1).
    /// Nếu trả về <c>false</c>, <paramref name="results"/> chứa các chỉ số đã khử trùng lặp và sắp xếp tăng dần.
    /// </summary>
    public bool QueryRect(Rect r, List<int> results, bool sortResults = true)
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

        if (_stamp.Length < _entityCount) _stamp = new int[_entityCount];
        if (++_stampId == int.MaxValue)
        {
            Array.Clear(_stamp);
            _stampId = 1;
        }
        int stamp = _stampId;

        for (int i = 0; i < _big.Count; i++)
        {
            int idx = _big[i];
            _stamp[idx] = stamp;
            results.Add(idx);
        }

        for (int iy = iy0; iy <= iy1; iy++)
        {
            int row = iy * _nx;
            for (int ix = ix0; ix <= ix1; ix++)
            {
                var cell = _cells[row + ix];
                if (cell == null) continue;
                for (int k = 0; k < cell.Count; k++)
                {
                    int idx = cell[k];
                    if (_stamp[idx] != stamp)
                    {
                        _stamp[idx] = stamp;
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
