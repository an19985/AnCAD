using System.Globalization;

namespace AnCad.Geo;

public enum CrsKind
{
    VN2000,
    WGS84_UTM,
    WGS84_LatLon
}

/// <summary>Định nghĩa một hệ tọa độ phẳng (hoặc địa lý) dùng trong phần mềm.</summary>
public sealed class CrsDef
{
    public CrsKind Kind { get; set; } = CrsKind.VN2000;
    /// <summary>Kinh tuyến trục (độ thập phân).</summary>
    public double CentralMeridian { get; set; } = 105.0;
    /// <summary>Hệ số tỷ lệ: 0.9999 (múi 3°) hoặc 0.9996 (múi 6°).</summary>
    public double K0 { get; set; } = 0.9999;
    public double FalseEasting { get; set; } = 500000.0;
    public double FalseNorthing { get; set; } = 0.0;
    public string ProvinceName { get; set; } = "";

    public bool IsGeographic => Kind == CrsKind.WGS84_LatLon;

    public static CrsDef Vn2000(double cm, double k0 = 0.9999, string province = "")
        => new() { Kind = CrsKind.VN2000, CentralMeridian = cm, K0 = k0, ProvinceName = province };

    public static CrsDef Utm(double cm)
        => new() { Kind = CrsKind.WGS84_UTM, CentralMeridian = cm, K0 = 0.9996 };

    public static CrsDef LatLon() => new() { Kind = CrsKind.WGS84_LatLon };

    public CrsDef Clone() => (CrsDef)MemberwiseClone();

    public override string ToString()
    {
        return Kind switch
        {
            CrsKind.VN2000 => $"VN2000, KTT {Geodesy.FormatDM(CentralMeridian)}, k={K0.ToString("0.0000", CultureInfo.InvariantCulture)}" +
                              (string.IsNullOrEmpty(ProvinceName) ? "" : $" ({ProvinceName})"),
            CrsKind.WGS84_UTM => $"WGS84 UTM, KTT {Geodesy.FormatDM(CentralMeridian)} (múi {Geodesy.UtmZoneFromCm(CentralMeridian)}N)",
            _ => "WGS84 Kinh độ / Vĩ độ"
        };
    }
}

public static class Geodesy
{
    // ---- Ellipsoid WGS84 (VN2000 dùng cùng ellipsoid WGS84) ----
    public const double A = 6378137.0;
    public const double F = 1.0 / 298.257223563;
    static readonly double E2 = F * (2 - F);
    static readonly double Ecc = Math.Sqrt(E2);

    // ---- Tham số Krüger ----
    static readonly double N_ = F / (2 - F);
    static readonly double AA;
    static readonly double[] Alpha = new double[7];
    static readonly double[] Delta = new double[5];

    // ---- Tham số Helmert VN2000 -> WGS84 (QĐ 05/2007/QĐ-BTNMT, quy ước coordinate frame) ----
    const double Dx = -191.90441429, Dy = -39.30318279, Dz = -111.45032835;
    static readonly double Rx = -0.00928836 / 3600.0 * Math.PI / 180.0;
    static readonly double Ry = 0.01975479 / 3600.0 * Math.PI / 180.0;
    static readonly double Rz = -0.00427372 / 3600.0 * Math.PI / 180.0;
    const double Ds = 0.252906278e-6;

