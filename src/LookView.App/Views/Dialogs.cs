using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using LookView.Core;

namespace LookView.App.Views;

/// <summary>Small self-drawn modal dialogs sharing the main window's dark chrome (no OS title bar, consistent style).</summary>
internal static class Dialogs
{
    public static readonly IBrush Bg = new SolidColorBrush(Color.Parse("#15181E"));
    public static readonly IBrush Fg = new SolidColorBrush(Color.Parse("#E7E9EE"));
    public static readonly IBrush Muted = new SolidColorBrush(Color.Parse("#9AA3B2"));
    public static readonly IBrush OkBrush = new SolidColorBrush(Color.Parse("#7BD88F"));
    public static readonly IBrush ErrBrush = new SolidColorBrush(Color.Parse("#E8737A"));
    public static readonly IBrush AccentBrush = new SolidColorBrush(Color.Parse("#7BAEFF"));
    public const string UiFont = "Microsoft YaHei UI, Segoe UI, Arial";

    /// <summary>Creates a borderless dark window with a draggable title bar and a close button; content goes into <paramref name="body"/>.</summary>
    public static Window CreateChromeWindow(string title, double width, double height, out ContentControl body)
    {
        var win = new Window
        {
            Title = title,
            Width = width,
            Height = height,
            CanResize = false,
            ShowInTaskbar = false,
            SystemDecorations = SystemDecorations.None,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Bg,
            Foreground = Fg,
            FontFamily = new FontFamily(UiFont),
        };

        var titleText = new TextBlock
        {
            Text = title,
            FontSize = 12.5,
            Foreground = new SolidColorBrush(Color.Parse("#C9CED8")),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(14, 0, 0, 0),
        };
        var close = new Button
        {
            Content = "✕",
            Classes = { "chrome", "close" },
            Width = 42,
            Height = 32,
            FontSize = 12,
            Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
        };
        close.Click += (_, _) => win.Close();

        var bar = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Background = new SolidColorBrush(Color.Parse("#101318")),
            Height = 32,
        };
        bar.Children.Add(titleText);
        Grid.SetColumn(close, 1);
        bar.Children.Add(close);
        bar.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(win).Properties.IsLeftButtonPressed && e.ClickCount == 1) win.BeginMoveDrag(e);
        };

        body = new ContentControl();
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*") };
        grid.Children.Add(bar);
        Grid.SetRow(body, 1);
        grid.Children.Add(body);
        win.Content = new Border
        {
            BorderBrush = new SolidColorBrush(Color.Parse("#2E3542")),
            BorderThickness = new Thickness(1),
            Child = grid,
        };
        return win;
    }

    /// <summary>Single-line text prompt with optional live validation (invalid input shows a red hint and disables 确定).</summary>
    public static async Task<string?> PromptAsync(Window owner, string title, string message, string initialText, string hint = "",
        Func<string, string?>? validate = null)
    {
        string? result = null;
        var box = CreateChromeWindow(title, 460, 0, out var body);
        box.SizeToContent = SizeToContent.Height;

        var input = new TextBox
        {
            Text = initialText,
            Margin = new Thickness(0, 10, 0, 0),
            FontSize = 13,
            MinHeight = 34,
        };
        var errorText = new TextBlock
        {
            Foreground = ErrBrush,
            FontSize = 11.5,
            Margin = new Thickness(0, 6, 0, 0),
            TextWrapping = TextWrapping.Wrap,
            IsVisible = false,
        };
        var ok = new Button { Content = Loc.T("common.ok"), Classes = { "primary" }, IsDefault = true };
        var cancel = new Button { Content = Loc.T("common.cancel"), Classes = { "secondary" }, Margin = new Thickness(8, 0, 0, 0) };

        void Revalidate()
        {
            if (validate is null) return;
            var err = validate(input.Text ?? "");
            errorText.Text = err ?? "";
            errorText.IsVisible = !string.IsNullOrEmpty(err);
            ok.IsEnabled = string.IsNullOrEmpty(err);
        }

        void Accept()
        {
            if (!ok.IsEnabled) return;
            result = input.Text ?? "";
            box.Close();
        }

        input.TextChanged += (_, _) => Revalidate();
        input.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Accept(); e.Handled = true; }
        };
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { box.Close(); e.Handled = true; }
        };
        ok.Click += (_, _) => Accept();
        cancel.Click += (_, _) => box.Close();

        var panel = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
        panel.Children.Add(new TextBlock { Text = message, Foreground = Fg, FontSize = 13.5, TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrEmpty(hint))
            panel.Children.Add(new TextBlock { Text = hint, Foreground = Muted, FontSize = 11.5, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(input);
        panel.Children.Add(errorText);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        panel.Children.Add(buttons);
        body.Content = panel;

        box.Opened += (_, _) =>
        {
            input.Focus();
            input.SelectAll();
            Revalidate();
        };

        await box.ShowDialog(owner);
        return result;
    }

    /// <summary>Two-button confirmation with an optional "don't ask again" checkbox.</summary>
    public static async Task<(bool Ok, bool DontAskAgain)> ConfirmAsync(Window owner, string title, string message,
        string okText, string? cancelText = null, string? hint = null, string? checkText = null)
    {
        cancelText ??= Loc.T("common.cancel");
        bool ok = false, dontAsk = false;
        var box = CreateChromeWindow(title, 440, 0, out var body);
        box.SizeToContent = SizeToContent.Height;

        var check = new CheckBox
        {
            Content = checkText,
            IsVisible = checkText is not null,
            Foreground = Muted,
            FontSize = 12,
            Margin = new Thickness(0, 12, 0, 0),
            Padding = new Thickness(4, 0, 0, 0),
        };
        var okBtn = new Button { Content = okText, Classes = { "primary" }, IsDefault = true };
        var cancelBtn = new Button { Content = cancelText, Classes = { "secondary" }, IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        okBtn.Click += (_, _) => { ok = true; dontAsk = check.IsChecked == true; box.Close(); };
        cancelBtn.Click += (_, _) => box.Close();
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { box.Close(); e.Handled = true; }
        };

        var panel = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
        panel.Children.Add(new TextBlock { Text = message, Foreground = Fg, FontSize = 13.5, TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrEmpty(hint))
            panel.Children.Add(new TextBlock { Text = hint, Foreground = Muted, FontSize = 11.5, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(check);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        buttons.Children.Add(cancelBtn);
        buttons.Children.Add(okBtn);
        panel.Children.Add(buttons);
        body.Content = panel;

        box.Opened += (_, _) => okBtn.Focus();
        await box.ShowDialog(owner);
        return (ok, dontAsk);
    }

    public static async Task ShowMessageAsync(Window owner, string title, string heading, string body, double width = 520, double height = 480)
    {
        var box = CreateChromeWindow(title, width, height, out var content);
        var panel = new StackPanel { Margin = new Thickness(24, 18, 24, 0) };
        panel.Children.Add(new TextBlock { Text = heading, Foreground = Fg, FontSize = 17, FontWeight = FontWeight.SemiBold });
        var scroll = new ScrollViewer
        {
            Margin = new Thickness(0, 12, 0, 0),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = new SelectableTextBlock
            {
                Text = body,
                Foreground = new SolidColorBrush(Color.Parse("#C9D0DC")),
                FontSize = 12.5,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 21,
            },
        };
        var grid = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto") };
        grid.Children.Add(panel);
        Grid.SetRow(scroll, 1);
        grid.Children.Add(scroll);
        var ok = new Button { Content = Loc.T("common.close"), Classes = { "primary" }, HorizontalAlignment = HorizontalAlignment.Right, IsDefault = true, IsCancel = true };
        ok.Click += (_, _) => box.Close();
        Grid.SetRow(ok, 2);
        ok.Margin = new Thickness(24, 14, 24, 18);
        grid.Children.Add(ok);
        content.Content = grid;
        box.KeyDown += (_, e) =>
        {
            if (e.Key is Key.Escape or Key.Enter) { box.Close(); e.Handled = true; }
        };
        await box.ShowDialog(owner);
    }
}
