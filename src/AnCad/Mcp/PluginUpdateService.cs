using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace AnCad.Mcp;

public sealed class CustomToolStep
{
    public string Action { get; set; } = "";
    public Dictionary<string, JsonElement> Params { get; set; } = new();
}

public sealed class CustomToolDef
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Author { get; set; } = "AI";
    public string CreatedAt { get; set; } = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
    public List<CustomToolStep> Steps { get; set; } = new();
    public string FilePath { get; set; } = "";
}

/// <summary>
/// Quản lý các công cụ mở rộng (Plugins\*.ancad-tool.json) và đóng gói bản cập nhật .zip
/// tách biệt rõ 2 phiên bản: Standard (KHÔNG MCP) và AI_MCP (CÓ MCP).
/// </summary>
public static class PluginUpdateService
{
    public static string PluginsDir => Path.Combine(AppContext.BaseDirectory, "Plugins");
    public static string UpdatesDir => Path.Combine(AppContext.BaseDirectory, "Updates");

    static readonly JsonSerializerOptions JsonOpt = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public static List<CustomToolDef> LoadTools()
    {
        var list = new List<CustomToolDef>();
        try
        {
            if (!Directory.Exists(PluginsDir)) Directory.CreateDirectory(PluginsDir);
            foreach (var file in Directory.GetFiles(PluginsDir, "*.ancad-tool.json"))
            {
                try
                {
                    var def = JsonSerializer.Deserialize<CustomToolDef>(File.ReadAllText(file, Encoding.UTF8), JsonOpt);
                    if (def != null && !string.IsNullOrWhiteSpace(def.Name))
                    {
                        def.FilePath = file;
                        list.Add(def);
                    }
                }
                catch { }
            }
        }
        catch { }
        return list;
    }

    public static string SaveTool(CustomToolDef tool)
    {
        if (!Directory.Exists(PluginsDir)) Directory.CreateDirectory(PluginsDir);
        string safe = new string((tool.Name ?? "tool").Where(ch => char.IsLetterOrDigit(ch) || ch == '_' || ch == '-').ToArray());
        if (string.IsNullOrEmpty(safe)) safe = "ai_tool_" + DateTime.Now.ToString("HHmmss");
        string path = Path.Combine(PluginsDir, safe + ".ancad-tool.json");
        tool.CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm");
        File.WriteAllText(path, JsonSerializer.Serialize(tool, JsonOpt), Encoding.UTF8);
        return path;
    }

    /// <summary>
    /// Đóng gói bản cập nhật .zip cho bản Standard (không MCP) hoặc bản AI_MCP (có MCP).
    /// targetEdition: "standard" (mặc định — hoàn toàn không có MCP) hoặc "ai_mcp".
    /// </summary>
    public static string CreateUpdateZip(string outputPath = null, string changelog = null, string targetEdition = "standard")
    {
        bool includeMcp = string.Equals(targetEdition, "ai_mcp", StringComparison.OrdinalIgnoreCase)
                       || string.Equals(targetEdition, "mcp", StringComparison.OrdinalIgnoreCase);
        string tag = includeMcp ? "AI_MCP" : "Standard_NoMCP";

        if (string.IsNullOrWhiteSpace(outputPath))
        {
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            string baseDir = Directory.Exists(desktop) ? desktop : UpdatesDir;
            if (!Directory.Exists(baseDir)) Directory.CreateDirectory(baseDir);
            outputPath = Path.Combine(baseDir, $"AnCAD_{tag}_Update_{DateTime.Now:yyyyMMdd_HHmmss}.zip");
        }
        else
        {
            string dir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir)) Directory.CreateDirectory(dir);
        }

        if (File.Exists(outputPath)) File.Delete(outputPath);

        string appDir = AppContext.BaseDirectory;
        using var zip = ZipFile.Open(outputPath, ZipArchiveMode.Create);

        void TryAddFile(string srcPath, string entryName)
        {
            if (File.Exists(srcPath))
                zip.CreateEntryFromFile(srcPath, entryName, CompressionLevel.Optimal);
        }

        void TryAddFolder(string folderPath, string prefix)
        {
            if (!Directory.Exists(folderPath)) return;
            foreach (var f in Directory.GetFiles(folderPath, "*", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(folderPath, f).Replace('\\', '/');
                if (!includeMcp && rel.Contains("mcp", StringComparison.OrdinalIgnoreCase)) continue;
                zip.CreateEntryFromFile(f, $"{prefix}/{rel}", CompressionLevel.Optimal);
            }
        }

        if (includeMcp)
        {
            TryAddFile(Path.Combine(appDir, "AnCad_AI_MCP.exe"), "AnCad_AI_MCP.exe");
            TryAddFile(Path.Combine(appDir, "AnCadMcp.exe"), "AnCadMcp.exe");
        }
        else
        {
            // Bản Standard: tuyệt đối không đóng gói AnCad_AI_MCP.exe hay AnCadMcp.exe
            TryAddFile(Path.Combine(appDir, "AnCad_Standard.exe"), "AnCad_Standard.exe");
        }

        TryAddFolder(PluginsDir, "Plugins");
        TryAddFolder(Services.VnFontHelper.LocalFontsDir, "Fonts");

        var tools = LoadTools();
        var manifest = new
        {
            product = includeMcp ? "AnCAD (AI & MCP Edition)" : "AnCAD (Standard Edition - No MCP)",
            edition = includeMcp ? "ai_mcp" : "standard",
            hasMcp = includeMcp,
            version = "1.3.0",
            packagedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"),
            pluginsCount = tools.Count,
            plugins = tools.Select(t => new { t.Name, t.Description, t.Author, t.CreatedAt }).ToArray()
        };
        var mfEntry = zip.CreateEntry("manifest.json", CompressionLevel.Optimal);
        using (var sw = new StreamWriter(mfEntry.Open(), Encoding.UTF8))
            sw.Write(JsonSerializer.Serialize(manifest, JsonOpt));

        var logEntry = zip.CreateEntry("CHANGELOG.md", CompressionLevel.Optimal);
        using (var sw = new StreamWriter(logEntry.Open(), Encoding.UTF8))
        {
            sw.WriteLine($"# Gói cập nhật AnCAD {(includeMcp ? "(AI & MCP)" : "(Standard - Không MCP)")} — {DateTime.Now:dd/MM/yyyy HH:mm}");
            sw.WriteLine();
            sw.WriteLine(string.IsNullOrWhiteSpace(changelog)
                ? (includeMcp
                    ? "- Bao gồm AnCad_AI_MCP.exe, AnCadMcp.exe, Plugins và Fonts."
                    : "- Gói cập nhật sạch cho bản Standard (KHÔNG chứa MCP): gồm Plugins chức năng mới, Fonts và AnCad_Standard.exe (nếu có).")
                : changelog);
            if (tools.Count > 0)
            {
                sw.WriteLine();
                sw.WriteLine("## Công cụ bổ sung (Plugins):");
                foreach (var t in tools) sw.WriteLine($"- **{t.Name}**: {t.Description} ({t.Author}, {t.CreatedAt})");
            }
        }

        return outputPath;
    }
}