    static Geodesy()
    {
        double n = N_, n2 = n * n, n3 = n2 * n, n4 = n3 * n, n5 = n4 * n, n6 = n5 * n;
        AA = A / (1 + n) * (1 + n2 / 4 + n4 / 64 + n6 / 256);
        Alpha[1] = n / 2 - 2 * n2 / 3 + 5 * n3 / 16 + 41 * n4 / 180 - 127 * n5 / 288 + 7891 * n6 / 37800;
        Alpha[2] = 13 * n2 / 48 - 3 * n3 / 5 + 557 * n4 / 1440 + 281 * n5 / 630 - 1983433 * n6 / 1935360;
        Alpha[3] = 61 * n3 / 240 - 103 * n4 / 140 + 15061 * n5 / 26880 + 167603 * n6 / 181440;
        Alpha[4] = 49561 * n4 / 161280 - 179 * n5 / 168 + 6601661 * n6 / 7257600;
        Alpha[5] = 34729 * n5 / 80640 - 3418889 * n6 / 1995840;
        Alpha[6] = 212378941 * n6 / 319334400;
        // Hệ số tính vĩ độ từ vĩ độ bảo giác (Snyder)
        double e2 = E2, e4 = e2 * e2, e6 = e4 * e2, e8 = e6 * e2;
        Delta[1] = e2 / 2 + 5 * e4 / 24 + e6 / 12 + 13 * e8 / 360;
        Delta[2] = 7 * e4 / 48 + 29 * e6 / 240 + 811 * e8 / 11520;
        Delta[3] = 7 * e6 / 120 + 81 * e8 / 1120;
        Delta[4] = 4279 * e8 / 161280;
    }

    static readonly double[] Beta = BuildBeta();
    static double[] BuildBeta()
    {
        double n = F / (2 - F), n2 = n * n, n3 = n2 * n, n4 = n3 * n, n5 = n4 * n, n6 = n5 * n;
        var b = new double[7];
        b[1] = n / 2 - 2 * n2 / 3 + 37 * n3 / 96 - n4 / 360 - 81 * n5 / 512 + 96199 * n6 / 604800;
        b[2] = n2 / 48 + n3 / 15 - 437 * n4 / 1440 + 46 * n5 / 105 - 1118711 * n6 / 3870720;
        b[3] = 17 * n3 / 480 - 37 * n4 / 840 - 209 * n5 / 4480 + 5569 * n6 / 90720;
        b[4] = 4397 * n4 / 161280 - 11 * n5 / 504 - 830251 * n6 / 7257600;
        b[5] = 4583 * n5 / 161280 - 108847 * n6 / 3991680;
        b[6] = 20648693 * n6 / 638668800;
        return b;
    }

    static double Rad(double d) => d * Math.PI / 180.0;
    static double Deg(double r) => r * 180.0 / Math.PI;

    /// <summary>Lưới chiếu UTM/Gauss (Transverse Mercator) thuận: B,L (độ) -> E (Y), N (X).</summary>
    public static (double E, double N) TmForward(double latDeg, double lonDeg, double cm, double k0, double fe = 500000, double fn = 0)
    {
        double phi = Rad(latDeg), lam = Rad(lonDeg - cm);
        double sinPhi = Math.Sin(phi);
        double t = Math.Sinh(Atanh(sinPhi) - Ecc * Atanh(Ecc * sinPhi));
        double xiP = Math.Atan2(t, Math.Cos(lam));
        double etaP = Atanh(Math.Sin(lam) / Math.Sqrt(1 + t * t));
        double xi = xiP, eta = etaP;
        for (int j = 1; j <= 6; j++)
        {
            xi += Alpha[j] * Math.Sin(2 * j * xiP) * Math.Cosh(2 * j * etaP);
            eta += Alpha[j] * Math.Cos(2 * j * xiP) * Math.Sinh(2 * j * etaP);
        }
        return (fe + k0 * AA * eta, fn + k0 * AA * xi);
    }

    /// <summary>Lưới chiếu Transverse Mercator nghịch: E (Y), N (X) -> B,L (độ).</summary>
    public static (double Lat, double Lon) TmInverse(double e, double nn, double cm, double k0, double fe = 500000, double fn = 0)
    {
        double xi = (nn - fn) / (k0 * AA);
        double eta = (e - fe) / (k0 * AA);
        double xiP = xi, etaP = eta;
        for (int j = 1; j <= 6; j++)
        {
            xiP -= Beta[j] * Math.Sin(2 * j * xi) * Math.Cosh(2 * j * eta);
            etaP -= Beta[j] * Math.Cos(2 * j * xi) * Math.Sinh(2 * j * eta);
        }
        double chi = Math.Asin(Math.Sin(xiP) / Math.Cosh(etaP));
        double lam = Math.Atan2(Math.Sinh(etaP), Math.Cos(xiP));
        double phi = chi;
        for (int k = 1; k <= 4; k++) phi += Delta[k] * Math.Sin(2 * k * chi);
        return (Deg(phi), cm + Deg(lam));
    }

