using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AnCad.Geo;
using AnCad.Model;
using AnCad.Services;
using Microsoft.Win32;

namespace AnCad.Dialogs;

public partial class ConvertPointsDialog : Window
{
    readonly CadDocument _doc;
    readonly ObservableCollection<PointRow> _rows = new();
    bool _ready;
    public bool PlottedToDrawing { get; private set; }

    public ConvertPointsDialog(CadDocument doc)
    {
        InitializeComponent();
        _doc = doc;

        foreach (var p in Provinces.All) { CbSrcProv.Items.Add(p); CbDstProv.Items.Add(p); }
        var cur = Provinces.All.FirstOrDefault(p => p.Name == doc.Crs.ProvinceName) ?? Provinces.Find("Quảng Bình") ?? Provinces.All[0];
        CbSrcProv.SelectedItem = cur;
        CbDstProv.SelectedItem = Provinces.Find("Hà Nội") ?? Provinces.All[0];
        TbSrcDeg.Text = cur.Deg.ToString(); TbSrcMin.Text = cur.Min.ToString("00");

        // Dữ liệu mẫu để người dùng thử ngay
        _rows.Add(new PointRow { Name = "M1", SrcX = 1935000.000, SrcY = 560000.000, SrcZ = 0 });
        _rows.Add(new PointRow { Name = "M2", SrcX = 1935120.500, SrcY = 560250.250, SrcZ = 0 });
        GridPoints.ItemsSource = _rows;

        _ready = true;
        SyncControls(CbSrcSys, CbSrcZone, CbSrcProv, TbSrcDeg, TbSrcMin);
        SyncControls(CbDstSys, CbDstZone, CbDstProv, TbDstDeg, TbDstMin);
        ConvertAll();
    }

    void SyncControls(ComboBox cbSys, ComboBox cbZone, ComboBox cbProv, TextBox tbDeg, TextBox tbMin)
    {
        if (!_ready) return;
        bool isLatLon = cbSys.SelectedIndex == 2;
        cbZone.IsEnabled = !isLatLon;
        cbProv.IsEnabled = cbSys.SelectedIndex == 0;
        tbDeg.IsEnabled = !isLatLon;
        tbMin.IsEnabled = !isLatLon;
        if (cbSys.SelectedIndex == 0 && cbProv.SelectedItem is Province p)
        {
            if (cbZone.SelectedIndex == 1) { tbDeg.Text = ((int)Geodesy.Zone6Cm(p.CentralMeridian)).ToString(); tbMin.Text = "00"; }
            else { tbDeg.Text = p.Deg.ToString(); tbMin.Text = p.Min.ToString("00"); }
        }
    }

    void OnSrcChanged(object sender, SelectionChangedEventArgs e) => SyncControls(CbSrcSys, CbSrcZone, CbSrcProv, TbSrcDeg, TbSrcMin);
    void OnDstChanged(object sender, SelectionChangedEventArgs e) => SyncControls(CbDstSys, CbDstZone, CbDstProv, TbDstDeg, TbDstMin);

    static CrsDef BuildCrs(ComboBox cbSys, ComboBox cbZone, ComboBox cbProv, TextBox tbDeg, TextBox tbMin)
    {
        if (cbSys.SelectedIndex == 2) return CrsDef.LatLon();
        int deg = int.TryParse(tbDeg.Text.Trim(), out var d) ? d : 105;
        int min = int.TryParse(tbMin.Text.Trim(), out var m) ? m : 0;
        double cm = deg + min / 60.0;
        double k0 = cbZone.SelectedIndex == 1 ? 0.9996 : 0.9999;
        string prov = (cbProv.SelectedItem as Province)?.Name ?? "";
        return cbSys.SelectedIndex == 1 ? CrsDef.Utm(cm) : CrsDef.Vn2000(cm, k0, prov);
    }

    void ConvertAll()
    {
        var src = BuildCrs(CbSrcSys, CbSrcZone, CbSrcProv, TbSrcDeg, TbSrcMin);
        var dst = BuildCrs(CbDstSys, CbDstZone, CbDstProv, TbDstDeg, TbDstMin);

        foreach (var r in _rows)
        {
            // Quy ước trắc địa VN: X là Bắc (Northing / Lat), Y là Đông (Easting / Lon)
            double srcE = r.SrcY, srcN = r.SrcX;
            var (lat, lon) = Geodesy.ToWgs84(src, srcE, srcN);
            var (dstE, dstN) = Geodesy.Convert(src, dst, srcE, srcN);
            r.DstX = dstN;
            r.DstY = dstE;
            r.DstLatDms = Geodesy.FormatDMS(lat);
            r.DstLonDms = Geodesy.FormatDMS(lon);
        }
        GridPoints.Items.Refresh();
        TbStatus.Text = $"Đã tính chuyển {_rows.Count} điểm: {src}  →  {dst}";
    }

