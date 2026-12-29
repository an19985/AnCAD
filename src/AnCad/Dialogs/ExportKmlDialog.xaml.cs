using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using AnCad.Geo;
using AnCad.Model;
using AnCad.Services;
using Microsoft.Win32;

namespace AnCad.Dialogs;

public partial class ExportKmlDialog : Window
{
    readonly CadDocument _doc;
    bool _ready;

    public ExportKmlDialog(CadDocument doc)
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
        CbSystem.SelectedIndex = doc.Crs.Kind switch
        {
            CrsKind.WGS84_UTM => 1,
            CrsKind.WGS84_LatLon => 2,
            _ => 0
        };
        _ready = true;
        UpdateEnableStates();
    }

    void OnProvinceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        if (CbProvince.SelectedItem is Province p)
        {
            if (CbZone.SelectedIndex == 1)
            {
                double cm6 = Geodesy.Zone6Cm(p.CentralMeridian);
                TbDeg.Text = ((int)cm6).ToString();
                TbMin.Text = "00";
            }
            else
            {
                TbDeg.Text = p.Deg.ToString();
                TbMin.Text = p.Min.ToString("00");
            }
        }
    }

    void OnCrsControlChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        UpdateEnableStates();
        if (CbSystem.SelectedIndex == 0 && CbProvince.SelectedItem is Province p)
        {
            if (CbZone.SelectedIndex == 1)
            {
                TbDeg.Text = ((int)Geodesy.Zone6Cm(p.CentralMeridian)).ToString();
                TbMin.Text = "00";
            }
            else
            {
                TbDeg.Text = p.Deg.ToString();
                TbMin.Text = p.Min.ToString("00");
            }
        }
    }

    void OnPresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        if (CbKttPreset.SelectedIndex == 1)
        {
            CbZone.SelectedIndex = 1;
            TbDeg.Text = "105";
            TbMin.Text = "00";
        }
        else if (CbKttPreset.SelectedIndex == 0 && CbProvince.SelectedItem is Province p)
        {
            CbZone.SelectedIndex = 0;
            TbDeg.Text = p.Deg.ToString();
            TbMin.Text = p.Min.ToString("00");
        }
    }

    void UpdateEnableStates()
    {
        bool isLatLon = CbSystem.SelectedIndex == 2;
        CbZone.IsEnabled = !isLatLon;
        CbProvince.IsEnabled = CbSystem.SelectedIndex == 0;
        TbDeg.IsEnabled = !isLatLon;
        TbMin.IsEnabled = !isLatLon;
        CbDegFormat.IsEnabled = isLatLon;
    }

    CrsDef ReadCrs()
    {
        int deg = int.TryParse(TbDeg.Text.Trim(), out var d) ? d : 105;
        int min = int.TryParse(TbMin.Text.Trim(), out var m) ? m : 0;
        double cm = deg + min / 60.0;
        double k0 = CbZone.SelectedIndex == 1 ? 0.9996 : 0.9999;
        string prov = (CbProvince.SelectedItem as Province)?.Name ?? "";
        return CbSystem.SelectedIndex switch
        {
            1 => CrsDef.Utm(cm),
            2 => CrsDef.LatLon(),
            _ => CrsDef.Vn2000(cm, k0, prov)
        };
    }

    KmlExportOptions ReadOptions()
    {
        var fmt = RbKmz.IsChecked == true ? ExportFormat.KMZ : (RbGpx.IsChecked == true ? ExportFormat.GPX : ExportFormat.KML);
        int opacity = int.TryParse(TbOpacity.Text.Trim(), out var op) ? Math.Clamp(op, 0, 100) : 50;
        double splitMb = double.TryParse(TbSplitMb.Text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var mb) ? mb : 4.9;
        string alt = (CbAltitude.SelectedItem as ComboBoxItem)?.Tag as string ?? "clampToGround";
        return new KmlExportOptions
        {
            SourceCrs = ReadCrs(),
            Format = fmt,
            ConvertTextToPolyline = ChkTextToPoly.IsChecked == true,
            FillHatch = ChkHatch.IsChecked == true,
            HatchOpacityPercent = opacity,
            AltitudeMode = alt,
            SplitKml = ChkSplit.IsChecked == true,
            SplitMaxMb = splitMb,
            JoinLines = ChkJoin.IsChecked == true
        };
    }

    void OnConvertClick(object sender, RoutedEventArgs e)
    {
        var opt = ReadOptions();
        _doc.Crs = opt.SourceCrs.Clone();
        bool swapAxes = CbAxisOrder.SelectedIndex == 1;

        string ext = opt.Format switch { ExportFormat.KMZ => ".kmz", ExportFormat.GPX => ".gpx", _ => ".kml" };
        string filter = opt.Format switch
        {
            ExportFormat.KMZ => "Google Earth KMZ (*.kmz)|*.kmz",
            ExportFormat.GPX => "GPS Exchange GPX (*.gpx)|*.gpx",
            _ => "Google Earth KML (*.kml)|*.kml"
        };

        try
        {
            var generated = new List<string>();

            if (ChkBatch.IsChecked == true)
            {
                var ofd = new OpenFileDialog { Title = "Chọn nhiều tệp DWG / DXF cần chuyển", Filter = "Tệp bản vẽ CAD (*.dwg;*.dxf)|*.dwg;*.dxf|DWG (*.dwg)|*.dwg|DXF (*.dxf)|*.dxf", Multiselect = true };
                if (ofd.ShowDialog(this) != true || ofd.FileNames.Length == 0) return;

                foreach (var file in ofd.FileNames)
                {
                    var d = CadFileService.Load(file);
                    if (swapAxes) SwapDocAxes(d);
                    string outPath = Path.ChangeExtension(file, ext);
                    generated.AddRange(KmlService.Export(d, outPath, opt));
                }
            }
            else
            {
                if (_doc.Entities.Count == 0)
                {
                    MessageBox.Show(this, "Bản vẽ hiện tại chưa có đối tượng nào để xuất.", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                var sfd = new SaveFileDialog
                {
                    Title = "Lưu tệp kết quả",
                    Filter = filter,
                    FileName = Path.GetFileNameWithoutExtension(_doc.Name) + ext
                };
                if (sfd.ShowDialog(this) != true) return;

                var targetDoc = _doc;
                if (swapAxes)
                {
                    targetDoc = new CadDocument { Name = _doc.Name };
                    foreach (var l in _doc.Layers) targetDoc.Layers.Add(l.Clone());
                    foreach (var ent in _doc.Entities)
                    {
                        var c = ent.Clone();
                        c.Transform(p => new Point(p.Y, p.X), 1, 0);
                        targetDoc.Entities.Add(c);
                    }
                }
                generated.AddRange(KmlService.Export(targetDoc, sfd.FileName, opt));
            }

            MessageBox.Show(this, $"Đã xuất thành công {generated.Count} tệp:\n" + string.Join("\n", generated),
                "Hoàn tất", MessageBoxButton.OK, MessageBoxImage.Information);

            OpenResult(generated.FirstOrDefault());

            if (ChkCloseAfter.IsChecked == true) { DialogResult = true; Close(); }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Lỗi khi tính chuyển:\n" + ex.Message, "Lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    static void SwapDocAxes(CadDocument doc)
    {
        foreach (var e in doc.Entities) e.Transform(p => new Point(p.Y, p.X), 1, 0);
    }

    void OpenResult(string firstFile)
    {
        if (string.IsNullOrEmpty(firstFile)) return;
        try
        {
            switch (CbOpenWith.SelectedIndex)
            {
                case 0: // Mở thư mục chứa tệp
                    Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{firstFile}\"") { UseShellExecute = true });
                    break;
                case 1: // Mở trực tiếp bằng ứng dụng mặc định (Google Earth Pro)
                    Process.Start(new ProcessStartInfo(firstFile) { UseShellExecute = true });
                    break;
                case 2: // Trình duyệt Web
                    string url = CbWebMap.SelectedIndex switch
                    {
                        1 => "https://www.google.com/maps",
                        2 => "https://www.openstreetmap.org",
                        _ => "https://earth.google.com/web/"
                    };
                    Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                    break;
            }
        }
        catch { }
    }
}
