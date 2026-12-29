using System.Windows;
using System.Windows.Media;
using AnCad.Model;

namespace AnCad.Dialogs;

public partial class LayerManagerDialog : Window
{
    readonly CadDocument _doc;
    static readonly Color[] Palette =
    {
        Colors.White,
        Color.FromRgb(0xFF, 0x55, 0x55),
        Color.FromRgb(0xFF, 0xD2, 0x3F),
        Color.FromRgb(0x50, 0xFA, 0x7B),
        Color.FromRgb(0x56, 0xD4, 0xDD),
        Color.FromRgb(0x61, 0xAF, 0xEF),
        Color.FromRgb(0xC6, 0x78, 0xDD),
        Color.FromRgb(0xFF, 0x9E, 0x64),
        Color.FromRgb(0xA0, 0xA8, 0xB8)
    };
    int _colorCycle;

    public LayerManagerDialog(CadDocument doc)
    {
        InitializeComponent();
        _doc = doc;
        GridLayers.ItemsSource = doc.Layers;
        GridLayers.SelectedItem = doc.CurrentLayer;
        UpdateInfo();
    }

    void UpdateInfo() => TbCurrent.Text = $"Lớp hiện hành: {_doc.CurrentLayer?.Name}";

    void OnAddLayer(object sender, RoutedEventArgs e)
    {
        int i = _doc.Layers.Count;
        string name;
        do { name = $"Layer{i++}"; } while (_doc.GetLayer(name) != null);
        var l = new Layer(name, Palette[_doc.Layers.Count % Palette.Length]);
        _doc.Layers.Add(l);
        GridLayers.SelectedItem = l;
    }

    void OnSetCurrent(object sender, RoutedEventArgs e)
    {
        if (GridLayers.SelectedItem is Layer l)
        {
            _doc.CurrentLayer = l;
            UpdateInfo();
        }
    }

    void OnChangeColor(object sender, RoutedEventArgs e)
    {
        if (GridLayers.SelectedItem is not Layer l) return;
        _colorCycle = (_colorCycle + 1) % Palette.Length;
        l.Color = Palette[_colorCycle];
        _doc.NotifyChanged();
    }

    void OnDeleteLayer(object sender, RoutedEventArgs e)
    {
        if (GridLayers.SelectedItem is not Layer l) return;
        if (string.Equals(l.Name, "0", StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "Không thể xóa lớp mặc định 0.", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (_doc.Entities.Any(en => string.Equals(en.Layer, l.Name, StringComparison.OrdinalIgnoreCase)))
        {
            MessageBox.Show(this, $"Lớp \"{l.Name}\" đang chứa đối tượng, không thể xóa.", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _doc.Layers.Remove(l);
        if (_doc.CurrentLayer == l) _doc.CurrentLayer = _doc.Layers[0];
        UpdateInfo();
    }

    void OnClose(object sender, RoutedEventArgs e)
    {
        _doc.NotifyChanged();
        Close();
    }
}
