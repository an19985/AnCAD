using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace AnCad.Services;

public sealed class UpdateApplyResult
{
    public bool Success { get; init; }
    public bool RequiresRestart { get; init; }
    public int UpdatedFilesCount { get; init; }
    public int SkippedMcpFilesCount { get; init; }
    public string Message { get; init; } = "";
}

/// <summary>
/// Áp dụng gói cập nhật (.zip) cho AnCAD.
/// Trên bản Standard (không MCP), bộ cập nhật tự động lọc bỏ mọi thành phần MCP
/// để đảm bảo sau khi cập nhật phần mềm vẫn hoàn toàn không có MCP.
/// </summary>
public static class UpdaterService
{
    public static UpdateApplyResult ApplyUpdateZip(string zipPath, bool isStandardNoMcpEdition)
    {
        if (string.IsNullOrWhiteSpace(zipPath) || !File.Exists(zipPath))
            return new UpdateApplyResult { Success = false, Message = "Không tìm thấy tệp cập nhật .zip." };

        string appDir = AppContext.BaseDirectory;
        string pendingDir = Path.Combine(appDir, "Updates", "_pending");
        if (Directory.Exists(pendingDir)) Directory.Delete(pendingDir, true);
        Directory.CreateDirectory(pendingDir);

        int updated = 0;
        int skippedMcp = 0;
        string pendingExePath = null;
        string currentExeName = isStandardNoMcpEdition ? "AnCad_Standard.exe" : "AnCad_AI_MCP.exe";

        using (var zip = ZipFile.OpenRead(zipPath))
        {
            foreach (var entry in zip.Entries)
            {
                if (string.IsNullOrEmpty(entry.Name)) continue; // folder entry
                string norm = entry.FullName.Replace('\\', '/').TrimStart('/');
                string lower = norm.ToLowerInvariant();

                // Bảo vệ tuyệt đối bản Standard: không bao giờ giải nén bất kỳ thành phần MCP nào
                if (isStandardNoMcpEdition && (lower.Contains("mcp") || lower.EndsWith("ancad_ai_mcp.exe")))
                {
                    skippedMcp++;
                    continue;
                }

                // Tệp thực thi chính -> đưa vào hàng đợi thay thế khi thoát
                if (string.Equals(norm, currentExeName, StringComparison.OrdinalIgnoreCase))
                {
                    pendingExePath = Path.Combine(pendingDir, currentExeName);
                    entry.ExtractToFile(pendingExePath, true);
                    updated++;
                    continue;
                }

                // Bỏ qua .exe của phiên bản khác
                if (lower.EndsWith(".exe") && !string.Equals(norm, "AnCadMcp.exe", StringComparison.OrdinalIgnoreCase))
                    continue;

                // Giải nén Plugins/, Fonts/, AnCadMcp.exe (chỉ bản MCP), CHANGELOG.md, manifest.json
                if (lower.StartsWith("plugins/") || lower.StartsWith("fonts/") ||
                    (!isStandardNoMcpEdition && string.Equals(norm, "AnCadMcp.exe", StringComparison.OrdinalIgnoreCase)))
                {
                    string dest = Path.Combine(appDir, norm.Replace('/', Path.DirectorySeparatorChar));
                    string destDir = Path.GetDirectoryName(dest);
                    if (!string.IsNullOrEmpty(destDir) && !Directory.Exists(destDir)) Directory.CreateDirectory(destDir);
                    entry.ExtractToFile(dest, true);
                    updated++;
                }
            }
        }

        VnFontHelper.ReloadLocalFonts();

        if (pendingExePath != null)
        {
            var ex = InstallExe(pendingExePath, currentExeName);
            if (!ex.Success) return ex;
            return new UpdateApplyResult
            {
                Success = true,
                RequiresRestart = true,
                UpdatedFilesCount = updated,
                SkippedMcpFilesCount = skippedMcp,
                Message = $"Đã cập nhật {updated} tệp (đã lọc bỏ {skippedMcp} thành phần MCP). Phần mềm sẽ tự khởi động lại sang phiên bản mới."
            };
        }

        if (updated == 0)
        {
            return new UpdateApplyResult
            {
                Success = false,
                SkippedMcpFilesCount = skippedMcp,
                Message = isStandardNoMcpEdition
                    ? "Gói cập nhật này không chứa bản cập nhật hoặc plugin tương thích cho bản Standard (không MCP)."
                    : "Gói cập nhật không chứa tệp mới nào."
            };
        }

        return new UpdateApplyResult
        {
            Success = true,
            RequiresRestart = false,
            UpdatedFilesCount = updated,
            SkippedMcpFilesCount = skippedMcp,
            Message = $"Đã cập nhật thành công {updated} tệp (Plugins / Fonts)" +
                      (skippedMcp > 0 ? $" và tự động bỏ qua {skippedMcp} thành phần MCP." : ".")
        };
    }

    static string _restartExe;
    static bool _exitHooked;

