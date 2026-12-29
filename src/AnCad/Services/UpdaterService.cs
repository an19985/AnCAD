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
            string targetExe = Path.Combine(appDir, currentExeName);
            string scriptPath = Path.Combine(appDir, "Updates", "_apply_update.cmd");
            string script =
                "@echo off\r\n" +
                "timeout /t 2 /nobreak >nul\r\n" +
                $"copy /y \"{pendingExePath}\" \"{targetExe}\" >nul\r\n" +
                $"start \"\" \"{targetExe}\"\r\n" +
                "del \"%~f0\"\r\n";
            File.WriteAllText(scriptPath, script, Encoding.ASCII);

            Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{scriptPath}\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false
            });

            return new UpdateApplyResult
            {
                Success = true,
                RequiresRestart = true,
                UpdatedFilesCount = updated,
                SkippedMcpFilesCount = skippedMcp,
                Message = $"Đã chuẩn bị cập nhật {updated} tệp (đã lọc bỏ {skippedMcp} thành phần MCP). Phần mềm sẽ tự khởi động lại để hoàn tất."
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
