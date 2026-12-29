using System.IO;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace AnCad.Licensing;

public enum LicenseStatus
{
    Valid,
    Trial,
    TrialExpired,
    Expired,
    WrongMachine,
    Invalid
}

public sealed class LicenseInfo
{
    public LicenseStatus Status { get; init; }
    public string MachineId { get; init; } = "";
    public string CustomerName { get; init; } = "";
    public string Plan { get; init; } = "PRO";
    public DateTime? ExpiryDate { get; init; } // null = Vĩnh viễn
    public int TrialDaysLeft { get; init; }
    public string RawKey { get; init; } = "";
    public string Message { get; init; } = "";

    public bool IsActivated => Status == LicenseStatus.Valid;
    public bool CanUseFullFeatures => Status == LicenseStatus.Valid || Status == LicenseStatus.Trial;
}

/// <summary>
/// Cơ chế sinh mã máy và xác thực khóa bản quyền độc lập cho AnCAD (HMAC-SHA256).
/// Được dùng chung giữa phần mềm AnCAD và công cụ cấp key AnCadKeyGen.
/// </summary>
public static class LicenseEngine
{
    // Khóa bí mật nội bộ của AnCAD (chủ phần mềm có thể đổi chuỗi này trước khi build phát hành)
    static readonly byte[] SecretKey = Encoding.UTF8.GetBytes("AnCAD#2026!VN2000-Geodesy-Licensing-Secret-Key-v1");
    const string KeyPrefix = "ANCAD-";
    public const int TrialDays = 15;

    public static string LicenseDir => Path.Combine(AppContext.BaseDirectory, "license");
    public static string LicenseFilePath => Path.Combine(LicenseDir, "ancad.lic");

