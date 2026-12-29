using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using AnCad.Geo;
using AnCad.Model;
using AnCad.Services;
using Microsoft.Win32;

namespace AnCad.Dialogs;

public partial class ImportKmlDialog : Window
{
    readonly CadDocument _doc;
    bool _ready;
    public int ImportedCount { get; private set; }

    public ImportKmlDialog(CadDocument doc)
    {
        InitializeComponent();
        _doc = doc;
        foreach (var p in Provinces.All) CbProvince.Items.Add(p);
        var match = Provinces.All.FirstOrDefault(p => p.Name == doc.Crs.ProvinceName)
                    ?? Provinces.Find("Quảng Bình")
                    ?? Provinces.All[0];
        CbProvince.SelectedItem = match;
        TbDeg.Text = match.Deg.ToString();
        TbMin.Text = match.Min.ToString("00");
        CbZone.SelectedIndex = Math.Abs(doc.Crs.K0 - 0.9996) < 1e-5 ? 1 : 0;
        _ready = true;
    }

    void OnBrowse(object sender, RoutedEventArgs e)
    {
        var ofd = new OpenFileDialog
        {
            Title = "Chọn tệp KML / KMZ / GPX",
            Filter = "Tệp bản đồ (*.kml;*.kmz;*.gpx)|*.kml;*.kmz;*.gpx|KML (*.kml)|*.kml|KMZ (*.kmz)|*.kmz|GPX (*.gpx)|*.gpx"
        };
        if (ofd.ShowDialog(this) == true) TbFile.Text = ofd.FileName;
    }

    void OnProvinceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready || CbProvince.SelectedItem is not Province p) return;
        if (CbZone.SelectedIndex == 1) { TbDeg.Text = ((int)Geodesy.Zone6Cm(p.CentralMeridian)).ToString(); TbMin.Text = "00"; }
        else { TbDeg.Text = p.Deg.ToString(); TbMin.Text = p.Min.ToString("00"); }
    }

    void OnCrsChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        CbProvince.IsEnabled = CbSystem.SelectedIndex == 0;
        OnProvinceChanged(sender, e);
    }

    void OnImport(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(TbFile.Text) || !File.Exists(TbFile.Text))
        {
            MessageBox.Show(this, "Vui lòng chọn tệp KML / KMZ / GPX hợp lệ.", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        int deg = int.TryParse(TbDeg.Text.Trim(), out var d) ? d : 105;
        int min = int.TryParse(TbMin.Text.Trim(), out var m) ? m : 0;
        double cm = deg + min / 60.0;
        double k0 = CbZone.SelectedIndex == 1 ? 0.9996 : 0.9999;
        string prov = (CbProvince.SelectedItem as Province)?.Name ?? "";
        var crs = CbSystem.SelectedIndex == 1 ? CrsDef.Utm(cm) : CrsDef.Vn2000(cm, k0, prov);
        double th = double.TryParse(TbTextH.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var h) && h > 0 ? h : 5.0;

        try
        {
            _doc.BeginChange();
            ImportedCount = KmlService.ImportIntoDocument(TbFile.Text, _doc, crs, th, ChkHatch.IsChecked == true);
            _doc.EndChange();
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Lỗi khi nhập tệp:\n" + ex.Message, "Lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
