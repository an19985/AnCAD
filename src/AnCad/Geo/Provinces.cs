namespace AnCad.Geo;

public sealed record Province(string Name, int Deg, int Min)
{
    public double CentralMeridian => Deg + Min / 60.0;
    public override string ToString() => Name;
}

/// <summary>Kinh tuyến trục VN2000 múi 3° của 63 tỉnh/thành (Thông tư 973/2001/TT-TCĐC).</summary>
public static class Provinces
{
    public static readonly IReadOnlyList<Province> All = new List<Province>
    {
        new("An Giang", 104, 45),
        new("Bà Rịa - Vũng Tàu", 107, 45),
        new("Bắc Giang", 107, 0),
        new("Bắc Kạn", 106, 30),
        new("Bạc Liêu", 105, 0),
        new("Bắc Ninh", 105, 30),
        new("Bến Tre", 105, 45),
        new("Bình Dương", 105, 45),
        new("Bình Định", 108, 15),
        new("Bình Phước", 106, 15),
        new("Bình Thuận", 108, 30),
        new("Cà Mau", 104, 30),
        new("Cao Bằng", 105, 45),
        new("Cần Thơ", 105, 0),
        new("Đà Nẵng", 107, 45),
        new("Đắk Lắk", 108, 30),
        new("Đắk Nông", 108, 30),
        new("Điện Biên", 103, 0),
        new("Đồng Nai", 107, 45),
        new("Đồng Tháp", 105, 0),
        new("Gia Lai", 108, 30),
        new("Hà Giang", 105, 30),
        new("Hà Nam", 105, 0),
        new("Hà Nội", 105, 0),
        new("Hà Tĩnh", 105, 30),
        new("Hải Dương", 105, 30),
        new("Hải Phòng", 105, 45),
        new("Hậu Giang", 105, 0),
        new("Hòa Bình", 106, 0),
        new("Hưng Yên", 105, 30),
        new("Khánh Hòa", 108, 15),
        new("Kiên Giang", 104, 30),
        new("Kon Tum", 107, 30),
        new("Lai Châu", 103, 0),
        new("Lâm Đồng", 107, 45),
        new("Lạng Sơn", 107, 15),
        new("Lào Cai", 104, 45),
        new("Long An", 105, 45),
        new("Nam Định", 105, 30),
        new("Nghệ An", 104, 45),
        new("Ninh Bình", 105, 0),
        new("Ninh Thuận", 108, 15),
        new("Phú Thọ", 104, 45),
        new("Phú Yên", 108, 30),
        new("Quảng Bình", 106, 0),
        new("Quảng Nam", 107, 45),
        new("Quảng Ngãi", 108, 0),
        new("Quảng Ninh", 107, 45),
        new("Quảng Trị", 106, 15),
        new("Sóc Trăng", 105, 30),
        new("Sơn La", 104, 0),
        new("Tây Ninh", 105, 30),
        new("Thái Bình", 105, 30),
        new("Thái Nguyên", 106, 30),
        new("Thanh Hóa", 105, 0),
        new("Thừa Thiên Huế", 107, 0),
        new("Tiền Giang", 105, 45),
        new("TP. Hồ Chí Minh", 105, 45),
        new("Trà Vinh", 105, 30),
        new("Tuyên Quang", 106, 0),
        new("Vĩnh Long", 105, 30),
        new("Vĩnh Phúc", 105, 0),
        new("Yên Bái", 104, 45),
    };

    public static Province Find(string name) => All.FirstOrDefault(p => p.Name == name);
}
