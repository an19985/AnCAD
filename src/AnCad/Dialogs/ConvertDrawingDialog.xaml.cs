using System.Windows;
using System.Windows.Controls;
using AnCad.Geo;
using AnCad.Model;

namespace AnCad.Dialogs;

public partial class ConvertDrawingDialog : Window
{
    readonly CadDocument _doc;
    readonly HashSet<Entity> _selection;
    bool _ready;

    public ConvertDrawingDialog(CadDocument doc, HashSet<Entity> selection)
    {
        InitializeComponent();
        _doc = doc;
        _selection = selection;

        foreach (var p in Provinces.All) { CbSrcProv.Items.Add(p); CbDstProv.Items.Add(p); }
        var cur = Provinces.All.FirstOrDefault(p => p.Name == doc.Crs.ProvinceName) ?? Provinces.Find("Quảng Bình") ?? Provinces.All[0];
        CbSrcProv.SelectedItem = cur;
        CbDstProv.SelectedItem = Provinces.Find("Hà Nội") ?? Provinces.All[0];

        CbSrcSys.SelectedIndex = doc.Crs.Kind == CrsKind.WGS84_UTM ? 1 : 0;
        CbSrcZone.SelectedIndex = Math.Abs(doc.Crs.K0 - 0.9996) < 1e-5 ? 1 : 0;
        TbSrcDeg.Text = ((int)Math.Floor(doc.Crs.CentralMeridian)).ToString();
        TbSrcMin.Text = ((int)Math.Round((doc.Crs.CentralMeridian - Math.Floor(doc.Crs.CentralMeridian)) * 60)).ToString("00");

        ChkSelectedOnly.IsEnabled = selection.Count > 0;
        _ready = true;
    }

    void SyncProv(ComboBox cbSys, ComboBox cbZone, ComboBox cbProv, TextBox tbDeg, TextBox tbMin)
    {
        if (!_ready) return;
        cbProv.IsEnabled = cbSys.SelectedIndex == 0;
        if (cbProv.SelectedItem is Province p)
        {
            if (cbZone.SelectedIndex == 1) { tbDeg.Text = ((int)Geodesy.Zone6Cm(p.CentralMeridian)).ToString(); tbMin.Text = "00"; }
            else { tbDeg.Text = p.Deg.ToString(); tbMin.Text = p.Min.ToString("00"); }
        }
    }

    void OnSrcChanged(object sender, SelectionChangedEventArgs e) => SyncProv(CbSrcSys, CbSrcZone, CbSrcProv, TbSrcDeg, TbSrcMin);
    void OnSrcProvChanged(object sender, SelectionChangedEventArgs e) => SyncProv(CbSrcSys, CbSrcZone, CbSrcProv, TbSrcDeg, TbSrcMin);
    void OnDstChanged(object sender, SelectionChangedEventArgs e) => SyncProv(CbDstSys, CbDstZone, CbDstProv, TbDstDeg, TbDstMin);
    void OnDstProvChanged(object sender, SelectionChangedEventArgs e) => SyncProv(CbDstSys, CbDstZone, CbDstProv, TbDstDeg, TbDstMin);

    static CrsDef BuildCrs(ComboBox cbSys, ComboBox cbZone, ComboBox cbProv, TextBox tbDeg, TextBox tbMin)
    {
        int deg = int.TryParse(tbDeg.Text.Trim(), out var d) ? d : 105;
        int min = int.TryParse(tbMin.Text.Trim(), out var m) ? m : 0;
        double cm = deg + min / 60.0;
        double k0 = cbZone.SelectedIndex == 1 ? 0.9996 : 0.9999;
        string prov = (cbProv.SelectedItem as Province)?.Name ?? "";
        return cbSys.SelectedIndex == 1 ? CrsDef.Utm(cm) : CrsDef.Vn2000(cm, k0, prov);
    }

    void OnConvert(object sender, RoutedEventArgs e)
    {
        var src = BuildCrs(CbSrcSys, CbSrcZone, CbSrcProv, TbSrcDeg, TbSrcMin);
        var dst = BuildCrs(CbDstSys, CbDstZone, CbDstProv, TbDstDeg, TbDstMin);
        var targets = (ChkSelectedOnly.IsChecked == true && _selection.Count > 0)
            ? _selection.ToList()
            : _doc.Entities.ToList();

        if (targets.Count == 0)
        {
            MessageBox.Show(this, "Không có đối tượng nào để chuyển tọa độ.", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        _doc.BeginChange();
        foreach (var ent in targets)
        {
            ent.Transform(p =>
            {
                var (ne, nn) = Geodesy.Convert(src, dst, p.X, p.Y);
                return new Point(ne, nn);
            }, 1.0, 0.0);
        }
        if (ChkSelectedOnly.IsChecked != true) _doc.Crs = dst.Clone();
        _doc.EndChange();

        MessageBox.Show(this, $"Đã chuyển tọa độ {targets.Count} đối tượng\ntừ {src}\nsang {dst}.",
            "Hoàn tất", MessageBoxButton.OK, MessageBoxImage.Information);
        DialogResult = true;
        Close();
    }
}
