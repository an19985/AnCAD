using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using AnCad.Licensing;
using Microsoft.Win32;

namespace AnCad.Dialogs;

public partial class LicenseDialog : Window
{
    public LicenseInfo CurrentInfo { get; private set; }

    public LicenseDialog()
    {
        InitializeComponent();
        RefreshStatus();
    }

    void RefreshStatus()
    {
        CurrentInfo = LicenseEngine.CheckCurrentLicense();
        TbMachineId.Text = CurrentInfo.MachineId;
        TbStatus.Text = CurrentInfo.Message;
        TbStatus.Foreground = CurrentInfo.Status switch
        {
            LicenseStatus.Valid => new SolidColorBrush(Color.FromRgb(0x5B, 0xD6, 0x7D)),
            LicenseStatus.Trial => new SolidColorBrush(Color.FromRgb(0xF0, 0xC6, 0x5A)),
            _ => new SolidColorBrush(Color.FromRgb(0xF0, 0x6B, 0x6B))
        };

        if (CurrentInfo.Status == LicenseStatus.Valid)
        {
            if (CurrentInfo.ExpiryDate.HasValue)
            {
                int daysLeft = Math.Max(0, (int)(CurrentInfo.ExpiryDate.Value.Date - DateTime.Today).TotalDays);
                TbExpiryDetail.Text = $"Thời hạn sử dụng: đến ngày {CurrentInfo.ExpiryDate.Value:dd/MM/yyyy} (còn {daysLeft} ngày).";
            }
            else
            {
                TbExpiryDetail.Text = "Thời hạn sử dụng: BẢN QUYỀN VĨNH VIỄN (không cần gia hạn).";
            }
        }
        else if (CurrentInfo.Status == LicenseStatus.Trial)
        {
            TbExpiryDetail.Text = $"Chế độ dùng thử còn {CurrentInfo.TrialDaysLeft} ngày. Nhập Key đăng ký để mở khóa có thời hạn hoặc vĩnh viễn.";
        }
        else
        {
            TbExpiryDetail.Text = "Vui lòng nhập Key đăng ký hoặc Key gia hạn mới để tiếp tục sử dụng đầy đủ tính năng.";
        }

        if (!string.IsNullOrEmpty(CurrentInfo.RawKey)) TbLicenseKey.Text = CurrentInfo.RawKey;
    }

    void OnCopyMachineId(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText(TbMachineId.Text);
        MessageBox.Show(this, $"Đã sao chép Mã câu hỏi / Mã máy:\n{TbMachineId.Text}", "Đã sao chép", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    void OnLoadFile(object sender, RoutedEventArgs e)
    {
        var ofd = new OpenFileDialog
        {
            Title = "Chọn tệp bản quyền AnCAD",
            Filter = "Tệp bản quyền (*.lic;*.txt)|*.lic;*.txt|Tất cả (*.*)|*.*"
        };
        if (ofd.ShowDialog(this) == true)
            TbLicenseKey.Text = File.ReadAllText(ofd.FileName, Encoding.UTF8).Trim();
    }

    void OnActivate(object sender, RoutedEventArgs e)
    {
        string key = TbLicenseKey.Text.Trim();
        if (string.IsNullOrEmpty(key))
        {
            MessageBox.Show(this, "Vui lòng dán khóa đăng ký (License Key) trước khi kích hoạt.", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var res = LicenseEngine.Activate(key);
        if (res.Status == LicenseStatus.Valid)
        {
            RefreshStatus();
            string termInfo;
            if (res.ExpiryDate.HasValue)
            {
                int daysLeft = Math.Max(0, (int)(res.ExpiryDate.Value.Date - DateTime.Today).TotalDays);
                termInfo = $"• Thời hạn sử dụng: Đến ngày {res.ExpiryDate.Value:dd/MM/yyyy} (còn {daysLeft} ngày)\n" +
                           $"• Cách gia hạn: Khi sắp hết hạn, mở lại mục \"Đăng ký bản quyền\", gửi Mã câu hỏi ({res.MachineId}) để nhận Key gia hạn mới rồi dán vào ô kích hoạt hoặc nạp tệp ancad.lic mới.";
            }
            else
            {
                termInfo = "• Thời hạn sử dụng: BẢN QUYỀN VĨNH VIỄN (không giới hạn thời gian, không cần gia hạn).";
            }

            MessageBox.Show(this,
                $"Đăng ký bản quyền thành công!\n\n" +
                $"• Khách hàng: {res.CustomerName}\n" +
                $"• Gói bản quyền: {res.Plan}\n" +
                $"{termInfo}",
                "Kích hoạt thành công", MessageBoxButton.OK, MessageBoxImage.Information);
            DialogResult = true;
            Close();
        }
        else
        {
            MessageBox.Show(this, "Kích hoạt thất bại:\n" + res.Message, "Khóa không hợp lệ", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
