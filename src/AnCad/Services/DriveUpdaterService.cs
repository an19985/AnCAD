using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AnCad.Services;

public sealed class DriveUpdateManifest
{
    public string Edition { get; set; } = "standard";
    public bool HasMcp { get; set; }
    public string Version { get; set; } = "";
    public string ReleaseDate { get; set; } = "";
    public string FileId { get; set; } = "";
    public string DownloadUrl { get; set; } = "";
    /// <summary>"zip" hoặc "exe"</summary>
    public string FileType { get; set; } = "exe";
    public string Notes { get; set; } = "";
    /// <summary>Đường dẫn files_*.json (cập nhật từng tệp nhỏ). Rỗng nếu chỉ có exe/zip.</summary>
    public string FilesUrl { get; set; } = "";
}

/// <summary>
/// Kiểm tra và tải bản cập nhật AnCAD tự động qua GitHub Releases (mặc định: an19985/AnCAD)
/// hoặc qua Google Drive (manifest JSON).
/// Bản Standard (Không MCP) chỉ tải AnCad_Standard.exe / gói Standard không MCP và tự lọc bỏ mọi tệp MCP.
/// </summary>
public static class DriveUpdaterService
{
    public const string CurrentVersion = "1.3.9";

    // Kho lưu trữ GitHub Releases mặc định
    public const string DefaultGitHubRepo = "an19985/AnCAD";
    public const string DefaultGitHubLatestUrl = "https://api.github.com/repos/an19985/AnCAD/releases/latest";

    // Dự phòng Google Drive Manifest ID
    public const string DefaultStandardManifestId = "1BZWLXQ81yT8uSoI_zPqTZ81_-XwIiVZh";
    public const string DefaultAiMcpManifestId = "10vCKVWJHtR9AzyMNPiYtbWno7J6yCChj";