    static double Atanh(double x) => 0.5 * Math.Log((1 + x) / (1 - x));

    static (double X, double Y, double Z) ToEcef(double latDeg, double lonDeg, double h)
    {
        double phi = Rad(latDeg), lam = Rad(lonDeg);
        double sp = Math.Sin(phi), cp = Math.Cos(phi);
        double nRad = A / Math.Sqrt(1 - E2 * sp * sp);
        return ((nRad + h) * cp * Math.Cos(lam), (nRad + h) * cp * Math.Sin(lam), (nRad * (1 - E2) + h) * sp);
    }

    static (double Lat, double Lon, double H) FromEcef(double x, double y, double z)
    {
        double lon = Math.Atan2(y, x);
        double p = Math.Sqrt(x * x + y * y);
        double phi = Math.Atan2(z, p * (1 - E2));
        double h = 0;
        for (int i = 0; i < 10; i++)
        {
            double sp = Math.Sin(phi);
            double nRad = A / Math.Sqrt(1 - E2 * sp * sp);
            h = p / Math.Cos(phi) - nRad;
            double newPhi = Math.Atan2(z, p * (1 - E2 * nRad / (nRad + h)));
            if (Math.Abs(newPhi - phi) < 1e-13) { phi = newPhi; break; }
            phi = newPhi;
        }
        return (Deg(phi), Deg(lon), h);
    }

    /// <summary>B,L VN2000 -> B,L WGS84.</summary>
    public static (double Lat, double Lon) Vn2000ToWgs84(double lat, double lon)
    {
        var (x, y, z) = ToEcef(lat, lon, 0);
        double k = 1 + Ds;
        double xw = Dx + k * (x + Rz * y - Ry * z);
        double yw = Dy + k * (-Rz * x + y + Rx * z);
        double zw = Dz + k * (Ry * x - Rx * y + z);
        var r = FromEcef(xw, yw, zw);
        return (r.Lat, r.Lon);
    }

    /// <summary>B,L WGS84 -> B,L VN2000.</summary>
    public static (double Lat, double Lon) Wgs84ToVn2000(double lat, double lon)
    {
        var (xw, yw, zw) = ToEcef(lat, lon, 0);
        double k = 1 + Ds;
        double ax = (xw - Dx) / k, ay = (yw - Dy) / k, az = (zw - Dz) / k;
        // Nghịch đảo ma trận quay nhỏ = chuyển vị
        double x = ax - Rz * ay + Ry * az;
        double y = Rz * ax + ay - Rx * az;
        double z = -Ry * ax + Rx * ay + az;
        var r = FromEcef(x, y, z);
        return (r.Lat, r.Lon);
    }

    /// <summary>Tọa độ phẳng (E=Y, N=X) hoặc (Lon, Lat) theo hệ crs -> Kinh/Vĩ độ WGS84.</summary>
    public static (double Lat, double Lon) ToWgs84(CrsDef crs, double e, double n)
    {
        switch (crs.Kind)
        {
            case CrsKind.WGS84_LatLon:
                return (n, e);
            case CrsKind.WGS84_UTM:
                return TmInverse(e, n, crs.CentralMeridian, crs.K0, crs.FalseEasting, crs.FalseNorthing);
            default:
                var (b, l) = TmInverse(e, n, crs.CentralMeridian, crs.K0, crs.FalseEasting, crs.FalseNorthing);
                return Vn2000ToWgs84(b, l);
        }
    }

