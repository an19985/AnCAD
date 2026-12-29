using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using AnCad.Licensing;
using Microsoft.Win32;

namespace AnCadKeyGen;

public sealed class IssuedRecord
{
    public string IssuedAt { get; set; } = "";
    public string MachineId { get; set; } = "";
    public string Customer { get; set; } = "";
    public string Plan { get; set; } = "";
    public string Expiry { get; set; } = "";
    public string Key { get; set; } = "";
}

public partial class MainWindow : Window
{
    readonly ObservableCollection<IssuedRecord> _history = new();
    static string HistoryPath => Path.Combine(AppContext.BaseDirectory, "issued_keys.csv");

    public MainWindow()
    {
        InitializeComponent();
        TbMachineId.Text = LicenseEngine.GetMachineId();
        DpExpiry.SelectedDate = DateTime.Today.AddYears(1);
        DpBaseDate.SelectedDate = DateTime.Today;
        DpExpiry.SelectedDateChanged += (_, _) => UpdatePreview();
        DpBaseDate.SelectedDateChanged += (_, _) => UpdatePreview();
        GridHistory.ItemsSource = _history;
        LoadHistory();
        UpdatePreview();
    }

    void OnUseThisMachine(object sender, RoutedEventArgs e)
    {
        TbMachineId.Text = LicenseEngine.GetMachineId();
    }

    void OnDurationChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DpExpiry == null) return;
        DpExpiry.IsEnabled = CbDuration.SelectedIndex == 5;
        UpdatePreview();
    }

    void OnExtendToggle(object sender, RoutedEventArgs e)
    {
        if (DpBaseDate == null) return;
        DpBaseDate.IsEnabled = ChkExtendFrom.IsChecked == true;
        UpdatePreview();
    }

    DateTime? ComputeExpiry()
    {
        DateTime baseDate = (ChkExtendFrom.IsChecked == true && DpBaseDate.SelectedDate.HasValue)
            ? DpBaseDate.SelectedDate.Value.Date
            : DateTime.Today;

        return CbDuration.SelectedIndex switch
        {
            1 => baseDate.AddDays(30),
            2 => baseDate.AddDays(90),
            3 => baseDate.AddMonths(6),
            4 => baseDate.AddYears(1),
            5 => DpExpiry.SelectedDate?.Date ?? DateTime.Today.AddYears(1),
            _ => null
        };
    }

    void UpdatePreview()
    {
        if (TbPreviewExpiry == null) return;
        var exp = ComputeExpiry();
        TbPreviewExpiry.Text = exp.HasValue
            ? $"Hạn mới: {exp.Value:dd/MM/yyyy}"
            : "Hạn dùng: Vĩnh viễn";
    }

    void OnGenerate(object sender, RoutedEventArgs e)
    {
        string machineId = LicenseEngine.NormalizeMachineId(TbMachineId.Text);
        if (string.IsNullOrWhiteSpace(machineId) || !machineId.StartsWith("ANCAD-"))
        {
            MessageBox.Show(this, "Mã câu hỏi / Mã máy phải có định dạng ANCAD-XXXX-XXXX-XXXX.", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        string customer = TbCustomer.Text.Trim();
        string plan = (CbPlan.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "PRO";
        DateTime? expiry = ComputeExpiry();

        string key = LicenseEngine.GenerateKey(machineId, customer, plan, expiry);
        TbResultKey.Text = key;

        var rec = new IssuedRecord
        {
            IssuedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
            MachineId = machineId,
            Customer = string.IsNullOrEmpty(customer) ? "Khách hàng AnCAD" : customer,
            Plan = plan,
            Expiry = expiry.HasValue ? expiry.Value.ToString("dd/MM/yyyy") : "Vĩnh viễn",
            Key = key
        };
        _history.Insert(0, rec);
        AppendHistory(rec);
    }

    void OnCopyKey(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(TbResultKey.Text)) return;
        Clipboard.SetText(TbResultKey.Text);
        MessageBox.Show(this, "Đã sao chép khóa bản quyền vào Clipboard.", "Đã sao chép", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    void OnSaveLic(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(TbResultKey.Text))
        {
            MessageBox.Show(this, "Vui lòng tạo khóa trước khi xuất tệp.", "Thông báo", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var sfd = new SaveFileDialog
        {
            Title = "Xuất tệp bản quyền AnCAD",
            Filter = "AnCAD License (*.lic)|*.lic",
            FileName = "ancad.lic"
        };
        if (sfd.ShowDialog(this) == true)
        {
            File.WriteAllText(sfd.FileName, TbResultKey.Text.Trim(), Encoding.UTF8);
            MessageBox.Show(this, $"Đã lưu tệp bản quyền:\n{sfd.FileName}\n\nKhách hàng chỉ cần nạp tệp này trong hộp thoại Đăng ký / Gia hạn của AnCAD.",
                "Hoàn tất", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    void OnVerifyKey(object sender, RoutedEventArgs e)
    {
        string key = TbResultKey.Text.Trim();
        string machine = LicenseEngine.NormalizeMachineId(TbMachineId.Text);
        var info = LicenseEngine.ValidateKey(key, machine);
        MessageBox.Show(this, $"Kết quả kiểm tra:\nTrạng thái: {info.Status}\n{info.Message}",
            "Kiểm tra khóa", MessageBoxButton.OK, info.Status == LicenseStatus.Valid ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    void LoadHistory()
    {
        try
        {
            if (!File.Exists(HistoryPath)) return;
            foreach (var line in File.ReadAllLines(HistoryPath, Encoding.UTF8).Skip(1).Reverse())
            {
                var p = line.Split(',');
                if (p.Length >= 6)
                    _history.Add(new IssuedRecord { IssuedAt = p[0], MachineId = p[1], Customer = p[2], Plan = p[3], Expiry = p[4], Key = p[5] });
            }
        }
        catch { }
    }

    static void AppendHistory(IssuedRecord r)
    {
        try
        {
            bool exists = File.Exists(HistoryPath);
            using var sw = new StreamWriter(HistoryPath, append: true, new UTF8Encoding(true));
            if (!exists) sw.WriteLine("IssuedAt,MachineId,Customer,Plan,Expiry,Key");
            sw.WriteLine($"{r.IssuedAt},{r.MachineId},{r.Customer.Replace(",", " ")},{r.Plan},{r.Expiry},{r.Key}");
        }
        catch { }
    }
}
