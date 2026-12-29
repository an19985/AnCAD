using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;

namespace AnCad.Services;

/// <summary>
/// Chuẩn hóa và ánh xạ toàn diện font chữ CAD (Unicode, TCVN3/.Vn, VNI, và các font SHX phổ biến của AutoCAD)
/// đồng thời tự động nạp font từ thư mục Fonts\ cạnh AnCad.exe.
/// </summary>
public static class VnFontHelper
{
    public static string LocalFontsDir => Path.Combine(AppContext.BaseDirectory, "Fonts");

    static readonly HashSet<string> InstalledFonts = new(
        Fonts.SystemFontFamilies.Select(f => f.Source),
        StringComparer.OrdinalIgnoreCase);

    static readonly Dictionary<string, FontFamily> CustomFamilies = new(StringComparer.OrdinalIgnoreCase);
    static readonly ConcurrentDictionary<string, Typeface> TypefaceCache = new(StringComparer.OrdinalIgnoreCase);

    // Ánh xạ các font SHX phổ biến của AutoCAD sang FontFamily + FontStyle gần nhất
    static readonly Dictionary<string, (string Family, bool Italic, bool Bold)> ShxMap = new(StringComparer.OrdinalIgnoreCase)
    {
        // SHX quốc tế phổ biến
        ["txt"] = ("Consolas", false, false),
        ["monotxt"] = ("Consolas", false, false),
        ["simplex"] = ("Arial", false, false),
        ["isocp"] = ("Segoe UI", false, false),
        ["isocp2"] = ("Segoe UI", false, false),
        ["isocp3"] = ("Segoe UI", false, false),
        ["isocpeur"] = ("Segoe UI", false, false),
        ["isoct"] = ("Segoe UI", true, false),
        ["romans"] = ("Times New Roman", false, false),
        ["romand"] = ("Times New Roman", false, true),
        ["romanc"] = ("Times New Roman", false, false),
        ["romant"] = ("Times New Roman", false, true),
        ["complex"] = ("Georgia", false, false),
        ["italic"] = ("Times New Roman", true, false),
        ["italicc"] = ("Times New Roman", true, false),
        ["italict"] = ("Times New Roman", true, true),
        ["scripts"] = ("Segoe Script", true, false),
        ["scriptc"] = ("Segoe Script", true, false),
        ["gothice"] = ("Georgia", false, true),
        ["gothicg"] = ("Georgia", false, true),
        ["gothici"] = ("Georgia", true, true),
        ["syastro"] = ("Segoe UI Symbol", false, false),
        ["symath"] = ("Cambria Math", false, false),
        ["hztxt"] = ("Microsoft YaHei", false, false),
        ["gbcbig"] = ("Microsoft YaHei", false, false),
        ["chineset"] = ("Microsoft YaHei", false, false),
        // SHX Việt Nam (TCVN3 / VNI / Unicode)
        ["vnsimli"] = ("Arial", false, false),
        ["vnsim"] = ("Arial", false, false),
        ["vnarial"] = ("Arial", false, false),
        ["vntxt"] = ("Consolas", false, false),
        ["vnromans"] = ("Times New Roman", false, false),
        ["vnromand"] = ("Times New Roman", false, true),
        ["vnitalic"] = ("Times New Roman", true, false),
        ["vnvni"] = ("Arial", false, false),
        ["vni_sim"] = ("Arial", false, false),
        ["vni_txt"] = ("Consolas", false, false),
        ["uvnsimli"] = ("Arial", false, false),
        ["uvnromans"] = ("Times New Roman", false, false),
        ["tcvn"] = ("Arial", false, false),
    };

    static VnFontHelper()
    {
        ReloadLocalFonts();
    }

