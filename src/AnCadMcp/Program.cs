using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace AnCadMcp;

/// <summary>
/// Máy chủ MCP (Model Context Protocol - JSON-RPC 2.0 over stdio) cho phần mềm AnCAD.
/// Tương thích trực tiếp với Claude Desktop, Codex (ChatGPT) và Antigravity (Gemini).
/// </summary>
static class Program
{
    static readonly string BridgeUrl = Environment.GetEnvironmentVariable("ANCAD_BRIDGE_URL") ?? "http://127.0.0.1:48912/";
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    static readonly Dictionary<string, string> ToolMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ancad_get_status"] = "get_status",
        ["ancad_list_layers"] = "list_layers",
        ["ancad_create_layer"] = "create_layer",
        ["ancad_list_entities"] = "list_entities",
        ["ancad_draw_line"] = "draw_line",
        ["ancad_draw_polyline"] = "draw_polyline",
        ["ancad_draw_circle"] = "draw_circle",
        ["ancad_draw_text"] = "draw_text",
        ["ancad_insert_benchmark"] = "insert_benchmark",
        ["ancad_zoom_extents"] = "zoom_extents",
        ["ancad_run_command"] = "run_command",
        ["ancad_convert_coordinate"] = "convert_coordinate",
        ["ancad_open_file"] = "open_file",
        ["ancad_save_file"] = "save_file",
        ["ancad_export_kml"] = "export_kml",
        ["ancad_add_custom_tool"] = "add_custom_tool",
        ["ancad_run_custom_tool"] = "run_custom_tool",
        ["ancad_build_update_zip"] = "build_update_zip",
    };

    static async Task Main()
    {
        Console.InputEncoding = Encoding.UTF8;
        Console.OutputEncoding = new UTF8Encoding(false);

        string line;
        while ((line = await Console.In.ReadLineAsync()) != null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            JsonDocument req;
            try { req = JsonDocument.Parse(line); }
            catch { continue; }

            using (req)
            {
                var root = req.RootElement;
                string method = root.TryGetProperty("method", out var mp) ? mp.GetString() ?? "" : "";
                bool hasId = root.TryGetProperty("id", out var idEl);
                object id = hasId ? ExtractId(idEl) : null;

                // Thông báo không cần trả lời
                if (!hasId) continue;

                try
                {
                    object result = method switch
                    {
                        "initialize" => new
                        {
                            protocolVersion = "2024-11-05",
                            capabilities = new { tools = new { listChanged = false } },
                            serverInfo = new { name = "ancad-mcp", version = "1.3.0" }
                        },
                        "ping" => new { },
                        "tools/list" => new { tools = BuildToolList() },
                        "tools/call" => await HandleToolCall(root.GetProperty("params")),
                        _ => throw new InvalidOperationException($"Unsupported method: {method}")
                    };
                    WriteResponse(new { jsonrpc = "2.0", id, result });
                }
                catch (Exception ex)
                {
                    WriteResponse(new { jsonrpc = "2.0", id, error = new { code = -32603, message = ex.Message } });
                }
            }
        }
    }

    static object ExtractId(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.Number => el.TryGetInt64(out var n) ? n : el.GetDouble(),
        JsonValueKind.String => el.GetString(),
        _ => null
    };

    static void WriteResponse(object payload)
    {
        string json = JsonSerializer.Serialize(payload);
        Console.Out.WriteLine(json);
        Console.Out.Flush();
    }

    static async Task<object> HandleToolCall(JsonElement p)
    {
        string name = p.GetProperty("name").GetString() ?? "";
        JsonElement args = p.TryGetProperty("arguments", out var a) ? a : default;

        if (!ToolMap.TryGetValue(name, out string bridgeTool))
            return ToolError($"Không tìm thấy công cụ '{name}'.");

        try
        {
            var body = JsonSerializer.Serialize(new { tool = bridgeTool, args });
            using var resp = await Http.PostAsync(BridgeUrl, new StringContent(body, Encoding.UTF8, "application/json"));
            string text = await resp.Content.ReadAsStringAsync();
            using var jd = JsonDocument.Parse(text);
            bool ok = jd.RootElement.TryGetProperty("ok", out var okEl) && okEl.GetBoolean();
            if (!ok)
            {
                string err = jd.RootElement.TryGetProperty("error", out var eEl) ? eEl.GetString() : text;
                return ToolError(err);
            }
            string pretty = jd.RootElement.TryGetProperty("result", out var resEl) ? resEl.GetRawText() : "{}";
            return new { content = new[] { new { type = "text", text = pretty } }, isError = false };
        }
        catch (HttpRequestException)
        {
            return ToolError($"Không kết nối được tới AnCAD ({BridgeUrl}). Hãy mở phần mềm AnCad.exe và đảm bảo cầu nối MCP đang bật trong tab AI & MCP.");
        }
    }

    static object ToolError(string message) =>
        new { content = new[] { new { type = "text", text = message } }, isError = true };

    static object Schema(object properties, string[] required = null) => new
    {
        type = "object",
        properties,
        required = required ?? Array.Empty<string>()
    };

    static object[] BuildToolList() => new object[]
    {
        new { name = "ancad_get_status", description = "Lấy thông tin bản vẽ đang mở trong AnCAD (tên file, phiên bản DWG/DXF, số đối tượng, hệ tọa độ VN2000, số plugin).", inputSchema = Schema(new { }) },
        new { name = "ancad_list_layers", description = "Liệt kê toàn bộ lớp (Layers) trong bản vẽ hiện tại.", inputSchema = Schema(new { }) },
        new { name = "ancad_create_layer", description = "Tạo mới hoặc chọn lớp (Layer) trong AnCAD.", inputSchema = Schema(new { name = new { type = "string" }, color = new { type = "string", description = "Mã màu hex, VD: #56D4DD" }, setCurrent = new { type = "boolean" } }, new[] { "name" }) },
        new { name = "ancad_list_entities", description = "Đọc danh sách đối tượng trên bản vẽ (có thể lọc theo layer).", inputSchema = Schema(new { layer = new { type = "string" }, limit = new { type = "number" } }) },
        new { name = "ancad_draw_line", description = "Vẽ đoạn thẳng trên bản vẽ AnCAD.", inputSchema = Schema(new { x1 = new { type = "number" }, y1 = new { type = "number" }, x2 = new { type = "number" }, y2 = new { type = "number" }, layer = new { type = "string" }, color = new { type = "string" } }, new[] { "x1", "y1", "x2", "y2" }) },
        new { name = "ancad_draw_polyline", description = "Vẽ đa tuyến (Polyline) hở hoặc kín từ danh sách điểm [{x,y}].", inputSchema = Schema(new { points = new { type = "array", items = new { type = "object", properties = new { x = new { type = "number" }, y = new { type = "number" } } } }, closed = new { type = "boolean" }, layer = new { type = "string" }, color = new { type = "string" } }, new[] { "points" }) },
        new { name = "ancad_draw_circle", description = "Vẽ đường tròn (tâm x,y và bán kính radius).", inputSchema = Schema(new { x = new { type = "number" }, y = new { type = "number" }, radius = new { type = "number" }, layer = new { type = "string" }, color = new { type = "string" } }, new[] { "x", "y", "radius" }) },
        new { name = "ancad_draw_text", description = "Chèn văn bản (hỗ trợ Unicode/SHX) lên bản vẽ.", inputSchema = Schema(new { x = new { type = "number" }, y = new { type = "number" }, text = new { type = "string" }, height = new { type = "number" }, rotation = new { type = "number" }, font = new { type = "string" }, layer = new { type = "string" }, color = new { type = "string" } }, new[] { "x", "y", "text" }) },
        new { name = "ancad_insert_benchmark", description = "Chèn mốc trắc địa tại tọa độ X (Bắc), Y (Đông) kèm tên mốc.", inputSchema = Schema(new { x_north = new { type = "number" }, y_east = new { type = "number" }, name = new { type = "string" }, size = new { type = "number" } }, new[] { "x_north", "y_east", "name" }) },
        new { name = "ancad_zoom_extents", description = "Phóng vừa toàn bộ bản vẽ (Zoom Extents).", inputSchema = Schema(new { }) },
        new { name = "ancad_run_command", description = "Gửi lệnh trực tiếp vào dòng lệnh AnCAD (VD: ZE, PURGE, LAYUNISO...).", inputSchema = Schema(new { command = new { type = "string" } }, new[] { "command" }) },
        new { name = "ancad_convert_coordinate", description = "Chuyển tọa độ VN2000 (63 tỉnh, k0=0.9999/0.9996) ↔ WGS84 (lat, lon).", inputSchema = Schema(new { direction = new { type = "string", description = "vn2000_to_wgs84 hoặc wgs84_to_vn2000" }, province = new { type = "string" }, k0 = new { type = "number" }, x_north = new { type = "number" }, y_east = new { type = "number" }, lat = new { type = "number" }, lon = new { type = "number" } }, new[] { "direction", "province" }) },
        new { name = "ancad_open_file", description = "Mở tệp DWG hoặc DXF bất kỳ vào tab mới trong AnCAD.", inputSchema = Schema(new { path = new { type = "string" } }, new[] { "path" }) },
        new { name = "ancad_save_file", description = "Lưu bản vẽ hiện tại thành DWG hoặc DXF theo phiên bản AutoCAD tùy chọn (AC1009, AC1014, AC1015, AC1018, AC1021, AC1024, AC1027, AC1032).", inputSchema = Schema(new { path = new { type = "string" }, version = new { type = "string" } }) },
        new { name = "ancad_export_kml", description = "Xuất bản vẽ hiện tại ra tệp .kml, .kmz hoặc .gpx.", inputSchema = Schema(new { path = new { type = "string" } }, new[] { "path" }) },
        new { name = "ancad_add_custom_tool", description = "Tự viết và cài đặt thêm công cụ/macro mới vào thư mục Plugins của AnCAD để người dùng chạy lại nhiều lần.", inputSchema = Schema(new { name = new { type = "string" }, description = new { type = "string" }, author = new { type = "string" }, steps = new { type = "array", items = new { type = "object" } } }, new[] { "name", "steps" }) },
        new { name = "ancad_run_custom_tool", description = "Chạy một công cụ/plugin tùy chỉnh đã lưu trong thư mục Plugins của AnCAD.", inputSchema = Schema(new { name = new { type = "string" } }, new[] { "name" }) },
        new { name = "ancad_build_update_zip", description = "Đóng gói trực tiếp bản cập nhật AnCAD ra tệp .zip trên máy tính (hỗ trợ bản Standard không MCP, bản AI_MCP có MCP, hoặc cả hai).", inputSchema = Schema(new { targetEdition = new { type = "string", description = "standard (không MCP) | ai_mcp (có MCP) | both (cả 2 gói, mặc định)" }, outputPath = new { type = "string", description = "Tùy chọn, bỏ trống sẽ lưu ngay trên Desktop" }, changelog = new { type = "string" } }) }
    };
}
