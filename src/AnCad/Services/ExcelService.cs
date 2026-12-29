using System.Globalization;
using System.IO;
using System.Text;
using AnCad.Geo;
using ClosedXML.Excel;

namespace AnCad.Services;

public sealed class PointRow
{
    public string Name { get; set; } = "";
    /// <summary>Tọa độ nguồn X (Bắc / Vĩ độ).</summary>
    public double SrcX { get; set; }
    /// <summary>Tọa độ nguồn Y (Đông / Kinh độ).</summary>
    public double SrcY { get; set; }
    public double SrcZ { get; set; }

    /// <summary>Tọa độ đích X (Bắc / Vĩ độ).</summary>
    public double DstX { get; set; }
    /// <summary>Tọa độ đích Y (Đông / Kinh độ).</summary>
    public double DstY { get; set; }
    public string DstLatDms { get; set; } = "";
    public string DstLonDms { get; set; } = "";
}

public static class ExcelService
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static List<PointRow> LoadPoints(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".xlsx" || ext == ".xlsm") return LoadXlsx(path);
        return LoadDelimited(path);
    }

    static List<PointRow> LoadXlsx(string path)
    {
        var rows = new List<PointRow>();
        using var wb = new XLWorkbook(path);
        var ws = wb.Worksheets.First();
        var used = ws.RangeUsed();
        if (used == null) return rows;

        int firstRow = used.FirstRow().RowNumber();
        int lastRow = used.LastRow().RowNumber();
        int idx = 1;

        for (int r = firstRow; r <= lastRow; r++)
        {
            string c1 = ws.Cell(r, 1).GetString().Trim();
            string c2 = ws.Cell(r, 2).GetString().Trim();
            string c3 = ws.Cell(r, 3).GetString().Trim();
            string c4 = ws.Cell(r, 4).GetString().Trim();

            if (TryParseRow(c1, c2, c3, c4, ref idx, out var row))
                rows.Add(row);
        }
        return rows;
    }

    static List<PointRow> LoadDelimited(string path)
    {
        var rows = new List<PointRow>();
        int idx = 1;
        foreach (var line in File.ReadLines(path, Encoding.UTF8))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            char sep = line.Contains('\t') ? '\t' : (line.Contains(';') ? ';' : ',');
            var parts = line.Split(sep).Select(p => p.Trim().Trim('"')).ToArray();
            string c1 = parts.Length > 0 ? parts[0] : "";
            string c2 = parts.Length > 1 ? parts[1] : "";
            string c3 = parts.Length > 2 ? parts[2] : "";
            string c4 = parts.Length > 3 ? parts[3] : "";
            if (TryParseRow(c1, c2, c3, c4, ref idx, out var row))
                rows.Add(row);
        }
        return rows;
    }

    static bool TryParseRow(string c1, string c2, string c3, string c4, ref int idx, out PointRow row)
    {
        row = null;
        // Dạng 1: Tên, X, Y [, Z]
        if (Geodesy.TryParseAngle(c2, out var x) && Geodesy.TryParseAngle(c3, out var y))
        {
            Geodesy.TryParseNumber(c4, out var z);
            row = new PointRow { Name = string.IsNullOrEmpty(c1) ? $"P{idx}" : c1, SrcX = x, SrcY = y, SrcZ = z };
            idx++;
            return true;
        }
        // Dạng 2: X, Y [, Z]
        if (Geodesy.TryParseAngle(c1, out var x2) && Geodesy.TryParseAngle(c2, out var y2))
        {
            Geodesy.TryParseNumber(c3, out var z2);
            row = new PointRow { Name = $"P{idx}", SrcX = x2, SrcY = y2, SrcZ = z2 };
            idx++;
            return true;
        }
        return false;
    }

    public static void SavePoints(string path, IEnumerable<PointRow> rows, string srcLabel, string dstLabel)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".xlsx")
        {
            using var wb = new XLWorkbook();
            var ws = wb.AddWorksheet("ToaDo");
            ws.Cell(1, 1).Value = "Tên điểm";
            ws.Cell(1, 2).Value = $"X nguồn ({srcLabel})";
            ws.Cell(1, 3).Value = $"Y nguồn ({srcLabel})";
            ws.Cell(1, 4).Value = "Z";
            ws.Cell(1, 5).Value = $"X đích ({dstLabel})";
            ws.Cell(1, 6).Value = $"Y đích ({dstLabel})";
            ws.Cell(1, 7).Value = "Vĩ độ (DMS)";
            ws.Cell(1, 8).Value = "Kinh độ (DMS)";
            ws.Row(1).Style.Font.Bold = true;

            int r = 2;
            foreach (var p in rows)
            {
                ws.Cell(r, 1).Value = p.Name;
                ws.Cell(r, 2).Value = p.SrcX;
                ws.Cell(r, 3).Value = p.SrcY;
                ws.Cell(r, 4).Value = p.SrcZ;
                ws.Cell(r, 5).Value = p.DstX;
                ws.Cell(r, 6).Value = p.DstY;
                ws.Cell(r, 7).Value = p.DstLatDms;
                ws.Cell(r, 8).Value = p.DstLonDms;
                r++;
            }
            ws.Columns().AdjustToContents();
            wb.SaveAs(path);
        }
        else
        {
            var sb = new StringBuilder();
            sb.AppendLine("TenDiem,X_Nguon,Y_Nguon,Z,X_Dich,Y_Dich,ViDo_DMS,KinhDo_DMS");
            foreach (var p in rows)
            {
                sb.AppendLine($"{p.Name},{p.SrcX.ToString("0.######", Inv)},{p.SrcY.ToString("0.######", Inv)},{p.SrcZ.ToString("0.###", Inv)}," +
                              $"{p.DstX.ToString("0.######", Inv)},{p.DstY.ToString("0.######", Inv)},\"{p.DstLatDms}\",\"{p.DstLonDms}\"");
            }
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(true));
        }
    }
}