    static string TrialFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "AnCAD", "trial.dat");

    /// <summary>Sinh mã máy cố định theo phần cứng Windows dạng ANCAD-XXXX-XXXX-XXXX.</summary>
    public static string GetMachineId()
    {
        string raw = "";
        try
        {
            using var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                .OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
            raw = key?.GetValue("MachineGuid")?.ToString() ?? "";
        }
        catch { }

        if (string.IsNullOrWhiteSpace(raw))
        {
            try
            {
                using var key32 = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
                raw = key32?.GetValue("MachineGuid")?.ToString() ?? "";
            }
            catch { }
        }

        string seed = $"{raw}|{Environment.MachineName}|{Environment.ProcessorCount}|ANCAD_HWID_V1";
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(seed));
        string hex = Convert.ToHexString(hash);
        return $"ANCAD-{hex[..4]}-{hex.Substring(4, 4)}-{hex.Substring(8, 4)}";
    }

    /// <summary>Tạo key đăng ký từ Mã máy, tên khách hàng, gói và ngày hết hạn (null = vĩnh viễn).</summary>
    public static string GenerateKey(string machineId, string customerName, string plan, DateTime? expiryDate)
    {
        string normId = NormalizeMachineId(machineId);
        string cust = (customerName ?? "").Trim().Replace("|", " ").Replace("\r", "").Replace("\n", "");
        if (string.IsNullOrEmpty(cust)) cust = "Khách hàng AnCAD";
        string normPlan = string.IsNullOrWhiteSpace(plan) ? "PRO" : plan.Trim().ToUpperInvariant().Replace("|", "");
        string exp = expiryDate.HasValue ? expiryDate.Value.ToString("yyyyMMdd") : "99991231";

        string payload = $"{normId}|{exp}|{normPlan}|{cust}";
        byte[] payloadBytes = Encoding.UTF8.GetBytes(payload);
        byte[] sig = ComputeSignature(payloadBytes);

        byte[] combined = new byte[payloadBytes.Length + sig.Length];
        Buffer.BlockCopy(sig, 0, combined, 0, sig.Length);
        Buffer.BlockCopy(payloadBytes, 0, combined, sig.Length, payloadBytes.Length);

        return KeyPrefix + ToBase64Url(combined);
    }

    /// <summary>Xác thực key đăng ký đối với máy hiện tại (hoặc expectedMachineId nếu chỉ định).</summary>
    public static LicenseInfo ValidateKey(string rawKey, string expectedMachineId = null)
    {
        string currentId = string.IsNullOrWhiteSpace(expectedMachineId) ? GetMachineId() : NormalizeMachineId(expectedMachineId);
        string key = (rawKey ?? "").Trim();
        if (!key.StartsWith(KeyPrefix, StringComparison.OrdinalIgnoreCase))
            return new LicenseInfo { Status = LicenseStatus.Invalid, MachineId = currentId, Message = "Định dạng khóa bản quyền không hợp lệ." };

        try
        {
            byte[] combined = FromBase64Url(key[KeyPrefix.Length..]);
            if (combined.Length <= 16)
                return new LicenseInfo { Status = LicenseStatus.Invalid, MachineId = currentId, Message = "Khóa bản quyền bị hỏng hoặc quá ngắn." };

            byte[] sig = combined[..16];
            byte[] payloadBytes = combined[16..];
            byte[] expectedSig = ComputeSignature(payloadBytes);

            if (!CryptographicOperations.FixedTimeEquals(sig, expectedSig))
                return new LicenseInfo { Status = LicenseStatus.Invalid, MachineId = currentId, Message = "Chữ ký khóa bản quyền không hợp lệ." };

            string payload = Encoding.UTF8.GetString(payloadBytes);
            string[] parts = payload.Split('|');
            if (parts.Length < 4)
                return new LicenseInfo { Status = LicenseStatus.Invalid, MachineId = currentId, Message = "Dữ liệu bản quyền không đầy đủ." };

            string keyMachine = NormalizeMachineId(parts[0]);
            string expStr = parts[1];
            string plan = parts[2];
            string customer = parts[3];

            if (!string.Equals(keyMachine, currentId, StringComparison.OrdinalIgnoreCase))
                return new LicenseInfo
                {
                    Status = LicenseStatus.WrongMachine,
                    MachineId = currentId,
                    CustomerName = customer,
                    Plan = plan,
                    Message = $"Khóa này được cấp cho mã máy {keyMachine}, không khớp với máy hiện tại ({currentId})."
                };

            DateTime? expiry = null;
            if (expStr != "99991231")
            {
                if (!DateTime.TryParseExact(expStr, "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out var dt))
                    return new LicenseInfo { Status = LicenseStatus.Invalid, MachineId = currentId, Message = "Ngày hết hạn trong khóa không hợp lệ." };
                expiry = dt;
                if (DateTime.Today > dt.Date)
                    return new LicenseInfo
                    {
                        Status = LicenseStatus.Expired,
                        MachineId = currentId,
                        CustomerName = customer,
                        Plan = plan,
                        ExpiryDate = expiry,
                        RawKey = key,
                        Message = $"Bản quyền đã hết hạn vào ngày {dt:dd/MM/yyyy}."
                    };
            }

            string expDesc = expiry.HasValue ? $"Hạn dùng: {expiry.Value:dd/MM/yyyy}" : "Bản quyền vĩnh viễn";
            return new LicenseInfo
            {
                Status = LicenseStatus.Valid,
                MachineId = currentId,
                CustomerName = customer,
                Plan = plan,
                ExpiryDate = expiry,
                RawKey = key,
                Message = $"Đã kích hoạt ({plan}) • {customer} • {expDesc}"
            };
        }
        catch
        {
            return new LicenseInfo { Status = LicenseStatus.Invalid, MachineId = currentId, Message = "Không thể giải mã khóa bản quyền." };
        }
    }

    /// <summary>Đọc trạng thái bản quyền hiện tại (từ license/ancad.lic hoặc chế độ dùng thử).</summary>
    public static LicenseInfo CheckCurrentLicense()
    {
        string machineId = GetMachineId();
        try
        {
            if (File.Exists(LicenseFilePath))
            {
                string key = File.ReadAllText(LicenseFilePath, Encoding.UTF8).Trim();
                var res = ValidateKey(key, machineId);
                if (res.Status == LicenseStatus.Valid || res.Status == LicenseStatus.Expired)
                    return res;
            }
        }
        catch { }

        int daysLeft = GetTrialDaysLeft();
        if (daysLeft > 0)
        {
            return new LicenseInfo
            {
                Status = LicenseStatus.Trial,
                MachineId = machineId,
                Plan = "DÙNG THỬ",
                TrialDaysLeft = daysLeft,
                Message = $"Đang dùng thử — còn {daysLeft} ngày. Vui lòng đăng ký bản quyền để sử dụng lâu dài."
            };
        }

        return new LicenseInfo
        {
            Status = LicenseStatus.TrialExpired,
            MachineId = machineId,
            Plan = "HẾT HẠN DÙNG THỬ",
            TrialDaysLeft = 0,
            Message = "Đã hết thời gian dùng thử 15 ngày. Vui lòng nhập khóa bản quyền để tiếp tục sử dụng đầy đủ."
        };
    }

    /// <summary>Lưu khóa bản quyền đã xác thực vào thư mục license/ancad.lic.</summary>
    public static LicenseInfo Activate(string rawKey)
    {
        var check = ValidateKey(rawKey);
        if (check.Status != LicenseStatus.Valid) return check;
        Directory.CreateDirectory(LicenseDir);
        File.WriteAllText(LicenseFilePath, rawKey.Trim(), Encoding.UTF8);
        return check;
    }

    static int GetTrialDaysLeft()
    {
        try
        {
            string dir = Path.GetDirectoryName(TrialFilePath);
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            DateTime startDate;
            if (File.Exists(TrialFilePath))
            {
                string s = File.ReadAllText(TrialFilePath).Trim();
                if (!DateTime.TryParseExact(s, "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out startDate))
                    startDate = DateTime.Today;
            }
            else
            {
                startDate = DateTime.Today;
                File.WriteAllText(TrialFilePath, startDate.ToString("yyyy-MM-dd"));
            }
            int elapsed = (int)(DateTime.Today - startDate.Date).TotalDays;
            return Math.Max(0, TrialDays - Math.Max(0, elapsed));
        }
        catch
        {
            return TrialDays;
        }
    }

    public static string NormalizeMachineId(string id) =>
        (id ?? "").Trim().ToUpperInvariant().Replace(" ", "");

    static byte[] ComputeSignature(byte[] payload)
    {
        using var hmac = new HMACSHA256(SecretKey);
        return hmac.ComputeHash(payload)[..16];
    }

    static string ToBase64Url(byte[] data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    static byte[] FromBase64Url(string s)
    {
        s = s.Replace('-', '+').Replace('_', '/');
        int mod = s.Length % 4;
        if (mod > 0) s += new string('=', 4 - mod);
        return Convert.FromBase64String(s);
    }
}
