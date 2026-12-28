using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace LookView.App.Views;

/// <summary>Small self-drawn modal dialogs (dark, no OS message box styling).</summary>
internal static class Dialogs
{
    private static readonly IBrush Bg = new SolidColorBrush(Color.Parse("#15181E"));
    private static readonly IBrush Fg = new SolidColorBrush(Color.Parse("#E7E9EE"));
    private static readonly IBrush Muted = new SolidColorBrush(Color.Parse("#9AA3B2"));

    public static async Task<string?> PromptAsync(Window owner, string title, string message, string initialText, string hint = "")
    {
        string? result = null;
        var box = CreateBox(title, 440, 214);
        var boxInput = new TextBox
        {
            Text = initialText,
            Margin = new Thickness(0, 10, 0, 0),
            FontSize = 13,
            MinHeight = 34,
        };
        boxInput.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                result = boxInput.Text ?? "";
                box.Close();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                box.Close();
                e.Handled = true;
            }
        };

        var ok = new Button { Content = "确定", Classes = { "primary" }, IsDefault = true };
        var cancel = new Button { Content = "取消", Classes = { "secondary" }, IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        ok.Click += (_, _) => { result = boxInput.Text ?? ""; box.Close(); };
        cancel.Click += (_, _) => box.Close();

        var panel = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
        panel.Children.Add(new TextBlock { Text = message, Foreground = Fg, FontSize = 13.5, TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrEmpty(hint))
            panel.Children.Add(new TextBlock { Text = hint, Foreground = Muted, FontSize = 11.5, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(boxInput);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        panel.Children.Add(buttons);
        box.Content = panel;

        box.Opened += (_, _) =>
        {
            boxInput.Focus();
            if (!string.IsNullOrEmpty(initialText))
            {
                var dot = initialText.LastIndexOf('.');
                if (dot > 0) boxInput.SelectionStart = 0; // select whole name (keep extension visible)
                boxInput.SelectAll();
            }
        };

        await box.ShowDialog(owner);
        return result;
    }

    public static async Task ShowMessageAsync(Window owner, string title, string heading, string body, double width = 520, double height = 480)
    {
        var box = CreateBox(title, width, height);
        var panel = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
        panel.Children.Add(new TextBlock { Text = heading, Foreground = Fg, FontSize = 17, FontWeight = FontWeight.SemiBold });
        var scroll = new ScrollViewer
        {
            Margin = new Thickness(0, 12, 0, 0),
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            Content = new TextBlock { Text = body, Foreground = new SolidColorBrush(Color.Parse("#C9D0DC")), FontSize = 13, TextWrapping = TextWrapping.Wrap, LineHeight = 22 },
        };
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        grid.Children.Add(panel);
        Grid.SetRow(scroll, 1);
        grid.Children.Add(scroll);
        var ok = new Button { Content = "关闭", Classes = { "primary" }, HorizontalAlignment = HorizontalAlignment.Right, IsDefault = true, IsCancel = true };
        ok.Click += (_, _) => box.Close();
        Grid.SetRow(ok, 2);
        ok.Margin = new Thickness(24, 0, 24, 18);
        grid.Children.Add(ok);
        box.Content = grid;
        box.KeyDown += (_, e) =>
        {
            if (e.Key is Key.Escape or Key.Enter) { box.Close(); e.Handled = true; }
        };
        await box.ShowDialog(owner);
    }

    private static Window CreateBox(string title, double width, double height) => new()
    {
        Title = title,
        Width = width,
        Height = height,
        CanResize = false,
        ShowInTaskbar = false,
        WindowStartupLocation = WindowStartupLocation.CenterOwner,
        Background = Bg,
        Content = null,
    };
}