    void OnConvert(object sender, RoutedEventArgs e) => ConvertAll();

    void OnAddRow(object sender, RoutedEventArgs e)
    {
        _rows.Add(new PointRow { Name = $"P{_rows.Count + 1}" });
    }

    void OnDeleteRow(object sender, RoutedEventArgs e)
    {
        var sel = GridPoints.SelectedItems.OfType<PointRow>().ToList();
        foreach (var r in sel) _rows.Remove(r);
    }

    void OnImportFile(object sender, RoutedEventArgs e)
    {
        var ofd = new OpenFileDialog
        {
            Title = "Chọn tệp tọa độ Excel / CSV / TXT",
            Filter = "Tệp tọa độ (*.xlsx;*.csv;*.txt)|*.xlsx;*.csv;*.txt|Excel (*.xlsx)|*.xlsx|CSV/TXT (*.csv;*.txt)|*.csv;*.txt"
        };
        if (ofd.ShowDialog(this) != true) return;
        try
        {
            var list = ExcelService.LoadPoints(ofd.FileName);
            _rows.Clear();
            foreach (var r in list) _rows.Add(r);
            ConvertAll();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Không đọc được tệp:\n" + ex.Message, "Lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    void OnExportFile(object sender, RoutedEventArgs e)
    {
        ConvertAll();
        var sfd = new SaveFileDialog
        {
            Title = "Xuất bảng tọa độ",
            Filter = "Excel (*.xlsx)|*.xlsx|CSV (*.csv)|*.csv",
            FileName = "ToaDo_ChuyenDoi.xlsx"
        };
        if (sfd.ShowDialog(this) != true) return;
        try
        {
            var src = BuildCrs(CbSrcSys, CbSrcZone, CbSrcProv, TbSrcDeg, TbSrcMin);
            var dst = BuildCrs(CbDstSys, CbDstZone, CbDstProv, TbDstDeg, TbDstMin);
            ExcelService.SavePoints(sfd.FileName, _rows, src.ToString(), dst.ToString());
            MessageBox.Show(this, "Đã xuất tệp thành công:\n" + sfd.FileName, "Hoàn tất", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Lỗi khi xuất tệp:\n" + ex.Message, "Lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    void OnPlotToDrawing(object sender, RoutedEventArgs e)
    {
        ConvertAll();
        var dst = BuildCrs(CbDstSys, CbDstZone, CbDstProv, TbDstDeg, TbDstMin);
        var src = BuildCrs(CbSrcSys, CbSrcZone, CbSrcProv, TbSrcDeg, TbSrcMin);
        bool useDst = !dst.IsGeographic;
        var plotCrs = useDst ? dst : src;
        if (plotCrs.IsGeographic)
        {
            MessageBox.Show(this, "Vui lòng chọn hệ nguồn hoặc hệ đích là hệ phẳng (VN2000 / UTM) để vẽ lên bản vẽ.", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (_rows.Count == 0) return;

        _doc.BeginChange();
        var layer = _doc.EnsureLayer("DIEM_TOA_DO", Color.FromRgb(0xFF, 0xD2, 0x3F));
        double h = Math.Max(1.5, _doc.TextHeight);
        var pts = new List<Point>();
        foreach (var r in _rows)
        {
            // Trên CAD: X-CAD = Đông (Y trắc địa), Y-CAD = Bắc (X trắc địa)
            var p = useDst ? new Point(r.DstY, r.DstX) : new Point(r.SrcY, r.SrcX);
            pts.Add(p);
            _doc.Entities.Add(new PointEnt(p) { Layer = layer.Name });
            _doc.Entities.Add(new CircleEnt(p, h * 0.4) { Layer = layer.Name });
            if (!string.IsNullOrWhiteSpace(r.Name))
                _doc.Entities.Add(new TextEnt(new Point(p.X + h * 0.6, p.Y + h * 0.2), r.Name, h) { Layer = layer.Name });
        }
        _doc.Crs = plotCrs.Clone();
        _doc.EndChange();
        PlottedToDrawing = true;
        MessageBox.Show(this, $"Đã vẽ {_rows.Count} điểm lên lớp DIEM_TOA_DO (hệ {plotCrs}).", "Hoàn tất", MessageBoxButton.OK, MessageBoxImage.Information);
    }
}
