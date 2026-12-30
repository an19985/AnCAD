using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AnCad.Mcp;

namespace AnCad.Controls;

public partial class AiChatPanel : UserControl
{
    readonly AiAgentService _agent = new();
    AiChatSettings _settings;
    bool _ready;
    bool _busy;

    /// <summary>Hàm thực thi trực tiếp công cụ trên AnCAD LocalBridgeServer.</summary>
    public Func<string, JsonElement, Task<string>> ExecuteToolAsync { get; set; }
    public event Action CloseRequested;

    static readonly Dictionary<AiProvider, string[]> ModelPresets = new()
    {
        [AiProvider.Gemini] = new[]
        {
            "gemini-helium",
            "gemini-4-neon",
            "gemini-4-carbon",
            "gemini-4-hydrogen",
            "gemini-3.8-flash",
            "gemini-3.5-flash-lite"
        },
        [AiProvider.Claude] = new[]
        {
            "claude-sonnet-5-6",
            "claude-opus-5-6",
            "claude-fable-5-2",
            "claude-haiku-5-5"
        },
        [AiProvider.OpenAI] = new[]
        {
            "gpt-6.3-astra",
            "gpt-6.2-sol",
            "gpt-6.2-astra",
            "gpt-6.1-terra",
            "gpt-6-luna"
        },
        [AiProvider.LocalOpenAI] = new[]
        {
            "qwen3:14b",
            "deepseek-r1:14b",
            "llama4:latest"
        }
    };

    public AiChatPanel()
    {
        InitializeComponent();
        _settings = AiChatSettings.Load();
        CbProvider.SelectedIndex = (int)_settings.Provider;
        PopulateModels(_settings.Provider, _settings.Model);
        SelectReasoning(_settings.ReasoningEffort);
        PbApiKey.Password = _settings.ApiKey;
        TbEndpoint.Text = _settings.CustomEndpoint;
        RowEndpoint.Visibility = _settings.Provider == AiProvider.LocalOpenAI ? Visibility.Visible : Visibility.Collapsed;
        TbActiveProvider.Text = $" ({_settings.Provider})";
        if (!string.IsNullOrWhiteSpace(_settings.ApiKey) || _settings.Provider == AiProvider.LocalOpenAI)
            SettingsBox.Visibility = Visibility.Collapsed;
        _ready = true;

        AddBubble("AI", "Xin chào! Hãy chọn AI (Gemini 4 / Claude 5.6 / GPT-6.3 / Local) và mức suy luận ở biểu tượng ⚙ rồi nhập yêu cầu — tôi sẽ thực thi ngay lập tức trên bản vẽ này.", isUser: false);
    }

    void SelectReasoning(string eff)
    {
        string target = string.IsNullOrWhiteSpace(eff) ? "medium" : eff.Trim().ToLowerInvariant();
        foreach (ComboBoxItem item in CbReasoning.Items)
        {
            if (string.Equals(item.Tag as string, target, StringComparison.OrdinalIgnoreCase))
            {
                CbReasoning.SelectedItem = item;
                return;
            }
        }
        CbReasoning.SelectedIndex = 2;
    }

    string SelectedReasoningTag() => (CbReasoning.SelectedItem as ComboBoxItem)?.Tag as string ?? "medium";

    void PopulateModels(AiProvider provider, string preferred = null)
    {
        CbModel.Items.Clear();
        var list = ModelPresets[provider];
        foreach (var m in list) CbModel.Items.Add(m);
        string target = !string.IsNullOrWhiteSpace(preferred) ? preferred : list[0];
        if (!list.Contains(target)) CbModel.Items.Insert(0, target);
        CbModel.SelectedItem = target;
        CbModel.Text = target;
    }

    void OnToggleSettings(object sender, RoutedEventArgs e)
    {
        SettingsBox.Visibility = SettingsBox.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
    }

