using System.Windows;
using System.Windows.Controls;

namespace AnCad.Dialogs;

/// <summary>Hộp thoại nhập liệu nhanh nhiều trường (dùng cho lệnh Văn bản, Chèn mốc...).</summary>
public sealed class InputFieldsDialog : Window
{
    readonly List<TextBox> _boxes = new();
    public string[] Values { get; private set; }

    public InputFieldsDialog(string title, string[] labels, string[] defaults)
    {
        Title = title;
        Width = 380;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = (System.Windows.Media.Brush)Application.Current.FindResource("BgMain");
        Foreground = (System.Windows.Media.Brush)Application.Current.FindResource("FgMain");

        var root = new StackPanel { Margin = new Thickness(14) };
        for (int i = 0; i < labels.Length; i++)
        {
            root.Children.Add(new TextBlock { Text = labels[i], Margin = new Thickness(0, 0, 0, 4) });
            var tb = new TextBox { Text = i < defaults.Length ? defaults[i] : "", Margin = new Thickness(0, 0, 0, 10) };
            _boxes.Add(tb);
            root.Children.Add(tb);
        }

        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0) };
        var cancel = new Button { Content = "Hủy", Width = 80, Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
        var ok = new Button { Content = "Đồng ý", Width = 96, IsDefault = true };
        ok.Click += (_, _) => { Values = _boxes.Select(b => b.Text).ToArray(); DialogResult = true; Close(); };
        btns.Children.Add(cancel);
        btns.Children.Add(ok);
        root.Children.Add(btns);
        Content = root;

        Loaded += (_, _) => { if (_boxes.Count > 0) { _boxes[0].Focus(); _boxes[0].SelectAll(); } };
    }

    public static string[] Ask(Window owner, string title, string[] labels, string[] defaults)
    {
        var dlg = new InputFieldsDialog(title, labels, defaults) { Owner = owner };
        return dlg.ShowDialog() == true ? dlg.Values : null;
    }
}