    /// <summary>Nạp tự động các tệp .ttf / .otf trong thư mục Fonts\ cạnh AnCad.exe.</summary>
    public static int ReloadLocalFonts()
    {
        CustomFamilies.Clear();
        TypefaceCache.Clear();
        int loaded = 0;
        try
        {
            if (!Directory.Exists(LocalFontsDir)) Directory.CreateDirectory(LocalFontsDir);
            var uri = new Uri(LocalFontsDir + Path.DirectorySeparatorChar, UriKind.Absolute);
            foreach (var ff in Fonts.GetFontFamilies(uri))
            {
                string name = ff.Source.Contains('#') ? ff.Source.Split('#')[^1] : ff.Source;
                CustomFamilies[name] = ff;
                loaded++;
            }
        }
        catch { }
        return loaded;
    }

    // Bảng chuyển TCVN3 (ABC) -> Unicode
    static readonly Dictionary<char, char> Tcvn3Map = new()
    {
        ['µ'] = 'à', ['¸'] = 'á', ['¶'] = 'ả', ['·'] = 'ã', ['¹'] = 'ạ',
        ['¨'] = 'ă', ['»'] = 'ằ', ['¾'] = 'ắ', ['¼'] = 'ẳ', ['½'] = 'ẵ', ['Æ'] = 'ặ',
        ['©'] = 'â', ['Ç'] = 'ầ', ['Ê'] = 'ấ', ['È'] = 'ẩ', ['É'] = 'ẫ', ['Ë'] = 'ậ',
        ['®'] = 'đ',
        ['Ì'] = 'è', ['Ð'] = 'é', ['Î'] = 'ẻ', ['Ï'] = 'ẽ', ['Ñ'] = 'ẹ',
        ['ª'] = 'ê', ['Ò'] = 'ề', ['Õ'] = 'ế', ['Ó'] = 'ể', ['Ô'] = 'ễ', ['Ö'] = 'ệ',
        ['×'] = 'ì', ['Ý'] = 'í', ['Ø'] = 'ỉ', ['Ü'] = 'ĩ', ['Þ'] = 'ị',
        ['ß'] = 'ò', ['ã'] = 'ó', ['á'] = 'ỏ', ['â'] = 'õ', ['ä'] = 'ọ',
        ['«'] = 'ô', ['å'] = 'ồ', ['è'] = 'ố', ['æ'] = 'ổ', ['ç'] = 'ỗ', ['é'] = 'ộ',
        ['¬'] = 'ơ', ['ê'] = 'ờ', ['í'] = 'ớ', ['ë'] = 'ở', ['ì'] = 'ỡ', ['î'] = 'ợ',
        ['ï'] = 'ù', ['ó'] = 'ú', ['ñ'] = 'ủ', ['ò'] = 'ũ', ['ô'] = 'ụ',
        ['­'] = 'ư', ['õ'] = 'ừ', ['ø'] = 'ứ', ['ö'] = 'ử', ['÷'] = 'ữ', ['ù'] = 'ự',
        ['ú'] = 'ỳ', ['ý'] = 'ý', ['û'] = 'ỷ', ['ü'] = 'ỹ', ['þ'] = 'ỵ',
        ['¡'] = 'Ă', ['¢'] = 'Â', ['£'] = 'Ê', ['¤'] = 'Ô', ['¥'] = 'Ơ', ['¦'] = 'Ư', ['§'] = 'Đ'
    };

