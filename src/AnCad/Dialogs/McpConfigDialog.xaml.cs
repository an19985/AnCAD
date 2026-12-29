using System.IO;
using System.Windows;
using AnCad.Mcp;

namespace AnCad.Dialogs;

public partial class McpConfigDialog : Window
{
    readonly bool _running;

    public McpConfigDialog(bool bridgeRunning)
    {
        InitializeComponent();
        _running = bridgeRunning;
        TbBridgeStatus.Text = bridgeRunning
            ? $"Đang lắng nghe tại http://127.0.0.1:{LocalBridgeServer.DefaultPort}/ (Sẵn sàng kết nối AI)"
            : "Cầu nối MCP đang tắt — vui lòng bật lại từ tab AI & MCP.";
        UpdateJson();
    }

    void OnClientChanged(object sender, RoutedEventArgs e) => UpdateJson();

    void UpdateJson()
    {
        if (TbJson == null) return;
        string mcpExe = Path.Combine(AppContext.BaseDirectory, "AnCadMcp.exe").Replace("\\", "\\\\");

        if (RbCodex.IsChecked == true)
        {
            TbConfigHint.Text = "Dán vào ~/.codex/config.toml (OpenAI Codex CLI) hoặc cấu hình MCP của ChatGPT:";
            TbJson.Text =
                $"[mcp_servers.ancad]\n" +
                $"command = \"{mcpExe.Replace("\\\\", "/")}\"\n" +
                $"args = []\n" +
                $"env = {{ ANCAD_BRIDGE_URL = \"http://127.0.0.1:{LocalBridgeServer.DefaultPort}/\" }}\n";
        }
        else if (RbAntigravity.IsChecked == true)
        {
            TbConfigHint.Text = "Dán vào ~/.gemini/antigravity/mcp_config.json (Antigravity / Gemini):";
            TbJson.Text =
                "{\n" +
                "  \"mcpServers\": {\n" +
                "    \"ancad\": {\n" +
                $"      \"command\": \"{mcpExe}\",\n" +
                "      \"args\": [],\n" +
                "      \"env\": {\n" +
                $"        \"ANCAD_BRIDGE_URL\": \"http://127.0.0.1:{LocalBridgeServer.DefaultPort}/\"\n" +
                "      }\n" +
                "    }\n" +
                "  }\n" +
                "}";
        }
        else
        {
            TbConfigHint.Text = "Dán vào %APPDATA%\\Claude\\claude_desktop_config.json (Claude Desktop):";
            TbJson.Text =
                "{\n" +
                "  \"mcpServers\": {\n" +
                "    \"ancad\": {\n" +
                $"      \"command\": \"{mcpExe}\",\n" +
                "      \"args\": [],\n" +
                "      \"env\": {\n" +
                $"        \"ANCAD_BRIDGE_URL\": \"http://127.0.0.1:{LocalBridgeServer.DefaultPort}/\"\n" +
                "      }\n" +
                "    }\n" +
                "  }\n" +
                "}";
        }
    }

    void OnCopyConfig(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText(TbJson.Text);
        MessageBox.Show(this, "Đã sao chép cấu hình MCP vào Clipboard!", "Đã sao chép", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    void OnExportUpdateZip(object sender, RoutedEventArgs e)
    {
        try
        {
            string zip = PluginUpdateService.CreateUpdateZip();
            MessageBox.Show(this, $"Đã xuất gói cập nhật trực tiếp ra máy tính:\n{zip}", "Hoàn tất", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Lỗi tạo gói cập nhật:\n" + ex.Message, "Lỗi", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
