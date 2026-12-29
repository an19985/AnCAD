using System.Windows;
using System.Windows.Controls;
using AnCad.Controls;
using AnCad.Model;

namespace AnCad.Dialogs;

/// <summary>Hộp thoại Tìm kiếm & Thay thế văn bản trên bản vẽ (Ctrl+F).</summary>
public sealed class FindTextDialog : Window
{
    readonly CadCanvas _canvas;
    readonly TextBox _tbFind, _tbReplace;
    readonly TextBlock _tbInfo;

    public FindTextDialog(CadCanvas canvas)
    {
        _canvas = canvas;
        Title = "Tìm kiếm & Thay thế văn bản (Find / Replace)";
        Width = 430;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (System.Windows.Media.Brush)Application.Current.FindResource("BgMain");
        Foreground = (System.Windows.Media.Brush)Application.Current.FindResource("FgMain");

        var root = new StackPanel { Margin = new Thickness(14) };
        root.Children.Add(new TextBlock { Text = "Nội dung cần tìm:", Margin = new Thickness(0, 0, 0, 4) });
        _tbFind = new TextBox { Margin = new Thickness(0, 0, 0, 10) };
        root.Children.Add(_tbFind);

        root.Children.Add(new TextBlock { Text = "Thay thế bằng (tùy chọn):", Margin = new Thickness(0, 0, 0, 4) });
        _tbReplace = new TextBox { Margin = new Thickness(0, 0, 0, 10) };
        root.Children.Add(_tbReplace);

        _tbInfo = new TextBlock { Text = "", Foreground = (System.Windows.Media.Brush)Application.Current.FindResource("FgMuted"), Margin = new Thickness(0, 0, 0, 10) };
        root.Children.Add(_tbInfo);

        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var bFind = new Button { Content = "Tìm & Phóng tới", Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
        var bRep = new Button { Content = "Thay thế tất cả", Margin = new Thickness(0, 0, 8, 0) };
        var bClose = new Button { Content = "Đóng", Width = 75, IsCancel = true };
        bFind.Click += OnFind;
        bRep.Click += OnReplaceAll;
        btns.Children.Add(bFind);
        btns.Children.Add(bRep);
        btns.Children.Add(bClose);
        root.Children.Add(btns);
        Content = root;
        Loaded += (_, _) => _tbFind.Focus();
    }

    void OnFind(object sender, RoutedEventArgs e)
    {
        string q = _tbFind.Text.Trim();
        if (string.IsNullOrEmpty(q)) return;
        var matches = _canvas.Doc.Entities.OfType<TextEnt>()
            .Where(t => _canvas.Doc.IsVisible(t) && (t.Text.Contains(q, StringComparison.OrdinalIgnoreCase)
                || Services.VnFontHelper.DecodeDisplayText(t.Text, t.FontName).Contains(q, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        if (matches.Count == 0) { _tbInfo.Text = "Không tìm thấy văn bản khớp."; return; }

        _canvas.SetSelection(matches);
        var b = matches[0].Bounds;
        b.Inflate(Math.Max(10, b.Width * 2), Math.Max(10, b.Height * 4));
        _canvas.ZoomToRect(b);
        _tbInfo.Text = $"Tìm thấy {matches.Count} văn bản (đã chọn tất cả và phóng tới kết quả đầu tiên).";
    }

    void OnReplaceAll(object sender, RoutedEventArgs e)
    {
        string q = _tbFind.Text;
        if (string.IsNullOrEmpty(q)) return;
        string rep = _tbReplace.Text ?? "";
        var matches = _canvas.Doc.Entities.OfType<TextEnt>()
            .Where(t => t.Text.Contains(q, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (matches.Count == 0) { _tbInfo.Text = "Không tìm thấy văn bản để thay thế."; return; }

        _canvas.Doc.BeginChange();
        foreach (var t in matches)
        {
            t.Text = t.Text.Replace(q, rep, StringComparison.OrdinalIgnoreCase);
            t.InvalidateBounds();
        }
        _canvas.Doc.EndChange();
        _tbInfo.Text = $"Đã thay thế xong {matches.Count} đối tượng văn bản.";
    }
}