    static readonly (string Vni, string Uni)[] VniPairs =
    {
        ("aø","à"),("aù","á"),("aû","ả"),("aõ","ã"),("aï","ạ"),
        ("aè","ằ"),("aé","ắ"),("aú","ẳ"),("aü","ẵ"),("aë","ặ"),("aê","ă"),
        ("aà","ầ"),("aá","ấ"),("aå","ẩ"),("aã","ẫ"),("aä","ậ"),("aâ","â"),
        ("eø","è"),("eù","é"),("eû","ẻ"),("eõ","ẽ"),("eï","ẹ"),
        ("eà","ề"),("eá","ế"),("eå","ể"),("eã","ễ"),("eä","ệ"),("eâ","ê"),
        ("oø","ò"),("où","ó"),("oû","ỏ"),("oõ","õ"),("oï","ọ"),
        ("oà","ồ"),("oá","ố"),("oå","ổ"),("oã","ỗ"),("oä","ộ"),("oâ","ô"),
        ("ôø","ờ"),("ôù","ớ"),("ôû","ở"),("ôõ","ỡ"),("ôï","ợ"),
        ("uø","ù"),("uù","ú"),("uû","ủ"),("uõ","ũ"),("uï","ụ"),
        ("öø","ừ"),("öù","ứ"),("öû","ử"),("öõ","ữ"),("öï","ự"),
        ("yø","ỳ"),("yù","ý"),("yû","ỷ"),("yõ","ỹ"),("î","ỵ"),
        ("AØ","À"),("AÙ","Á"),("AÛ","Ả"),("AÕ","Ã"),("AÏ","Ạ"),
        ("AÈ","Ằ"),("AÉ","Ắ"),("AÚ","Ẳ"),("AÜ","Ẵ"),("AË","Ặ"),("AÊ","Ă"),
        ("AÀ","Ầ"),("AÁ","Ấ"),("AÅ","Ẩ"),("AÃ","Ẫ"),("AÄ","Ậ"),("AÂ","Â"),
        ("EØ","È"),("EÙ","É"),("EÛ","Ẻ"),("EÕ","Ẽ"),("EÏ","Ẹ"),
        ("EÀ","Ề"),("EÁ","Ế"),("EÅ","Ể"),("EÃ","Ễ"),("EÄ","Ệ"),("EÂ","Ê"),
        ("OØ","Ò"),("OÙ","Ó"),("OÛ","Ỏ"),("OÕ","Õ"),("OÏ","Ọ"),
        ("OÀ","Ồ"),("OÁ","Ố"),("OÅ","Ổ"),("OÃ","Ỗ"),("OÄ","Ộ"),("OÂ","Ô"),
        ("ÔØ","Ờ"),("ÔÙ","Ớ"),("ÔÛ","Ở"),("ÔÕ","Ỡ"),("ÔÏ","Ợ"),
        ("UØ","Ù"),("UÙ","Ú"),("UÛ","Ủ"),("UÕ","Ũ"),("UÏ","Ụ"),
        ("ÖØ","Ừ"),("ÖÙ","Ứ"),("ÖÛ","Ử"),("ÖÕ","Ữ"),("ÖÏ","Ự"),
        ("YØ","Ỳ"),("YÙ","Ý"),("YÛ","Ỷ"),("YÕ","Ỹ"),
        ("ì","ì"),("í","í"),("æ","ỉ"),("ó","ĩ"),("ò","ị"),
        ("Ì","Ì"),("Í","Í"),("Æ","Ỉ"),("Ó","Ĩ"),("Ò","Ị"),
        ("ñ","đ"),("Ñ","Đ"),("ö","ư"),("Ö","Ư")
    };

    public static bool IsTcvn3Font(string fontOrStyle)
    {
        if (string.IsNullOrWhiteSpace(fontOrStyle)) return false;
        string s = Path.GetFileNameWithoutExtension(fontOrStyle.Trim()).ToLowerInvariant();
        if (s.StartsWith("uvn")) return false; // UVN là Unicode
        return s.StartsWith(".vn") || (s.StartsWith("vn") && !s.StartsWith("vni"))
               || s.Contains("tcvn") || s.Contains("vnsim") || s.Contains("vnarial")
               || s.Contains("vntxt") || s.Contains("vnroman") || s.Contains("abc");
    }

    public static bool IsVniFont(string fontOrStyle)
    {
        if (string.IsNullOrWhiteSpace(fontOrStyle)) return false;
        string s = Path.GetFileNameWithoutExtension(fontOrStyle.Trim()).ToLowerInvariant();
        return s.StartsWith("vni") || s.Contains("vni-") || s.Contains("vni_") || s.Contains("vnvni");
    }

