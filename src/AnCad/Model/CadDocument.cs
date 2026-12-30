using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using AnCad.Geo;

namespace AnCad.Model;

public abstract class Notifier : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler PropertyChanged;
    protected void Raise([CallerMemberName] string name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value; Raise(name); return true;
    }
}

public sealed class Layer : Notifier
{
    string _name; Color _color = Colors.White; bool _visible = true, _frozen, _locked; double _lw;
    SolidColorBrush _brush;
    public Layer() { }
    public Layer(string name, Color color) { _name = name; _color = color; }
    public string Name { get => _name; set => Set(ref _name, value); }
    public Color Color { get => _color; set { if (Set(ref _color, value)) { _brush = null; Raise(nameof(Brush)); } } }
    public Brush Brush
    {
        get
        {
            if (_brush == null)
            {
                var b = new SolidColorBrush(_color);
                b.Freeze();
                _brush = b;
            }
            return _brush;
        }
    }
    public bool Visible { get => _visible; set => Set(ref _visible, value); }
    public bool Frozen { get => _frozen; set => Set(ref _frozen, value); }
    public bool Locked { get => _locked; set => Set(ref _locked, value); }
    public double LineWeight { get => _lw; set => Set(ref _lw, value); }
    public bool IsShown => _visible && !_frozen;
    public Layer Clone() => new(_name, _color) { _visible = _visible, _frozen = _frozen, _locked = _locked, _lw = _lw };
    public override string ToString() => Name;
}

public sealed class CadDocument : Notifier
{
    static int _counter = 1;
    string _name, _filePath; bool _modified; Layer _currentLayer;

    // Chỉ mục lớp O(1) theo tên (không phân biệt hoa thường)
    readonly Dictionary<string, Layer> _layerMap = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<Layer> _subscribedLayers = new();
    bool _layerMapDirty = true;

    readonly SpatialGrid _spatial = new();
    readonly RenderSceneCache _displayCache = new();

    public CadDocument()
    {
        _name = "Drawing" + _counter++;
        Layers.CollectionChanged += OnLayersCollectionChanged;
        var l0 = new Layer("0", Colors.White);
        Layers.Add(l0);
        _currentLayer = l0;
    }

    public List<Entity> Entities { get; } = new();
    public ObservableCollection<Layer> Layers { get; } = new();

    /// <summary>Phiên bản hình học của bản vẽ (tăng khi thêm/sửa/xóa/undo/redo).</summary>
    public int Version { get; private set; }

    /// <summary>Chỉ mục không gian (tự xây dựng lười biếng khi cần).</summary>
    public SpatialGrid Spatial
    {
        get
        {
            if (!_spatial.IsValid(Entities.Count, Version))
                _spatial.Build(Entities, Version);
            return _spatial;
        }
    }

    /// <summary>Danh sách hiển thị phẳng theo lớp (RTC float + Chunk) để vẽ đa nhân siêu nhanh.</summary>
    public RenderSceneCache DisplayCache
    {
        get
        {
            if (!_displayCache.IsValid(Entities.Count, Version))
                _displayCache.Build(Entities, Version);
            return _displayCache;
        }
    }

    public string Name { get => _name; set => Set(ref _name, value); }
    public string FilePath { get => _filePath; set { Set(ref _filePath, value); if (value != null) Name = System.IO.Path.GetFileName(value); } }
    public bool Modified { get => _modified; set { if (Set(ref _modified, value)) Raise(nameof(Title)); } }
    public string Title => Name + (Modified ? "*" : "");

    public Layer CurrentLayer { get => _currentLayer; set { if (value != null) Set(ref _currentLayer, value); } }
    /// <summary>Màu hiện hành cho đối tượng mới (null = theo lớp).</summary>
    public Color? CurrentColor { get; set; }
    public double TextHeight { get; set; } = 2.5;

    /// <summary>Hệ tọa độ của bản vẽ (dùng cho ID điểm, xuất KML...).</summary>
    public CrsDef Crs { get; set; } = CrsDef.Vn2000(105.0, 0.9999, "Hà Nội");

    /// <summary>Định dạng và phiên bản CAD gốc khi mở tệp (giữ nguyên khi bấm Lưu).</summary>
    public bool OriginalIsDwg { get; set; }
    public ACadSharp.ACadVersion OriginalVersion { get; set; } = ACadSharp.ACadVersion.AC1027;

    public event Action Changed;
    public event Action LayerAppearanceChanged;

    void OnLayersCollectionChanged(object sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
        {
            foreach (var old in _subscribedLayers) old.PropertyChanged -= OnLayerPropertyChanged;
            _subscribedLayers.Clear();
            foreach (var l in Layers)
                if (_subscribedLayers.Add(l)) l.PropertyChanged += OnLayerPropertyChanged;
        }
        else
        {
            if (e.OldItems != null)
                foreach (Layer l in e.OldItems)
                    if (_subscribedLayers.Remove(l)) l.PropertyChanged -= OnLayerPropertyChanged;
            if (e.NewItems != null)
                foreach (Layer l in e.NewItems)
                    if (_subscribedLayers.Add(l)) l.PropertyChanged += OnLayerPropertyChanged;
        }
        _layerMapDirty = true;
        LayerAppearanceChanged?.Invoke();
    }

