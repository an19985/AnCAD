using System.Windows;
using System.Windows.Media;
using AnCad.Services;

namespace AnCad.Dialogs;

public partial class OnlineUpdateDialog : Window
{
    readonly bool _isStandard;
    readonly Action _openLocalZip;
    readonly bool _autoRestart;
    DriveUpdateManifest _latest;
    CancellationTokenSource _cts;

    public OnlineUpdateDialog(bool isStandardNoMcp, Action openLocalZip, DriveUpdateManifest preloaded = null, bool autoDownload = false, bool autoRestart = false)
    {
        InitializeComponent();
        _isStandard = isStandardNoMcp;
        _openLocalZip = openLocalZip;
        _autoRestart = autoRestart;

        TbEditionHeader.Text = isStandardNoMcp
            ? $"AnCAD Standard (Không MCP) — Phiên bản hiện tại: {DriveUpdaterService.CurrentVersion}"
            : $"AnCAD AI & MCP — Phiên bản hiện tại: {DriveUpdaterService.CurrentVersion}";
        TbEditionNote.Text = isStandardNoMcp
            ? "Bản Standard (Không MCP): tự động kiểm tra & tải bản sạch không có MCP từ GitHub."
            : "Bản AI & MCP: tự động kiểm tra & tải bản đầy đủ từ GitHub.";

        TbManifestSource.Text = DriveUpdaterService.LoadSavedSource(isStandardNoMcp);
        Closed += (_, _) => _cts?.Cancel();

        if (preloaded != null)
        {
            _latest = preloaded;
            TbCheckResult.Foreground = new SolidColorBrush(Color.FromRgb(0x5B, 0xD6, 0x7D));
            TbCheckResult.Text = autoDownload
                ? $"Đang tự động cập nhật lên phiên bản mới: v{_latest.Version} (Ngày {_latest.ReleaseDate})..."
                : $"Có bản cập nhật mới: v{_latest.Version} (Ngày {_latest.ReleaseDate})!";
            TbNotes.Text = $"Phiên bản mới: v{_latest.Version}\nNgày phát hành: {_latest.ReleaseDate}\n\n{_latest.Notes}";
            BtnDownloadInstall.IsEnabled = true;
            if (autoDownload)
                Loaded += (_, _) => OnDownloadInstall(null, null);
        }
    }

    async void OnCheckUpdate(object sender, RoutedEventArgs e)
    {
        string src = TbManifestSource.Text.Trim();
        DriveUpdaterService.SaveSource(src);

        BtnCheck.IsEnabled = false;
        BtnDownloadInstall.IsEnabled = false;
        TbCheckResult.Foreground = new SolidColorBrush(Color.FromRgb(0xF0, 0xC6, 0x5A));
        TbCheckResult.Text = "Đang kết nối GitHub / Google Drive để kiểm tra phiên bản mới...";

        try
        {
            _cts?.Cancel();
            _cts = new CancellationTokenSource();
            _latest = await DriveUpdaterService.FetchManifestAsync(src, _isStandard, _cts.Token);

            bool newer = DriveUpdaterService.IsUpdateAvailable(_latest, _isStandard);
            if (newer)
            {
                TbCheckResult.Foreground = new SolidColorBrush(Color.FromRgb(0x5B, 0xD6, 0x7D));
                TbCheckResult.Text = $"Có bản cập nhật mới: v{_latest.Version} (Ngày {_latest.ReleaseDate})!";
            }
            else
            {
                TbCheckResult.Foreground = new SolidColorBrush(Color.FromRgb(0x6C, 0xA4, 0xFF));
                TbCheckResult.Text = $"Bạn đang dùng phiên bản mới nhất (v{_latest.Version}). Bạn vẫn có thể tải lại để cài đặt mới.";
            }

            TbNotes.Text =
                $"Phiên bản mới nhất: v{_latest.Version}\n" +
                $"Ngày phát hành: {_latest.ReleaseDate}\n" +
                $"Gói: {(_latest.HasMcp ? "AI & MCP" : "Standard (Không MCP)")}\n" +
                $"Định dạng: {_latest.FileType.ToUpperInvariant()}\n\n" +
                $"Nội dung cập nhật:\n{_latest.Notes}";

            BtnDownloadInstall.IsEnabled = true;
        }
        catch (Exception ex)
        {
            TbCheckResult.Foreground = new SolidColorBrush(Color.FromRgb(0xF0, 0x6B, 0x6B));
            TbCheckResult.Text = "Không kiểm tra được bản cập nhật trực tuyến.";
            TbNotes.Text = ex.Message;
        }
        finally
        {
            BtnCheck.IsEnabled = true;
        }
    }

    async void OnDownloadInstall(object sender, RoutedEventArgs e)
    {
        if (_latest == null) return;
        BtnCheck.IsEnabled = false;
        BtnDownloadInstall.IsEnabled = false;
        PbDownload.Value = 0;
        TbProgress.Text = "Đang tải bản cập nhật mới từ máy chủ...";

        var prog = new Progress<(long Downloaded, long Total)>(p =>
        {
            double mb = p.Downloaded / (1024.0 * 1024.0);
            if (p.Total > 0)
            {
                double totalMb = p.Total / (1024.0 * 1024.0);
                double pct = Math.Clamp(100.0 * p.Downloaded / p.Total, 0, 100);
                PbDownload.IsIndeterminate = false;
                PbDownload.Value = pct;
                TbProgress.Text = $"Đang tải: {mb:0.1} / {totalMb:0.1} MB ({pct:0}%)";
            }
            else
            {
                PbDownload.IsIndeterminate = true;
                TbProgress.Text = $"Đang tải: {mb:0.1} MB...";
            }
        });

        try
        {
            _cts?.Cancel();
            _cts = new CancellationTokenSource();
            var res = await DriveUpdaterService.DownloadAndInstallAsync(_latest, _isStandard, prog, _cts.Token);
            PbDownload.IsIndeterminate = false;
            PbDownload.Value = res.Success ? 100 : 0;
            TbProgress.Text = res.Success ? "Tải hoàn tất! Đang tự động khởi động lại sang phiên bản mới..." : "Cập nhật không thành công.";

            if (res.Success && res.RequiresRestart && _autoRestart)
            {
                await Task.Delay(600);
                Application.Current.Shutdown();
                return;
            }

            MessageBox.Show(this, res.Message, res.Success ? "Cập nhật thành công" : "Thông báo",
                MessageBoxButton.OK, res.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);

            if (res.Success && res.RequiresRestart)
            {
                Application.Current.Shutdown();
            }
        }
        catch (OperationCanceledException)
        {
            PbDownload.IsIndeterminate = false;
            TbProgress.Text = "Đã hủy tải bản cập nhật.";
        }
        catch (Exception ex)
        {
            PbDownload.IsIndeterminate = false;
            TbProgress.Text = "Lỗi khi tải bản cập nhật.";
            MessageBox.Show(this, "Lỗi tải cập nhật:\n" + ex.Message, "Lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            BtnCheck.IsEnabled = true;
            BtnDownloadInstall.IsEnabled = true;
        }
    }

    void OnFallbackZip(object sender, RoutedEventArgs e)
    {
        Close();
        _openLocalZip?.Invoke();
    }
}