    public static string DecodeDisplayText(string raw, string fontName)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        string s = raw
            .Replace("%%d", "°", StringComparison.OrdinalIgnoreCase)
            .Replace("%%p", "±", StringComparison.OrdinalIgnoreCase)
            .Replace("%%c", "Ø", StringComparison.OrdinalIgnoreCase)
            .Replace("%%u", "", StringComparison.OrdinalIgnoreCase);

        if (IsTcvn3Font(fontName))
        {
            var sb = new StringBuilder(s.Length);
            foreach (char ch in s)
                sb.Append(Tcvn3Map.TryGetValue(ch, out char u) ? u : ch);
            return sb.ToString();
        }
        if (IsVniFont(fontName))
        {
            foreach (var (vni, uni) in VniPairs)
                if (s.Contains(vni)) s = s.Replace(vni, uni);
            return s;
        }
        return s;
    }

    public static Typeface ResolveTypeface(string cadFontName)
    {
        string key = string.IsNullOrWhiteSpace(cadFontName) ? "Arial" : cadFontName.Trim();
        return TypefaceCache.GetOrAdd(key, k =>
        {
            string stem = Path.GetFileNameWithoutExtension(k).Trim();
            bool italic = false, bold = false;

            if (ShxMap.TryGetValue(stem, out var mapped))
            {
                return new Typeface(new FontFamily(mapped.Family),
                    mapped.Italic ? FontStyles.Italic : FontStyles.Normal,
                    mapped.Bold ? FontWeights.SemiBold : FontWeights.Normal,
                    FontStretches.Normal);
            }

            // Kiểm tra font tùy chỉnh trong thư mục Fonts\ cạnh AnCad.exe
            if (CustomFamilies.TryGetValue(stem, out var customFf))
                return new Typeface(customFf, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

            string chosen = "Arial";
            if (IsTcvn3Font(k) || IsVniFont(k))
            {
                chosen = stem.Contains("time", StringComparison.OrdinalIgnoreCase) || stem.Contains("roman", StringComparison.OrdinalIgnoreCase)
                    ? "Times New Roman" : "Arial";
                italic = stem.Contains("ital", StringComparison.OrdinalIgnoreCase) || stem.EndsWith("I", StringComparison.Ordinal);
                bold = stem.Contains("bold", StringComparison.OrdinalIgnoreCase) || stem.EndsWith("H", StringComparison.Ordinal);
            }
            else if (k.EndsWith(".shx", StringComparison.OrdinalIgnoreCase))
            {
                if (stem.Contains("roman", StringComparison.OrdinalIgnoreCase) || stem.Contains("complex", StringComparison.OrdinalIgnoreCase)) chosen = "Times New Roman";
                else if (stem.Contains("mono", StringComparison.OrdinalIgnoreCase) || stem.Contains("txt", StringComparison.OrdinalIgnoreCase)) chosen = "Consolas";
                else if (stem.Contains("iso", StringComparison.OrdinalIgnoreCase)) chosen = "Segoe UI";
                italic = stem.Contains("ital", StringComparison.OrdinalIgnoreCase);
            }
            else
            {
                if (InstalledFonts.Contains(stem)) chosen = stem;
                else if (stem.Contains("time", StringComparison.OrdinalIgnoreCase)) chosen = "Times New Roman";
                else if (stem.Contains("tahoma", StringComparison.OrdinalIgnoreCase)) chosen = "Tahoma";
                else if (stem.Contains("calibri", StringComparison.OrdinalIgnoreCase)) chosen = "Calibri";
                else if (stem.Contains("segoe", StringComparison.OrdinalIgnoreCase)) chosen = "Segoe UI";
                else if (stem.Contains("consolas", StringComparison.OrdinalIgnoreCase) || stem.Contains("courier", StringComparison.OrdinalIgnoreCase)) chosen = "Consolas";
            }

            return new Typeface(new FontFamily(chosen),
                italic ? FontStyles.Italic : FontStyles.Normal,
                bold ? FontWeights.SemiBold : FontWeights.Normal,
                FontStretches.Normal);
        });
    }
}
