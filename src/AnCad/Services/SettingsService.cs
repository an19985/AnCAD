using System.IO;
using System.Text;

namespace AnCad.Services;

/// <summary>Lưu danh sách tệp mở gần đây (Recent.txt) và cấu hình cơ bản (ancad.ini).</summary>
public static class SettingsService
{
    static string RecentPath => Path.Combine(AppContext.BaseDirectory, "Recent.txt");
    static string IniPath => Path.Combine(AppContext.BaseDirectory, "ancad.ini");

    public static List<string> LoadRecent()
    {
        try
        {
            if (!File.Exists(RecentPath)) return new();
            return File.ReadAllLines(RecentPath, Encoding.UTF8)
                .Select(l => l.Trim())
                .Where(l => !string.IsNullOrEmpty(l) && File.Exists(l))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(10)
                .ToList();
        }
        catch { return new(); }
    }

    public static void AddRecent(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return;
        try
        {
            var list = LoadRecent();
            list.RemoveAll(x => string.Equals(x, filePath, StringComparison.OrdinalIgnoreCase));
            list.Insert(0, filePath);
            if (list.Count > 10) list = list.Take(10).ToList();
            File.WriteAllLines(RecentPath, list, Encoding.UTF8);
        }
        catch { }
    }

    public static void SaveLastProvince(string province, double k0)
    {
        try
        {
            File.WriteAllText(IniPath, $"Province={province}\nK0={k0.ToString(System.Globalization.CultureInfo.InvariantCulture)}\n", Encoding.UTF8);
        }
        catch { }
    }

    public static (string Province, double K0) LoadLastProvince()
    {
        string prov = "Quảng Bình";
        double k0 = 0.9999;
        try
        {
            if (!File.Exists(IniPath)) return (prov, k0);
            foreach (var line in File.ReadAllLines(IniPath, Encoding.UTF8))
            {
                if (line.StartsWith("Province=")) prov = line["Province=".Length..].Trim();
                else if (line.StartsWith("K0=") && double.TryParse(line["K0=".Length..].Trim(),
                    System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v)) k0 = v;
            }
        }
        catch { }
        return (prov, k0);
    }
}
