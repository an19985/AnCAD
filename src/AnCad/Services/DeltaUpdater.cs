using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AnCad.Services;

public sealed class DeltaFileEntry
{
    public string Path { get; set; } = "";
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
    public string Pack { get; set; } = "";
}

public sealed class DeltaPackEntry
{
    public string Name { get; set; } = "";
    public long Size { get; set; }
    public string Sha256 { get; set; } = "";
}

public sealed class DeltaManifest
{
    public string Version { get; set; } = "";
    public string Edition { get; set; } = "";
    public bool HasMcp { get; set; }
    public string MainExe { get; set; } = "";
    public List<DeltaPackEntry> Packs { get; set; } = new();
    public List<DeltaFileEntry> Files { get; set; } = new();
}

/// <summary>
/// Cập nhật theo từng tệp nhỏ (delta): so sánh SHA-256 từng tệp cục bộ với manifest trên GitHub,
/// chỉ tải gói chứa các tệp bị thay đổi (thường chỉ vài MB: AnCad_*.dll), phần runtime nặng giữ nguyên.
/// </summary>
public static class DeltaUpdater
{
    static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = true }) { Timeout = TimeSpan.FromMinutes(20) };
    static readonly JsonSerializerOptions Opt = new() { PropertyNameCaseInsensitive = true };

    static DeltaUpdater() => Http.DefaultRequestHeaders.UserAgent.ParseAdd("AnCAD-Updater/1.3.9");

    public static string MainDllName(bool isStandard) => isStandard ? "AnCad_Standard.dll" : "AnCad_AI_MCP.dll";

    /// <summary>true nếu đang chạy bản 1 tệp .exe cũ (chưa có các tệp .dll bên cạnh).</summary>
    public static bool IsLegacyLayout(bool isStandard) =>
        !File.Exists(Path.Combine(AppContext.BaseDirectory, MainDllName(isStandard)));

    static string Sha(string file)
    {
        using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16);
        return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
    }

    static bool IsMcpPath(string p) => p.Contains("mcp", StringComparison.OrdinalIgnoreCase);

    public static async Task<UpdateApplyResult> InstallAsync(string filesUrl, bool isStandard,
        IProgress<(long Downloaded, long Total)> progress, CancellationToken ct)
    {
        string json = await Http.GetStringAsync(filesUrl, ct);
        var mf = JsonSerializer.Deserialize<DeltaManifest>(json, Opt) ?? throw new InvalidOperationException("Manifest tệp không hợp lệ.");
        if (isStandard && mf.HasMcp)
            return new UpdateApplyResult { Success = false, Message = "Manifest thuộc bản AI & MCP, bị từ chối trên bản Standard." };

        string baseUrl = filesUrl.Substring(0, filesUrl.LastIndexOf('/') + 1);
        string appDir = AppContext.BaseDirectory;
        string running = Environment.ProcessPath ?? "";
        bool runningIsExe = running.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(running);

        var files = mf.Files.Where(f => !(isStandard && IsMcpPath(f.Path))).ToList();

        // 1) So sánh nhanh: kích thước, rồi hash (song song)
        var changed = new System.Collections.Concurrent.ConcurrentBag<DeltaFileEntry>();
        await Task.Run(() => Parallel.ForEach(files, f =>
        {
            string rel = f.Path.Replace('/', Path.DirectorySeparatorChar);
            string local = Path.Combine(appDir, rel);
            if (string.Equals(f.Path, mf.MainExe, StringComparison.OrdinalIgnoreCase) && runningIsExe &&
                !string.Equals(Path.GetFileName(running), mf.MainExe, StringComparison.OrdinalIgnoreCase))
                local = running;
            try
            {
                var fi = new FileInfo(local);
                if (!fi.Exists || fi.Length != f.Size || !string.Equals(Sha(local), f.Sha256, StringComparison.OrdinalIgnoreCase))
                    changed.Add(f);
            }
            catch { changed.Add(f); }
        }), ct);

        if (changed.IsEmpty)
            return new UpdateApplyResult { Success = true, RequiresRestart = false, Message = "Các tệp đã là bản mới nhất." };

        // 2) Tải đúng các gói chứa tệp thay đổi
        string stage = Path.Combine(appDir, "Updates", "_pending");
        string dlDir = Path.Combine(appDir, "Updates", "_download");
        try
        {
            Directory.CreateDirectory(dlDir);
            File.WriteAllText(Path.Combine(dlDir, ".probe"), "x"); File.Delete(Path.Combine(dlDir, ".probe"));
        }
        catch
        {
            string tmp = Path.Combine(Path.GetTempPath(), "AnCadUpdate");
            stage = Path.Combine(tmp, "_pending"); dlDir = Path.Combine(tmp, "_download");
            Directory.CreateDirectory(dlDir);
        }
        if (Directory.Exists(stage)) { try { Directory.Delete(stage, true); } catch { } }
        Directory.CreateDirectory(stage);

        var needPacks = changed.Select(c => c.Pack).Distinct().ToList();
        long total = mf.Packs.Where(p => needPacks.Contains(p.Name)).Sum(p => p.Size);
        long done = 0;
        foreach (var pn in needPacks)
        {
            var pack = mf.Packs.FirstOrDefault(p => p.Name == pn) ?? throw new InvalidOperationException("Thiếu gói " + pn);
            string zipPath = Path.Combine(dlDir, pack.Name);
            long before = done;
            using (var resp = await Http.GetAsync(baseUrl + pack.Name, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                resp.EnsureSuccessStatusCode();
                await using var s = await resp.Content.ReadAsStreamAsync(ct);
                await using var fs = File.Create(zipPath);
                var buf = new byte[81920]; int n;
                while ((n = await s.ReadAsync(buf, ct)) > 0)
                {
                    await fs.WriteAsync(buf.AsMemory(0, n), ct);
                    done += n;
                    progress?.Report((done, Math.Max(total, done)));
                }
            }
            if (!string.IsNullOrEmpty(pack.Sha256) && !string.Equals(Sha(zipPath), pack.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Gói " + pack.Name + " tải về bị lỗi (sai SHA-256). Hãy thử lại.");

            var want = changed.Where(c => c.Pack == pn).ToDictionary(c => c.Path.Replace('\\', '/'), StringComparer.OrdinalIgnoreCase);
            using var zip = ZipFile.OpenRead(zipPath);
            foreach (var e in zip.Entries)
            {
                string key = e.FullName.Replace('\\', '/');
                if (!want.TryGetValue(key, out var fe)) continue;
                string dest = Path.GetFullPath(Path.Combine(stage, key.Replace('/', Path.DirectorySeparatorChar)));
                if (!dest.StartsWith(Path.GetFullPath(stage), StringComparison.OrdinalIgnoreCase)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                e.ExtractToFile(dest, true);
                if (!string.Equals(Sha(dest), fe.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Tệp " + key + " sai SHA-256 sau khi giải nén.");
            }
            zip.Dispose();
            try { File.Delete(zipPath); } catch { }
        }

        // 3) Áp dụng: tệp đang bị khoá → đổi tên *.old rồi chép tệp mới vào
        var order = changed.OrderBy(c => string.Equals(c.Path, mf.MainExe, StringComparison.OrdinalIgnoreCase) ? 1 : 0).ToList();
        int count = 0;
        try
        {
            foreach (var f in order)
            {
                string src = Path.Combine(stage, f.Path.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(src)) continue;
                string dest = Path.Combine(appDir, f.Path.Replace('/', Path.DirectorySeparatorChar));
                if (string.Equals(f.Path, mf.MainExe, StringComparison.OrdinalIgnoreCase) && runningIsExe) dest = running;
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                CopyReplacing(src, dest);
                count++;
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException || ex is IOException)
        {
            return ElevatedApply(stage, appDir, running, mf.MainExe, ex);
        }

        try { Directory.Delete(stage, true); } catch { }
        string exe = runningIsExe ? running : Path.Combine(appDir, mf.MainExe);
        UpdaterService.ScheduleRestart(exe);
        return new UpdateApplyResult
        {
            Success = true, RequiresRestart = true, UpdatedFilesCount = count,
            Message = $"Đã cập nhật {count} tệp (chỉ tải phần thay đổi, ~{total / 1048576.0:0.0} MB). Phần mềm sẽ tự khởi động lại."
        };
    }

    static void CopyReplacing(string src, string dest)
    {
        if (File.Exists(dest))
        {
            try { File.Copy(src, dest, true); return; }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            string old = dest + ".old";
            try { if (File.Exists(old)) File.Delete(old); }
            catch { old = dest + "." + DateTime.Now.ToString("HHmmssfff") + ".old"; }
            File.Move(dest, old);
            try { File.Copy(src, dest, true); }
            catch { try { File.Move(old, dest); } catch { } throw; }
        }
        else File.Copy(src, dest, true);
    }

    static UpdateApplyResult ElevatedApply(string stage, string appDir, string running, string mainExe, Exception ex)
    {
        try
        {
            string dir = Path.Combine(Path.GetTempPath(), "AnCadUpdate");
            string staged = Path.Combine(dir, "pending");
            if (Directory.Exists(staged)) Directory.Delete(staged, true);
            Directory.CreateDirectory(dir);
            if (!string.Equals(Path.GetFullPath(stage), Path.GetFullPath(staged), StringComparison.OrdinalIgnoreCase))
                CopyDir(stage, staged);
            string exe = !string.IsNullOrEmpty(running) ? running : Path.Combine(appDir, mainExe);
            string script = Path.Combine(dir, "apply_update.cmd");
            int pid = Environment.ProcessId;
            string a = appDir.TrimEnd('\\', '/');
            File.WriteAllText(script,
                "@echo off\r\nchcp 65001 >nul\r\n:wait\r\n" +
                $"tasklist /FI \"PID eq {pid}\" 2>nul | find \"{pid}\" >nul && (ping -n 2 127.0.0.1 >nul & goto wait)\r\n" +
                $"robocopy \"{staged}\" \"{a}\" /E /R:30 /W:1 /NFL /NDL /NJH /NJS >nul\r\n" +
                $"start \"\" \"{exe}\"\r\ndel \"%~f0\"\r\n", new UTF8Encoding(false));
            Process.Start(new ProcessStartInfo("cmd.exe", $"/c \"{script}\"")
            { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = dir });
            return new UpdateApplyResult { Success = true, RequiresRestart = true,
                Message = "Đã tải bản mới. Phần mềm sẽ đóng, cài đặt (cần quyền quản trị) và tự mở lại." };
        }
        catch (Exception ex2)
        {
            return new UpdateApplyResult { Success = false,
                Message = "Không thể ghi đè tệp chương trình (" + ex.Message + " / " + ex2.Message + ").\nHãy đặt AnCAD ở thư mục có quyền ghi (vd. Desktop, D:\\AnCAD)." };
        }
    }

    static void CopyDir(string s, string d)
    {
        foreach (var f in Directory.EnumerateFiles(s, "*", SearchOption.AllDirectories))
        {
            string t = Path.Combine(d, Path.GetRelativePath(s, f));
            Directory.CreateDirectory(Path.GetDirectoryName(t)!);
            File.Copy(f, t, true);
        }
    }
}
