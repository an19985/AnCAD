using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using AnCad.Model;

namespace AnCad.Dialogs;

/// <summary>Hộp thoại Thuộc tính đối tượng (Properties — Ctrl+1).</summary>
public sealed class PropertiesDialog : Window
{
    readonly CadDocument _doc;
    readonly List<Entity> _items;
    readonly ComboBox _cbLayer;
    readonly TextBox _tbText, _tbHeight, _tbFont, _tbRadius;

    public PropertiesDialog(CadDocument doc, List<Entity> selection)
    {
        _doc = doc;
        _items = selection;
        Title = $"Thuộc tính đối tượng ({selection.Count} đối tượng)";
        Width = 420;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (System.Windows.Media.Brush)Application.Current.FindResource("BgMain");
        Foreground = (System.Windows.Media.Brush)Application.Current.FindResource("FgMain");

        var root = new StackPanel { Margin = new Thickness(14) };

        string typeSummary = selection.Select(e => e.TypeName).Distinct().Count() == 1
            ? selection[0].TypeName
            : $"Hỗn hợp ({selection.Count} đối tượng)";
        root.Children.Add(new TextBlock { Text = $"Loại: {typeSummary}", FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 10) });

        // Layer
        root.Children.Add(new TextBlock { Text = "Lớp (Layer):", Margin = new Thickness(0, 0, 0, 4) });
        _cbLayer = new ComboBox { Margin = new Thickness(0, 0, 0, 10) };
        foreach (var l in doc.Layers) _cbLayer.Items.Add(l.Name);
        if (selection.Select(e => e.Layer).Distinct().Count() == 1) _cbLayer.SelectedItem = selection[0].Layer;
        root.Children.Add(_cbLayer);

        // Chi tiết theo loại
        if (selection.Count == 1)
        {
            var e = selection[0];
            var inv = CultureInfo.InvariantCulture;
            if (e is LineEnt ln)
                root.Children.Add(new TextBlock { Text = $"Chiều dài: {ln.Length.ToString("0.000", inv)} m", Margin = new Thickness(0, 0, 0, 10) });
            else if (e is PolylineEnt pl)
                root.Children.Add(new TextBlock { Text = $"Số đỉnh: {pl.Points.Count} • Chiều dài: {pl.Length.ToString("0.000", inv)} m" + (pl.Closed ? $" • Diện tích: {pl.Area.ToString("0.00", inv)} m²" : ""), Margin = new Thickness(0, 0, 0, 10) });
            else if (e is CircleEnt ci)
            {
                root.Children.Add(new TextBlock { Text = "Bán kính (R):", Margin = new Thickness(0, 0, 0, 4) });
                _tbRadius = new TextBox { Text = ci.Radius.ToString("0.####", inv), Margin = new Thickness(0, 0, 0, 10) };
                root.Children.Add(_tbRadius);
            }
            else if (e is TextEnt tx)
            {
                root.Children.Add(new TextBlock { Text = "Nội dung chữ:", Margin = new Thickness(0, 0, 0, 4) });
                _tbText = new TextBox { Text = tx.Text, Margin = new Thickness(0, 0, 0, 8) };
                root.Children.Add(_tbText);

                root.Children.Add(new TextBlock { Text = "Chiều cao chữ:", Margin = new Thickness(0, 0, 0, 4) });
                _tbHeight = new TextBox { Text = tx.Height.ToString("0.####", inv), Margin = new Thickness(0, 0, 0, 8) };
                root.Children.Add(_tbHeight);

                root.Children.Add(new TextBlock { Text = "Font / SHX:", Margin = new Thickness(0, 0, 0, 4) });
                _tbFont = new TextBox { Text = tx.FontName ?? "Arial", Margin = new Thickness(0, 0, 0, 10) };
                root.Children.Add(_tbFont);
            }
        }

        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0) };
        btns.Children.Add(new Button { Content = "Hủy", Width = 80, Margin = new Thickness(0, 0, 8, 0), IsCancel = true });
        var ok = new Button { Content = "Áp dụng", Width = 100, IsDefault = true };
        ok.Click += OnApply;
        btns.Children.Add(ok);
        root.Children.Add(btns);
        Content = root;
    }

    void OnApply(object sender, RoutedEventArgs e)
    {
        var inv = CultureInfo.InvariantCulture;
        _doc.BeginChange();
        if (_cbLayer.SelectedItem is string layer)
            foreach (var ent in _items) ent.Layer = layer;
        if (_items.Count == 1)
        {
            if (_items[0] is CircleEnt ci && _tbRadius != null && double.TryParse(_tbRadius.Text.Replace(',', '.'), NumberStyles.Float, inv, out var r) && r > 0)
            {
                ci.Radius = r; ci.InvalidateBounds();
            }
            else if (_items[0] is TextEnt tx)
            {
                if (_tbText != null) tx.Text = _tbText.Text;
                if (_tbHeight != null && double.TryParse(_tbHeight.Text.Replace(',', '.'), NumberStyles.Float, inv, out var h) && h > 0) tx.Height = h;
                if (_tbFont != null && !string.IsNullOrWhiteSpace(_tbFont.Text)) tx.FontName = _tbFont.Text.Trim();
                tx.InvalidateBounds();
            }
        }
        _doc.EndChange();
        DialogResult = true;
        Close();
    }
}