    /// <summary>
    /// Thay thế tệp .exe đang chạy bằng bản mới NGAY LẬP TỨC (không cần script nền):
    /// Windows cho phép đổi tên tệp .exe đang chạy → đổi thành *.old, chép bản mới vào đúng tên cũ,
    /// rồi khởi động bản mới khi ứng dụng thoát. Nếu thư mục không có quyền ghi (vd. Program Files)
    /// thì chạy script có quyền quản trị (UAC) để chép đè sau khi tiến trình cũ thoát hẳn.
    /// </summary>
    public static UpdateApplyResult InstallExe(string newExePath, string fallbackExeName)
    {
        string appDir = AppContext.BaseDirectory;
        string runningExe = Environment.ProcessPath;
        string targetExe = (!string.IsNullOrEmpty(runningExe) && runningExe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            ? runningExe
            : Path.Combine(appDir, fallbackExeName);
        string oldExe = targetExe + ".old";

        try
        {
            try { if (File.Exists(oldExe)) File.Delete(oldExe); }
            catch { oldExe = targetExe + "." + DateTime.Now.ToString("yyyyMMddHHmmss") + ".old"; }

            bool moved = false;
            if (File.Exists(targetExe)) { File.Move(targetExe, oldExe); moved = true; }
            try
            {
                File.Copy(newExePath, targetExe, true);
            }
            catch
            {
                if (moved) { try { File.Move(oldExe, targetExe); } catch { } }
                throw;
            }
            try { File.Delete(newExePath); } catch { }
            ScheduleRestart(targetExe);
            return new UpdateApplyResult { Success = true, RequiresRestart = true, UpdatedFilesCount = 1,
                Message = $"Đã cài bản mới vào {Path.GetFileName(targetExe)}. Phần mềm sẽ tự khởi động lại." };
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException)
        {
            // Fallback: script chạy với quyền quản trị, chờ tiến trình cũ thoát rồi chép đè.
            try
            {
                string scriptDir = Path.Combine(Path.GetTempPath(), "AnCadUpdate");
                Directory.CreateDirectory(scriptDir);
                string staged = Path.Combine(scriptDir, Path.GetFileName(targetExe));
                File.Copy(newExePath, staged, true);
                string scriptPath = Path.Combine(scriptDir, "apply_update.cmd");
                int pid = Environment.ProcessId;
                string script =
                    "@echo off\r\n" +
                    "chcp 65001 >nul\r\n" +
                    ":wait\r\n" +
                    $"tasklist /FI \"PID eq {pid}\" 2>nul | find \"{pid}\" >nul && (ping -n 2 127.0.0.1 >nul & goto wait)\r\n" +
                    "set n=0\r\n" +
                    ":retry\r\n" +
                    $"copy /y \"{staged}\" \"{targetExe}\" >nul 2>&1 && goto done\r\n" +
                    "set /a n+=1\r\n" +
                    "if %n% GEQ 30 goto done\r\n" +
                    "ping -n 2 127.0.0.1 >nul\r\n" +
                    "goto retry\r\n" +
                    ":done\r\n" +
                    $"start \"\" \"{targetExe}\"\r\n" +
                    "del \"%~f0\"\r\n";
                File.WriteAllText(scriptPath, script, new UTF8Encoding(false));
                Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{scriptPath}\"")
                {
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden,
                    WorkingDirectory = scriptDir
                });
                return new UpdateApplyResult { Success = true, RequiresRestart = true, UpdatedFilesCount = 1,
                    Message = "Đã tải bản mới. Phần mềm sẽ đóng, cài đặt (cần quyền quản trị) và tự mở lại." };
            }
            catch (Exception ex2)
            {
                return new UpdateApplyResult { Success = false,
                    Message = "Không thể ghi đè tệp chương trình (" + ex.Message + " / " + ex2.Message +
                              ").\nHãy chạy AnCAD bằng quyền Administrator hoặc đặt phần mềm ở thư mục có quyền ghi (vd. Desktop, D:\\AnCAD)." };
            }
        }
    }

    /// <summary>Khởi động bản mới ngay khi ứng dụng hiện tại thoát.</summary>
    internal static void ScheduleRestart(string exe)
    {
        _restartExe = exe;
        if (_exitHooked) return;
        _exitHooked = true;
        void Launch()
        {
            var p = _restartExe; _restartExe = null;
            if (string.IsNullOrEmpty(p) || !File.Exists(p)) return;
            try
            {
                Process.Start(new ProcessStartInfo(p) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(p) ?? "" });
            }
            catch { }
        }
        var app = System.Windows.Application.Current;
        if (app != null) app.Exit += (_, _) => Launch();
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Launch();
    }

    /// <summary>Dọn các tệp *.old còn sót lại sau khi cập nhật (chạy nền khi khởi động).</summary>
    public static void CleanupOldFilesInBackground()
    {
        Task.Run(async () =>
        {
            await Task.Delay(3000);
            string dir = AppContext.BaseDirectory;
            for (int attempt = 0; attempt < 10; attempt++)
            {
                bool left = false;
                try
                {
                    foreach (var f in Directory.EnumerateFiles(dir, "*.old", SearchOption.AllDirectories))
                    {
                        try { File.Delete(f); } catch { left = true; }
                    }
                    foreach (var sub in new[] { "_download", "_pending" })
                    {
                        string dl = Path.Combine(dir, "Updates", sub);
                        if (Directory.Exists(dl)) { try { Directory.Delete(dl, true); } catch { } }
                    }
                }
                catch { }
                if (!left) break;
                await Task.Delay(3000);
            }
        });
    }

    public static string ReadZipSummary(string zipPath)
    {
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            var mf = zip.GetEntry("manifest.json");
            if (mf == null) return "Gói cập nhật AnCAD (.zip)";
            using var sr = new StreamReader(mf.Open(), Encoding.UTF8);
            using var jd = JsonDocument.Parse(sr.ReadToEnd());
            var r = jd.RootElement;
            string ver = r.TryGetProperty("version", out var vp) ? vp.GetString() : "";
            string ed = r.TryGetProperty("edition", out var ep) ? ep.GetString() : "";
            string at = r.TryGetProperty("packagedAt", out var ap) ? ap.GetString() : "";
            return $"Phiên bản: {ver} | Gói: {ed} | Đóng gói: {at}";
        }
        catch { return "Gói cập nhật AnCAD (.zip)"; }
    }
}