    static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = true })
    {
        Timeout = TimeSpan.FromMinutes(15)
    };

    static readonly JsonSerializerOptions JsonOpt = new() { PropertyNameCaseInsensitive = true };

    static DriveUpdaterService()
    {
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("AnCAD-Updater/1.3.9");
        Http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    public static string DefaultSource(bool isStandardNoMcp) => DefaultGitHubRepo;

    /// <summary>Chuyển Google Drive File ID hoặc link chia sẻ Google Drive thành link tải trực tiếp.</summary>
    public static string ToDirectDownloadUrl(string fileIdOrUrl)
    {
        string s = (fileIdOrUrl ?? "").Trim();
        if (string.IsNullOrEmpty(s)) return "";

        var m1 = Regex.Match(s, @"/file/d/([a-zA-Z0-9_-]{15,})");
        if (m1.Success)
            return $"https://drive.usercontent.google.com/download?id={m1.Groups[1].Value}&export=download&confirm=t";

        var m2 = Regex.Match(s, @"[?&]id=([a-zA-Z0-9_-]{15,})");
        if (m2.Success)
            return $"https://drive.usercontent.google.com/download?id={m2.Groups[1].Value}&export=download&confirm=t";

        if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || s.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return s;

        return $"https://drive.usercontent.google.com/download?id={s}&export=download&confirm=t";
    }

    static bool TryParseGitHubRepo(string input, out string apiUrl)
    {
        apiUrl = null;
        string s = (input ?? "").Trim();
        if (s.StartsWith("https://api.github.com/repos/", StringComparison.OrdinalIgnoreCase))
        {
            apiUrl = s;
            return true;
        }
        var mUrl = Regex.Match(s, @"github\.com/([A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+)", RegexOptions.IgnoreCase);
        if (mUrl.Success)
        {
            string repo = mUrl.Groups[1].Value.TrimEnd('/').Replace(".git", "");
            apiUrl = $"https://api.github.com/repos/{repo}/releases/latest";
            return true;
        }
        if (Regex.IsMatch(s, @"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$"))
        {
            apiUrl = $"https://api.github.com/repos/{s}/releases/latest";
            return true;
        }
        return false;
    }

    /// <summary>Có bản mới, hoặc đang chạy bản 1 tệp .exe cũ cần chuyển sang bố cục nhiều tệp nhỏ.</summary>
    public static bool IsUpdateAvailable(DriveUpdateManifest mf, bool isStandard) =>
        IsNewerVersion(mf.Version) || (!string.IsNullOrEmpty(mf.FilesUrl) && DeltaUpdater.IsLegacyLayout(isStandard));

    public static bool IsNewerVersion(string remoteVersion, string currentVersion = CurrentVersion)
    {
        string rv = (remoteVersion ?? "").Trim().TrimStart('v', 'V');
        string cv = (currentVersion ?? "").Trim().TrimStart('v', 'V');
        if (Version.TryParse(rv, out var r) && Version.TryParse(cv, out var c))
            return r > c;
        return !string.Equals(rv, cv, StringComparison.OrdinalIgnoreCase);
    }

    public static async Task<DriveUpdateManifest> FetchManifestAsync(string source, bool isStandardNoMcp, CancellationToken ct = default)
    {
        string s = string.IsNullOrWhiteSpace(source) ? DefaultGitHubRepo : source.Trim();

        // 1. Nguồn GitHub Releases (mặc định)
        if (TryParseGitHubRepo(s, out string ghApiUrl))
        {
            return await FetchFromGitHubAsync(ghApiUrl, isStandardNoMcp, ct);
        }

        // 2. Nguồn Google Drive / JSON manifest trực tiếp
        string url = ToDirectDownloadUrl(s);
        using var resp = await Http.GetAsync(url, ct);
        resp.EnsureSuccessStatusCode();
        string text = await resp.Content.ReadAsStringAsync(ct);

        if (text.TrimStart().StartsWith("<", StringComparison.Ordinal))
            throw new InvalidOperationException(
                "Google Drive trả về trang HTML thay vì JSON.\n" +
                "Hãy bật chia sẻ 'Bất kỳ ai có đường liên kết (Người xem)' cho tệp manifest hoặc chuyển sang nguồn GitHub Releases (an19985/AnCAD).");

        var mf = JsonSerializer.Deserialize<DriveUpdateManifest>(text, JsonOpt)
                 ?? throw new InvalidOperationException("Nội dung tệp manifest JSON không hợp lệ.");

        if (isStandardNoMcp && (mf.HasMcp || string.Equals(mf.Edition, "ai_mcp", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException(
                "Manifest này thuộc bản AI & MCP. Bản Standard (Không MCP) chỉ chấp nhận gói cập nhật không có MCP!");

        return mf;
    }

    static async Task<DriveUpdateManifest> FetchFromGitHubAsync(string apiUrl, bool isStandardNoMcp, CancellationToken ct)
    {
        using var resp = await Http.GetAsync(apiUrl, ct);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound)
            throw new InvalidOperationException("Kho GitHub chưa có bản phát hành (Release) nào.");
        resp.EnsureSuccessStatusCode();

        string json = await resp.Content.ReadAsStringAsync(ct);
        using var jd = JsonDocument.Parse(json);
        var root = jd.RootElement;

        string tag = root.TryGetProperty("tag_name", out var tp) ? (tp.GetString() ?? "").TrimStart('v', 'V') : "";
        string notes = root.TryGetProperty("body", out var bp) ? (bp.GetString() ?? "") : "";
        string pubDate = root.TryGetProperty("published_at", out var dp) && DateTime.TryParse(dp.GetString(), out var dt)
            ? dt.ToLocalTime().ToString("dd/MM/yyyy")
            : DateTime.Today.ToString("dd/MM/yyyy");

        string downloadUrl = "";
        string fileType = "exe";
        string filesUrl = "";
        string filesName = isStandardNoMcp ? "files_standard.json" : "files_ai_mcp.json";
        if (root.TryGetProperty("assets", out var assets0) && assets0.ValueKind == JsonValueKind.Array)
            foreach (var a in assets0.EnumerateArray())
                if (string.Equals(a.TryGetProperty("name", out var n0) ? n0.GetString() : "", filesName, StringComparison.OrdinalIgnoreCase))
                    filesUrl = a.TryGetProperty("browser_download_url", out var u0) ? u0.GetString() ?? "" : "";

        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            // Ưu tiên đúng tệp của từng phiên bản (Standard tuyệt đối không lấy file MCP)
            string[] preferred = isStandardNoMcp
                ? new[] { "AnCad_Standard.exe", "AnCAD_Standard_NoMCP" }
                : new[] { "AnCad_AI_MCP.exe", "AnCAD_AI_MCP" };

            foreach (var pref in preferred)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    string name = a.TryGetProperty("name", out var np) ? np.GetString() ?? "" : "";
                    if (isStandardNoMcp && name.Contains("mcp", StringComparison.OrdinalIgnoreCase) && !name.Contains("nomcp", StringComparison.OrdinalIgnoreCase))
                        continue;
                    if (name.StartsWith(pref, StringComparison.OrdinalIgnoreCase))
                    {
                        downloadUrl = a.TryGetProperty("browser_download_url", out var up) ? up.GetString() ?? "" : "";
                        fileType = name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? "zip" : "exe";
                        break;
                    }
                }
                if (!string.IsNullOrEmpty(downloadUrl)) break;
            }
        }

        if (string.IsNullOrEmpty(downloadUrl) && string.IsNullOrEmpty(filesUrl))
            throw new InvalidOperationException(
                isStandardNoMcp
                    ? "Bản phát hành trên GitHub không chứa tệp AnCad_Standard.exe (không MCP)."
                    : "Bản phát hành trên GitHub không chứa tệp AnCad_AI_MCP.exe.");

        return new DriveUpdateManifest
        {
            Edition = isStandardNoMcp ? "standard" : "ai_mcp",
            HasMcp = !isStandardNoMcp,
            Version = tag,
            ReleaseDate = pubDate,
            DownloadUrl = downloadUrl,
            FilesUrl = filesUrl,
            FileType = fileType,
            Notes = string.IsNullOrWhiteSpace(notes) ? $"Bản phát hành v{tag} trên GitHub ({DefaultGitHubRepo})." : notes
        };
    }

    public static async Task<UpdateApplyResult> DownloadAndInstallAsync(
        DriveUpdateManifest mf,
        bool isStandardNoMcp,
        IProgress<(long Downloaded, long Total)> progress,
        CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(mf.FilesUrl))
        {
            try
            {
                var dr = await DeltaUpdater.InstallAsync(mf.FilesUrl, isStandardNoMcp, progress, ct);
                if (dr.Success || string.IsNullOrWhiteSpace(mf.DownloadUrl) || !DeltaUpdater.IsLegacyLayout(isStandardNoMcp))
                    return dr;
            }
            catch (Exception) when (!string.IsNullOrWhiteSpace(mf.DownloadUrl) && DeltaUpdater.IsLegacyLayout(isStandardNoMcp)) { }
        }

        string src = !string.IsNullOrWhiteSpace(mf.DownloadUrl) ? mf.DownloadUrl : mf.FileId;
        string url = ToDirectDownloadUrl(src);
        if (string.IsNullOrEmpty(url))
            return new UpdateApplyResult { Success = false, Message = "Không tìm thấy đường dẫn tải bản cập nhật." };

        string appDir = AppContext.BaseDirectory;
        string dlDir = Path.Combine(appDir, "Updates", "_download");
        try
        {
            Directory.CreateDirectory(dlDir);
            string probe = Path.Combine(dlDir, ".probe");
            File.WriteAllText(probe, "x");
            File.Delete(probe);
        }
        catch
        {
            dlDir = Path.Combine(Path.GetTempPath(), "AnCadUpdate", "_download");
            Directory.CreateDirectory(dlDir);
        }

        bool isExe = string.Equals(mf.FileType, "exe", StringComparison.OrdinalIgnoreCase)
                     || url.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
        string currentExeName = isStandardNoMcp ? "AnCad_Standard.exe" : "AnCad_AI_MCP.exe";
        string localPath = Path.Combine(dlDir, isExe ? currentExeName : $"AnCAD_Update_{DateTime.Now:yyyyMMdd_HHmmss}.zip");

        using (var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            string mediaType = resp.Content.Headers.ContentType?.MediaType ?? "";
            if (mediaType.Contains("text/html", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Liên kết tải trả về trang HTML thay vì tệp nhị phân.");

            long total = resp.Content.Headers.ContentLength ?? -1;
            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            await using var fs = File.Create(localPath);
            byte[] buf = new byte[81920];
            long downloaded = 0;
            int read;
            while ((read = await stream.ReadAsync(buf, ct)) > 0)
            {
                await fs.WriteAsync(buf.AsMemory(0, read), ct);
                downloaded += read;
                progress?.Report((downloaded, total));
            }
        }

        byte[] header = new byte[2];
        using (var fsCheck = File.OpenRead(localPath)) _ = fsCheck.Read(header, 0, 2);
        if (header[0] == (byte)'P' && header[1] == (byte)'K')
        {
            return UpdaterService.ApplyUpdateZip(localPath, isStandardNoMcp);
        }
        if (header[0] == (byte)'M' && header[1] == (byte)'Z')
        {
            var r = UpdaterService.InstallExe(localPath, currentExeName);
            if (!r.Success) return r;
            return new UpdateApplyResult
            {
                Success = true,
                RequiresRestart = true,
                UpdatedFilesCount = 1,
                Message = $"Đã cài đặt AnCAD v{mf.Version}. Phần mềm sẽ tự khởi động lại sang phiên bản mới."
            };
        }

        return new UpdateApplyResult
        {
            Success = false,
            Message = "Tệp tải về không phải định dạng .zip hoặc .exe hợp lệ."
        };
    }

    static string ConfigPath => Path.Combine(AppContext.BaseDirectory, "update_source.txt");

    public static string LoadSavedSource(bool isStandardNoMcp)
    {
        try
        {
            if (File.Exists(ConfigPath))
            {
                string s = File.ReadAllText(ConfigPath, Encoding.UTF8).Trim();
                if (!string.IsNullOrEmpty(s)) return s;
            }
        }
        catch { }
        return DefaultSource(isStandardNoMcp);
    }

    public static void SaveSource(string source)
    {
        try { File.WriteAllText(ConfigPath, (source ?? "").Trim(), Encoding.UTF8); } catch { }
    }
}
