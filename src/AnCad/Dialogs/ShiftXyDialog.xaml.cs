using System.Globalization;
using System.Windows;
using AnCad.Model;

namespace AnCad.Dialogs;

public partial class ShiftXyDialog : Window
{
    readonly CadDocument _doc;
    readonly HashSet<Entity> _selection;

    public ShiftXyDialog(CadDocument doc, HashSet<Entity> selection)
    {
        InitializeComponent();
        _doc = doc;
        _selection = selection;
        ChkSelected.IsEnabled = selection.Count > 0;
        ChkSelected.IsChecked = selection.Count > 0;
    }

    void OnApply(object sender, RoutedEventArgs e)
    {
        if (!double.TryParse(TbDx.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var dx) ||
            !double.TryParse(TbDy.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var dy))
        {
            MessageBox.Show(this, "Vui lòng nhập giá trị số hợp lệ.", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var targets = (ChkSelected.IsChecked == true && _selection.Count > 0) ? _selection.ToList() : _doc.Entities.ToList();
        _doc.BeginChange();
        var v = new Vector(dx, dy);
        foreach (var ent in targets) ent.Move(v);
        _doc.EndChange();
        DialogResult = true;
        Close();
    }
}
