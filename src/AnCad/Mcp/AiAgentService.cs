using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AnCad.Mcp;

public enum AiProvider
{
    Gemini,
    Claude,
    OpenAI,
    LocalOpenAI
}

public sealed class AiChatSettings
{
    public AiProvider Provider { get; set; } = AiProvider.Gemini;
    public string ApiKey { get; set; } = "";
    public string Model { get; set; } = "gemini-helium";
    /// <summary>auto | low | medium | high | xhigh</summary>
    public string ReasoningEffort { get; set; } = "medium";
    public string CustomEndpoint { get; set; } = "http://localhost:11434/v1";

    static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "AnCAD", "ai_chat_settings.json");

    public static AiChatSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AiChatSettings>(File.ReadAllText(FilePath, Encoding.UTF8)) ?? new();
        }
        catch { }
        return new();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }), Encoding.UTF8);
        }
        catch { }
    }
}

/// <summary>
/// AI Agent tích hợp trực tiếp trong AnCAD (Gemini, Claude, ChatGPT/Codex, Local LLM).
/// Tự động gọi các công cụ vẽ CAD, chuyển tọa độ VN2000, tạo Plugin và xuất gói cập nhật .zip ngay lập tức.
/// </summary>
public sealed class AiAgentService
{
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(3) };

    const string SystemPrompt =
        "Bạn là trợ lý AI kỹ thuật tích hợp trực tiếp bên trong phần mềm CAD & Trắc địa AnCAD (Việt Nam). " +
        "Khi người dùng yêu cầu vẽ hình, tạo lớp, chèn mốc, chuyển tọa độ VN2000/WGS84, mở/lưu DWG/DXF, xuất KML, " +
        "tạo plugin mới hoặc đóng gói bản cập nhật .zip, hãy GỌI TRỰC TIẾP các công cụ (tools) được cung cấp để thực thi ngay trên bản vẽ hiện tại. " +
        "Sau khi vẽ xong hãy gọi zoom_extents nếu cần để người dùng thấy rõ kết quả. Trả lời ngắn gọn, rõ ràng bằng tiếng Việt.";

    readonly List<(string Role, string Text)> _history = new();

    public void ClearHistory() => _history.Clear();

    public async Task<string> SendAsync(
        AiChatSettings cfg,
        string userMessage,
        Func<string, JsonElement, Task<string>> executeTool,
        Action<string> onToolActivity,
        CancellationToken ct = default)
    {
        if (cfg.Provider != AiProvider.LocalOpenAI && string.IsNullOrWhiteSpace(cfg.ApiKey))
            throw new InvalidOperationException($"Vui lòng nhập API Key cho {cfg.Provider} trước khi chat.");

        _history.Add(("user", userMessage));
        try
        {
            string reply = cfg.Provider switch
            {
                AiProvider.Gemini => await RunGeminiAsync(cfg, executeTool, onToolActivity, ct),
                AiProvider.Claude => await RunClaudeAsync(cfg, executeTool, onToolActivity, ct),
                _ => await RunOpenAiAsync(cfg, executeTool, onToolActivity, ct)
            };
            _history.Add(("assistant", reply));
            return reply;
        }
        catch
        {
            if (_history.Count > 0 && _history[^1].Role == "user") _history.RemoveAt(_history.Count - 1);
            throw;
        }
    }

    // ==================== 1. GOOGLE GEMINI ====================
    async Task<string> RunGeminiAsync(AiChatSettings cfg, Func<string, JsonElement, Task<string>> exec, Action<string> onTool, CancellationToken ct)
    {
        string model = string.IsNullOrWhiteSpace(cfg.Model) ? "gemini-helium" : cfg.Model.Trim();
        string url = $"https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent?key={Uri.EscapeDataString(cfg.ApiKey.Trim())}";

        var contents = new JsonArray();
        foreach (var (role, text) in _history)
        {
            contents.Add(new JsonObject
            {
                ["role"] = role == "assistant" ? "model" : "user",
                ["parts"] = new JsonArray { new JsonObject { ["text"] = text } }
            });
        }

        for (int step = 0; step < 10; step++)
        {
            var body = new JsonObject
            {
                ["systemInstruction"] = new JsonObject { ["parts"] = new JsonArray { new JsonObject { ["text"] = SystemPrompt } } },
                ["contents"] = JsonNode.Parse(contents.ToJsonString()),
                ["tools"] = new JsonArray { new JsonObject { ["functionDeclarations"] = BuildGeminiTools() } }
            };
            string eff = (cfg.ReasoningEffort ?? "auto").Trim().ToLowerInvariant();
            if (eff is "low" or "medium" or "high" or "xhigh")
            {
                // gemini-4-carbon hỗ trợ tối đa high; gemini-4-neon và gemini-helium hỗ trợ xhigh
                string level = (eff == "xhigh" && model.Contains("carbon", StringComparison.OrdinalIgnoreCase)) ? "high" : eff;
                body["generationConfig"] = new JsonObject
                {
                    ["thinkingConfig"] = new JsonObject { ["thinkingLevel"] = level }
                };
            }

            using var resp = await Http.PostAsync(url, new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"), ct);
            string raw = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode) throw new InvalidOperationException($"Gemini lỗi ({(int)resp.StatusCode}): {raw}");

            using var jd = JsonDocument.Parse(raw);
            var cand = jd.RootElement.GetProperty("candidates")[0].GetProperty("content");
            contents.Add(JsonNode.Parse(cand.GetRawText()));

            var parts = cand.GetProperty("parts");
            var calls = new List<(string Name, JsonElement Args)>();
            var texts = new List<string>();
            foreach (var p in parts.EnumerateArray())
            {
                if (p.TryGetProperty("functionCall", out var fc))
                    calls.Add((fc.GetProperty("name").GetString() ?? "", fc.TryGetProperty("args", out var a) ? a.Clone() : default));
                else if (p.TryGetProperty("text", out var t))
                    texts.Add(t.GetString() ?? "");
            }

            if (calls.Count == 0)
                return string.Join("\n", texts).Trim();

            var responseParts = new JsonArray();
            foreach (var (name, args) in calls)
            {
                onTool?.Invoke($"⚙ {name}");
                string resultJson = await exec(name, args);
                responseParts.Add(new JsonObject
                {
                    ["functionResponse"] = new JsonObject
                    {
                        ["name"] = name,
                        ["response"] = new JsonObject { ["result"] = resultJson }
                    }
                });
            }
            contents.Add(new JsonObject { ["role"] = "user", ["parts"] = responseParts });
        }
        return "Đã thực thi xong các thao tác trên bản vẽ.";
    }

    // ==================== 2. ANTHROPIC CLAUDE ====================
    async Task<string> RunClaudeAsync(AiChatSettings cfg, Func<string, JsonElement, Task<string>> exec, Action<string> onTool, CancellationToken ct)
    {
        string model = string.IsNullOrWhiteSpace(cfg.Model) ? "claude-sonnet-5-6" : cfg.Model.Trim();
        var messages = new JsonArray();
        foreach (var (role, text) in _history)
            messages.Add(new JsonObject { ["role"] = role, ["content"] = text });

        for (int step = 0; step < 10; step++)
        {
            string eff = (cfg.ReasoningEffort ?? "auto").Trim().ToLowerInvariant();
            int budget = eff switch { "low" => 2048, "medium" => 6144, "high" => 12288, "xhigh" => 24576, _ => 0 };
            var body = new JsonObject
            {
                ["model"] = model,
                ["max_tokens"] = budget > 0 ? budget + 4096 : 4096,
                ["system"] = SystemPrompt,
                ["messages"] = JsonNode.Parse(messages.ToJsonString()),
                ["tools"] = BuildClaudeTools()
            };
            if (budget > 0)
            {
                body["thinking"] = new JsonObject { ["type"] = "enabled", ["budget_tokens"] = budget };
            }

            using var req = new HttpRequestMessage(HttpMethod.Post, "https://api.anthropic.com/v1/messages");
            req.Headers.Add("x-api-key", cfg.ApiKey.Trim());
            req.Headers.Add("anthropic-version", "2023-06-01");
            req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");

            using var resp = await Http.SendAsync(req, ct);
            string raw = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode) throw new InvalidOperationException($"Claude lỗi ({(int)resp.StatusCode}): {raw}");

            using var jd = JsonDocument.Parse(raw);
            var contentArr = jd.RootElement.GetProperty("content");
            messages.Add(new JsonObject { ["role"] = "assistant", ["content"] = JsonNode.Parse(contentArr.GetRawText()) });

            var calls = new List<(string Id, string Name, JsonElement Input)>();
            var texts = new List<string>();
            foreach (var blk in contentArr.EnumerateArray())
            {
                string type = blk.GetProperty("type").GetString() ?? "";
                if (type == "tool_use")
                    calls.Add((blk.GetProperty("id").GetString() ?? "", blk.GetProperty("name").GetString() ?? "", blk.GetProperty("input").Clone()));
                else if (type == "text")
                    texts.Add(blk.GetProperty("text").GetString() ?? "");
            }

            if (calls.Count == 0)
                return string.Join("\n", texts).Trim();

            var toolResults = new JsonArray();
            foreach (var (id, name, input) in calls)
            {
                onTool?.Invoke($"⚙ {name}");
                string resultJson = await exec(name, input);
                toolResults.Add(new JsonObject
                {
                    ["type"] = "tool_result",
                    ["tool_use_id"] = id,
                    ["content"] = resultJson
                });
            }
            messages.Add(new JsonObject { ["role"] = "user", ["content"] = toolResults });
        }
        return "Đã thực thi xong các thao tác trên bản vẽ.";
    }

    // ==================== 3. OPENAI / CODEX / LOCAL ====================
    async Task<string> RunOpenAiAsync(AiChatSettings cfg, Func<string, JsonElement, Task<string>> exec, Action<string> onTool, CancellationToken ct)
    {
        string baseUrl = cfg.Provider == AiProvider.LocalOpenAI
            ? (string.IsNullOrWhiteSpace(cfg.CustomEndpoint) ? "http://localhost:11434/v1" : cfg.CustomEndpoint.Trim().TrimEnd('/'))
            : "https://api.openai.com/v1";
        string model = string.IsNullOrWhiteSpace(cfg.Model) ? (cfg.Provider == AiProvider.LocalOpenAI ? "qwen3:14b" : "gpt-6.3-astra") : cfg.Model.Trim();

        var messages = new JsonArray { new JsonObject { ["role"] = "system", ["content"] = SystemPrompt } };
        foreach (var (role, text) in _history)
            messages.Add(new JsonObject { ["role"] = role, ["content"] = text });

        for (int step = 0; step < 10; step++)
        {
            var body = new JsonObject
            {
                ["model"] = model,
                ["messages"] = JsonNode.Parse(messages.ToJsonString()),
                ["tools"] = BuildOpenAiTools()
            };
            string eff = (cfg.ReasoningEffort ?? "auto").Trim().ToLowerInvariant();
            if (cfg.Provider == AiProvider.OpenAI && eff is "low" or "medium" or "high" or "xhigh")
                body["reasoning_effort"] = eff;

            using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/chat/completions");
            if (!string.IsNullOrWhiteSpace(cfg.ApiKey))
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.ApiKey.Trim());
            req.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");

            using var resp = await Http.SendAsync(req, ct);
            string raw = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode) throw new InvalidOperationException($"OpenAI/Codex lỗi ({(int)resp.StatusCode}): {raw}");

            using var jd = JsonDocument.Parse(raw);
            var msg = jd.RootElement.GetProperty("choices")[0].GetProperty("message");
            messages.Add(JsonNode.Parse(msg.GetRawText()));

            if (!msg.TryGetProperty("tool_calls", out var tcArr) || tcArr.ValueKind != JsonValueKind.Array || tcArr.GetArrayLength() == 0)
                return msg.TryGetProperty("content", out var c) ? (c.GetString() ?? "").Trim() : "";

            foreach (var tc in tcArr.EnumerateArray())
            {
                string id = tc.GetProperty("id").GetString() ?? "";
                var fn = tc.GetProperty("function");
                string name = fn.GetProperty("name").GetString() ?? "";
                string argStr = fn.TryGetProperty("arguments", out var aEl) ? aEl.GetString() ?? "{}" : "{}";
                using var argDoc = JsonDocument.Parse(string.IsNullOrWhiteSpace(argStr) ? "{}" : argStr);

                onTool?.Invoke($"⚙ {name}");
                string resultJson = await exec(name, argDoc.RootElement);
                messages.Add(new JsonObject
                {
                    ["role"] = "tool",
                    ["tool_call_id"] = id,
                    ["content"] = resultJson
                });
            }
        }
        return "Đã thực thi xong các thao tác trên bản vẽ.";
    }

    // ==================== ĐỊNH NGHĨA CÔNG CỤ CHUNG ====================
    static (string Name, string Desc, string SchemaJson)[] ToolSpecs => new[]
    {
        ("get_status", "Xem thông tin bản vẽ đang mở (tên, định dạng, số đối tượng, hệ tọa độ VN2000).", """{"type":"object","properties":{}}"""),
        ("list_layers", "Liệt kê tất cả các lớp (Layers) hiện có.", """{"type":"object","properties":{}}"""),
        ("create_layer", "Tạo mới hoặc chọn lớp (Layer).", """{"type":"object","properties":{"name":{"type":"string"},"color":{"type":"string"},"setCurrent":{"type":"boolean"}},"required":["name"]}"""),
        ("list_entities", "Xem danh sách các đối tượng trên bản vẽ.", """{"type":"object","properties":{"layer":{"type":"string"},"limit":{"type":"number"}}}"""),
        ("draw_line", "Vẽ đoạn thẳng từ (x1,y1) đến (x2,y2).", """{"type":"object","properties":{"x1":{"type":"number"},"y1":{"type":"number"},"x2":{"type":"number"},"y2":{"type":"number"},"layer":{"type":"string"},"color":{"type":"string"}},"required":["x1","y1","x2","y2"]}"""),
        ("draw_polyline", "Vẽ đa tuyến (Polyline) hở hoặc kín từ danh sách điểm [{x,y}].", """{"type":"object","properties":{"points":{"type":"array","items":{"type":"object","properties":{"x":{"type":"number"},"y":{"type":"number"}}}},"closed":{"type":"boolean"},"layer":{"type":"string"},"color":{"type":"string"}},"required":["points"]}"""),
        ("draw_circle", "Vẽ đường tròn tâm (x,y), bán kính radius.", """{"type":"object","properties":{"x":{"type":"number"},"y":{"type":"number"},"radius":{"type":"number"},"layer":{"type":"string"},"color":{"type":"string"}},"required":["x","y","radius"]}"""),
        ("draw_text", "Chèn văn bản tại (x,y).", """{"type":"object","properties":{"x":{"type":"number"},"y":{"type":"number"},"text":{"type":"string"},"height":{"type":"number"},"rotation":{"type":"number"},"font":{"type":"string"},"layer":{"type":"string"},"color":{"type":"string"}},"required":["x","y","text"]}"""),
        ("insert_benchmark", "Chèn mốc trắc địa tại tọa độ X(Bắc), Y(Đông) kèm tên mốc.", """{"type":"object","properties":{"x_north":{"type":"number"},"y_east":{"type":"number"},"name":{"type":"string"},"size":{"type":"number"}},"required":["x_north","y_east","name"]}"""),
        ("zoom_extents", "Phóng vừa toàn bộ bản vẽ (Zoom Extents).", """{"type":"object","properties":{}}"""),
        ("run_command", "Chạy lệnh dòng lệnh CAD (VD: ZE, PURGE, LAYUNISO).", """{"type":"object","properties":{"command":{"type":"string"}},"required":["command"]}"""),
        ("convert_coordinate", "Chuyển tọa độ VN2000 (63 tỉnh) <-> WGS84.", """{"type":"object","properties":{"direction":{"type":"string"},"province":{"type":"string"},"k0":{"type":"number"},"x_north":{"type":"number"},"y_east":{"type":"number"},"lat":{"type":"number"},"lon":{"type":"number"}},"required":["direction","province"]}"""),
        ("save_file", "Lưu bản vẽ hiện tại ra DWG/DXF theo phiên bản tùy chọn (AC1009..AC1032).", """{"type":"object","properties":{"path":{"type":"string"},"version":{"type":"string"}}}"""),
        ("export_kml", "Xuất bản vẽ hiện tại ra tệp KML/KMZ/GPX.", """{"type":"object","properties":{"path":{"type":"string"}},"required":["path"]}"""),
        ("add_custom_tool", "Tự viết và lưu thêm công cụ/plugin mới vào thư mục Plugins của AnCAD.", """{"type":"object","properties":{"name":{"type":"string"},"description":{"type":"string"},"author":{"type":"string"},"steps":{"type":"array","items":{"type":"object"}}},"required":["name","steps"]}"""),
        ("run_custom_tool", "Chạy một plugin tùy chỉnh trong thư mục Plugins.", """{"type":"object","properties":{"name":{"type":"string"}},"required":["name"]}"""),
        ("build_update_zip", "Xuất trực tiếp gói cập nhật .zip ra Desktop (targetEdition: standard | ai_mcp | both).", """{"type":"object","properties":{"targetEdition":{"type":"string"},"changelog":{"type":"string"}}}""")
    };

    static JsonArray BuildGeminiTools()
    {
        var arr = new JsonArray();
        foreach (var (name, desc, schema) in ToolSpecs)
            arr.Add(new JsonObject { ["name"] = name, ["description"] = desc, ["parameters"] = JsonNode.Parse(schema) });
        return arr;
    }

    static JsonArray BuildClaudeTools()
    {
        var arr = new JsonArray();
        foreach (var (name, desc, schema) in ToolSpecs)
            arr.Add(new JsonObject { ["name"] = name, ["description"] = desc, ["input_schema"] = JsonNode.Parse(schema) });
        return arr;
    }

    static JsonArray BuildOpenAiTools()
    {
        var arr = new JsonArray();
        foreach (var (name, desc, schema) in ToolSpecs)
            arr.Add(new JsonObject
            {
                ["type"] = "function",
                ["function"] = new JsonObject { ["name"] = name, ["description"] = desc, ["parameters"] = JsonNode.Parse(schema) }
            });
        return arr;
    }
}