    void OnClosePanel(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();

    void OnProviderChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_ready) return;
        var p = (AiProvider)Math.Clamp(CbProvider.SelectedIndex, 0, 3);
        RowEndpoint.Visibility = p == AiProvider.LocalOpenAI ? Visibility.Visible : Visibility.Collapsed;
        PopulateModels(p);
        TbActiveProvider.Text = $" ({p})";
    }

    void OnSaveSettings(object sender, RoutedEventArgs e)
    {
        _settings.Provider = (AiProvider)Math.Clamp(CbProvider.SelectedIndex, 0, 3);
        _settings.Model = CbModel.Text.Trim();
        _settings.ReasoningEffort = SelectedReasoningTag();
        _settings.ApiKey = PbApiKey.Password.Trim();
        _settings.CustomEndpoint = TbEndpoint.Text.Trim();
        _settings.Save();
        TbActiveProvider.Text = $" ({_settings.Provider})";
        SettingsBox.Visibility = Visibility.Collapsed;
    }

    void OnClearChat(object sender, RoutedEventArgs e)
    {
        _agent.ClearHistory();
        MsgStack.Children.Clear();
        AddBubble("AI", "Đã xóa lịch sử trò chuyện. Hãy nhập lệnh mới để tôi thực thi trên bản vẽ.", isUser: false);
    }

    void OnInputKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            e.Handled = true;
            SendMessage();
        }
    }

    void OnSendClick(object sender, RoutedEventArgs e) => SendMessage();

    async void SendMessage()
    {
        if (_busy) return;
        string text = TbInput.Text.Trim();
        if (string.IsNullOrEmpty(text)) return;

        // Cập nhật cài đặt mới nhất nếu bảng cài đặt đang mở
        _settings.Provider = (AiProvider)Math.Clamp(CbProvider.SelectedIndex, 0, 3);
        _settings.Model = CbModel.Text.Trim();
        _settings.ReasoningEffort = SelectedReasoningTag();
        _settings.ApiKey = PbApiKey.Password.Trim();
        _settings.CustomEndpoint = TbEndpoint.Text.Trim();
        _settings.Save();

        TbInput.Clear();
        AddBubble("Bạn", text, isUser: true);

        _busy = true;
        BtnSend.IsEnabled = false;
        BtnSend.Content = "...";

        try
        {
            string reply = await _agent.SendAsync(
                _settings,
                text,
                async (toolName, args) =>
                {
                    if (ExecuteToolAsync == null) return "{\"error\":\"Bridge not connected\"}";
                    return await ExecuteToolAsync(toolName, args);
                },
                activity => Dispatcher.Invoke(() => AddToolBadge(activity)));

            AddBubble(_settings.Provider.ToString(), string.IsNullOrWhiteSpace(reply) ? "Đã thực thi xong trên bản vẽ." : reply, isUser: false);
        }
        catch (Exception ex)
        {
            AddBubble("Lỗi", ex.Message, isUser: false, isError: true);
            if (ex.Message.Contains("API Key")) SettingsBox.Visibility = Visibility.Visible;
        }
        finally
        {
            _busy = false;
            BtnSend.IsEnabled = true;
            BtnSend.Content = "Gửi";
        }
    }

    void AddBubble(string sender, string text, bool isUser, bool isError = false)
    {
        var bg = isError ? Color.FromRgb(0x4A, 0x26, 0x2B)
               : isUser ? Color.FromRgb(0x2D, 0x46, 0x6B)
               : Color.FromRgb(0x2F, 0x36, 0x44);

        var bd = new Border
        {
            Background = new SolidColorBrush(bg),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(9, 6, 9, 6),
            Margin = isUser ? new Thickness(28, 0, 0, 8) : new Thickness(0, 0, 18, 8)
        };
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock
        {
            Text = sender,
            FontSize = 10.5,
            FontWeight = FontWeights.Bold,
            Foreground = isUser ? new SolidColorBrush(Color.FromRgb(0x8E, 0xC0, 0xFF))
                       : isError ? new SolidColorBrush(Color.FromRgb(0xFF, 0x8A, 0x8A))
                       : new SolidColorBrush(Color.FromRgb(0x5B, 0xD6, 0x7D)),
            Margin = new Thickness(0, 0, 0, 2)
        });
        sp.Children.Add(new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Foreground = new SolidColorBrush(Color.FromRgb(0xE6, 0xEA, 0xF2))
        });
        bd.Child = sp;
        MsgStack.Children.Add(bd);
        ChatScroll.ScrollToEnd();
    }

    void AddToolBadge(string text)
    {
        var bd = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x21, 0x33, 0x29)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x3B, 0x7A, 0x54)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(7, 3, 7, 3),
            Margin = new Thickness(0, 0, 24, 5),
            HorizontalAlignment = HorizontalAlignment.Left
        };
        bd.Child = new TextBlock
        {
            Text = text,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 11,
            Foreground = new SolidColorBrush(Color.FromRgb(0x7E, 0xE7, 0x87))
        };
        MsgStack.Children.Add(bd);
        ChatScroll.ScrollToEnd();
    }
}