    /// <summary>Kinh/Vĩ độ WGS84 -> tọa độ trong hệ crs (E=Y, N=X) hoặc (Lon, Lat).</summary>
    public static (double E, double N) FromWgs84(CrsDef crs, double lat, double lon)
    {
        switch (crs.Kind)
        {
            case CrsKind.WGS84_LatLon:
                return (lon, lat);
            case CrsKind.WGS84_UTM:
                return TmForward(lat, lon, crs.CentralMeridian, crs.K0, crs.FalseEasting, crs.FalseNorthing);
            default:
                var (b, l) = Wgs84ToVn2000(lat, lon);
                return TmForward(b, l, crs.CentralMeridian, crs.K0, crs.FalseEasting, crs.FalseNorthing);
        }
    }

    /// <summary>Chuyển tọa độ giữa hai hệ bất kỳ.</summary>
    public static (double E, double N) Convert(CrsDef src, CrsDef dst, double e, double n)
    {
        // Trường hợp VN2000 -> VN2000 (đổi kinh tuyến trục): không cần qua Helmert
        if (src.Kind == CrsKind.VN2000 && dst.Kind == CrsKind.VN2000)
        {
            var (b, l) = TmInverse(e, n, src.CentralMeridian, src.K0, src.FalseEasting, src.FalseNorthing);
            return TmForward(b, l, dst.CentralMeridian, dst.K0, dst.FalseEasting, dst.FalseNorthing);
        }
        var (lat, lon) = ToWgs84(src, e, n);
        return FromWgs84(dst, lat, lon);
    }

    public static int UtmZoneFromCm(double cm) => (int)Math.Floor((cm + 180) / 6) + 1;
    public static double UtmCmFromLon(double lon) => (Math.Floor((lon + 180) / 6) * 6) - 180 + 3;

    /// <summary>Kinh tuyến trục múi 6° VN2000 tương ứng (99°, 105°, 111°, 117°).</summary>
    public static double Zone6Cm(double cm3) => UtmCmFromLon(cm3);

    public static string FormatDM(double deg)
    {
        int d = (int)Math.Floor(deg + 1e-9);
        int m = (int)Math.Round((deg - d) * 60);
        if (m == 60) { d++; m = 0; }
        return $"{d}°{m:00}'";
    }

    public static string FormatDMS(double deg, int decimals = 3)
    {
        string sign = deg < 0 ? "-" : "";
        deg = Math.Abs(deg);
        int d = (int)Math.Floor(deg);
        double mf = (deg - d) * 60;
        int m = (int)Math.Floor(mf);
        double s = (mf - m) * 60;
        if (Math.Round(s, decimals) >= 60) { s = 0; m++; }
        if (m >= 60) { m = 0; d++; }
        return sign + d + "°" + m.ToString("00") + "'" + s.ToString("00." + new string('0', decimals), CultureInfo.InvariantCulture) + "\"";
    }

    /// <summary>Đọc số dạng độ thập phân hoặc "độ°phút'giây\"" / "độ phút giây".</summary>
    public static bool TryParseAngle(string text, out double deg)
    {
        deg = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        text = text.Trim().Replace(',', '.');
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out deg)) return true;
        var cleaned = new string(text.Select(ch => char.IsDigit(ch) || ch == '.' || ch == '-' ? ch : ' ').ToArray());
        var parts = cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return false;
        double[] v = new double[3];
        for (int i = 0; i < Math.Min(3, parts.Length); i++)
            if (!double.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out v[i])) return false;
        bool neg = v[0] < 0 || text.StartsWith("-");
        deg = Math.Abs(v[0]) + v[1] / 60 + v[2] / 3600;
        if (neg) deg = -deg;
        return true;
    }

    public static bool TryParseNumber(string text, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        text = text.Trim();
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return true;
        return double.TryParse(text, NumberStyles.Float, CultureInfo.GetCultureInfo("vi-VN"), out value);
    }
}