    void OnLayerPropertyChanged(object sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Layer.Name))
            _layerMapDirty = true;
        if (e.PropertyName is nameof(Layer.Visible) or nameof(Layer.Frozen) or nameof(Layer.Color)
            or nameof(Layer.LineWeight) or nameof(Layer.Locked) or nameof(Layer.Name))
        {
            LayerAppearanceChanged?.Invoke();
        }
    }

    void EnsureLayerMap()
    {
        if (!_layerMapDirty) return;
        _layerMap.Clear();
        for (int i = 0; i < Layers.Count; i++)
        {
            var l = Layers[i];
            if (l.Name != null && !_layerMap.ContainsKey(l.Name))
                _layerMap[l.Name] = l;
        }
        _layerMapDirty = false;
    }

    public Layer GetLayer(string name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        EnsureLayerMap();
        return _layerMap.TryGetValue(name, out var l) ? l : null;
    }

    public Layer EnsureLayer(string name, Color? color = null)
    {
        var l = GetLayer(name);
        if (l == null) { l = new Layer(name, color ?? Colors.White); Layers.Add(l); }
        return l;
    }

    public Color ColorOf(Entity e)
    {
        if (e.Color.HasValue) return e.Color.Value;
        return GetLayer(e.Layer)?.Color ?? Colors.White;
    }

    public bool IsVisible(Entity e) => GetLayer(e.Layer)?.IsShown ?? true;
    public bool IsLocked(Entity e) => GetLayer(e.Layer)?.Locked ?? false;

    public void Add(Entity e, bool applyCurrent = true)
    {
        if (applyCurrent)
        {
            e.Layer = CurrentLayer.Name;
            if (e.Color == null) e.Color = CurrentColor;
        }
        else EnsureLayer(e.Layer);
        Entities.Add(e);
        Version++;
    }

    /// <summary>
    /// Tính trước hộp bao (Bounds) và xây chỉ mục không gian trên luồng nền ngay khi nạp tệp lớn,
    /// giúp hiển thị khung hình đầu tiên tức thì không khựng giao diện.
    /// </summary>
    public void PrepareForDisplay()
    {
        EnsureLayerMap();
        _displayCache.Build(Entities, Version); // Cũng đồng thời làm ấm Bounds song song trên mọi nhân CPU
        _spatial.Build(Entities, Version);
    }

    public Rect Extents()
    {
        Rect r = Rect.Empty;
        for (int i = 0; i < Entities.Count; i++)
        {
            var e = Entities[i];
            if (!IsVisible(e)) continue;
            var b = e.Bounds;
            if (b.IsEmpty || double.IsNaN(b.X) || double.IsInfinity(b.X)) continue;
            r.Union(b);
        }
        return r;
    }

    // ---------------- Undo / Redo (lưu ảnh chụp trạng thái) ----------------
    sealed record Snapshot(List<Entity> Entities, List<Layer> Layers, string Current);
    readonly Stack<Snapshot> _undo = new(), _redo = new();

    Snapshot Take() => new(Entities.Select(e => e.Clone()).ToList(), Layers.Select(l => l.Clone()).ToList(), CurrentLayer?.Name);

    void Restore(Snapshot s)
    {
        Entities.Clear(); Entities.AddRange(s.Entities.Select(e => e.Clone()));
        Layers.Clear(); foreach (var l in s.Layers) Layers.Add(l.Clone());
        CurrentLayer = GetLayer(s.Current) ?? Layers.FirstOrDefault();
    }

    /// <summary>Gọi trước mỗi thao tác sửa đổi bản vẽ.</summary>
    public void BeginChange()
    {
        _undo.Push(Take());
        int maxUndo = Entities.Count > 300_000 ? 3
                    : Entities.Count > 100_000 ? 8
                    : Entities.Count > 20_000 ? 20
                    : 60;
        if (_undo.Count > maxUndo)
        {
            var arr = _undo.ToArray(); // arr[0] là bản mới nhất
            _undo.Clear();
            for (int i = maxUndo - 1; i >= 0; i--) _undo.Push(arr[i]);
        }
        _redo.Clear();
    }

    public void EndChange()
    {
        Version++;
        Modified = true;
        Changed?.Invoke();
    }

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    public void Undo()
    {
        if (!CanUndo) return;
        _redo.Push(Take()); Restore(_undo.Pop()); Version++; Modified = true; Changed?.Invoke();
    }

    public void Redo()
    {
        if (!CanRedo) return;
        _undo.Push(Take()); Restore(_redo.Pop()); Version++; Modified = true; Changed?.Invoke();
    }

    public void NotifyChanged()
    {
        Version++;
        Changed?.Invoke();
    }
}
