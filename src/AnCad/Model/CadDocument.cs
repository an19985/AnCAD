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
    public Layer() { }
    public Layer(string name, Color color) { _name = name; _color = color; }
    public string Name { get => _name; set => Set(ref _name, value); }
    public Color Color { get => _color; set { if (Set(ref _color, value)) Raise(nameof(Brush)); } }
    public Brush Brush => new SolidColorBrush(_color);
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

    public CadDocument()
    {
        _name = "Drawing" + _counter++;
        var l0 = new Layer("0", Colors.White);
        Layers.Add(l0);
        _currentLayer = l0;
    }

    public List<Entity> Entities { get; } = new();
    public ObservableCollection<Layer> Layers { get; } = new();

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

    public Layer GetLayer(string name)
    {
        var l = Layers.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
        return l;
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
    }

    public Rect Extents()
    {
        Rect r = Rect.Empty;
        foreach (var e in Entities)
        {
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
        if (_undo.Count > 60)
        {
            var arr = _undo.ToArray(); _undo.Clear();
            for (int i = 49; i >= 0; i--) _undo.Push(arr[i]);
        }
        _redo.Clear();
    }

    public void EndChange()
    {
        Modified = true;
        Changed?.Invoke();
    }

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    public void Undo()
    {
        if (!CanUndo) return;
        _redo.Push(Take()); Restore(_undo.Pop()); Modified = true; Changed?.Invoke();
    }

    public void Redo()
    {
        if (!CanRedo) return;
        _undo.Push(Take()); Restore(_redo.Pop()); Modified = true; Changed?.Invoke();
    }

    public void NotifyChanged() => Changed?.Invoke();
}
