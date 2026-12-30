using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using LookView.Core;

namespace LookView.App.Views;

/// <summary>F1 / ? help window: every shortcut, mouse gesture and behaviour in one glanceable place.</summary>
internal static class ShortcutsDialog
{
    private static readonly IBrush SectionBrush = new SolidColorBrush(Color.Parse("#8E97A6"));
    private static readonly IBrush KeyBrush = new SolidColorBrush(Color.Parse("#9FC1FF"));
    private static readonly IBrush DescBrush = new SolidColorBrush(Color.Parse("#C9D0DC"));
    private static readonly IBrush KeyBg = new SolidColorBrush(Color.Parse("#1B212B"));
    private static readonly IBrush NoteBrush = new SolidColorBrush(Color.Parse("#7C8594"));

    private static (string SectionKey, (string Keys, string DescKey)[] Rows)[] BuildContent() => new[]
    {
        ("sc.sec.nav", new[]
        {
            ("← / →", "sc.nav.prev"),
            ("Home / End", "sc.nav.home"),
            ("Ctrl + O", "sc.nav.open"),
            (Loc.T("btn.folder") + " / Ctrl+Shift+O", "sc.nav.folder"),
            (Loc.T("drop.title"), "sc.nav.drop"),
        }),
        ("sc.sec.zoom", new[]
        {
            (Loc.T("sc.zoom.wheel"), "sc.zoom.wheel"),
            (Loc.T("sc.zoom.pan"), "sc.zoom.pan"),
            (Loc.T("sc.zoom.dbl"), "sc.zoom.dbl"),
            ("0", "sc.zoom.fit"),
            ("1", "sc.zoom.one"),
            ("+ / −", "sc.zoom.plus"),
            ("%", "sc.zoom.pct"),
            ("R", "sc.zoom.rotate"),
            (Loc.T("sc.zoom.space"), "sc.zoom.space"),
        }),
        ("sc.sec.anim", new[]
        {
            ("Space", "sc.anim.space"),
            (Loc.T("sc.anim.status"), "sc.anim.status"),
            (Loc.T("sc.anim.info") + " (I)", "sc.anim.info"),
        }),
        ("sc.sec.cad", new[]
        {
            ("L", "sc.cad.l"),
            (Loc.T("btn.layout"), "sc.cad.layout"),
            (Loc.T("sc.cad.status"), "sc.cad.status"),
        }),
        ("sc.sec.file", new[]
        {
            ("F2", "sc.file.f2"),
            ("Delete", "sc.file.del"),
            ("Ctrl + Shift + C", "sc.file.copy"),
            (Loc.T("info.title"), "sc.file.info"),
        }),
        ("sc.sec.window", new[]
        {
            ("I", "sc.win.i"),
            ("P", "sc.win.p"),
            ("F11", "sc.win.f11"),
            ("Esc", "sc.win.esc"),
            ("F1 / ?", "sc.win.f1"),
            ("Ctrl + ,", "sc.win.settings"),
        }),
    };

    public static async Task ShowAsync(Window owner)
    {
        var box = Dialogs.CreateChromeWindow(Loc.T("sc.title"), 700, 660, out var body);

        var stack = new StackPanel { Margin = new Thickness(24, 16, 24, 10), Spacing = 2 };
        stack.Children.Add(new TextBlock { Text = Loc.T("sc.title"), Foreground = Dialogs.Fg, FontSize = 17, FontWeight = FontWeight.SemiBold });
        stack.Children.Add(new TextBlock
        {
            Text = Loc.T("sc.sub"),
            Foreground = Dialogs.Muted, FontSize = 12, Margin = new Thickness(0, 4, 0, 8), TextWrapping = TextWrapping.Wrap,
        });

        foreach (var (sectionKey, rows) in BuildContent())
        {
            stack.Children.Add(new TextBlock
            {
                Text = Loc.T(sectionKey), Foreground = SectionBrush, FontSize = 12, FontWeight = FontWeight.SemiBold,
                Margin = new Thickness(0, 12, 0, 4),
            });
            foreach (var (keys, descKey) in rows)
            {
                var rowGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("196,*"), Margin = new Thickness(0, 2) };
                var keyText = new TextBlock
                {
                    Text = keys, Foreground = KeyBrush, FontSize = 12, FontFamily = new FontFamily("Consolas, Microsoft YaHei UI, Segoe UI"),
                    Margin = new Thickness(0, 1, 10, 0), TextWrapping = TextWrapping.Wrap,
                };
                var descText = new TextBlock { Text = Loc.T(descKey), Foreground = DescBrush, FontSize = 12.5, TextWrapping = TextWrapping.Wrap };
                Grid.SetColumn(descText, 1);
                rowGrid.Children.Add(keyText);
                rowGrid.Children.Add(descText);
                stack.Children.Add(rowGrid);
            }
        }

        stack.Children.Add(new TextBlock
        {
            Text = Loc.T("sc.hint"),
            Foreground = NoteBrush, FontSize = 11.5, Margin = new Thickness(0, 16, 0, 0), TextWrapping = TextWrapping.Wrap,
        });

        var scroll = new ScrollViewer
        {
            Content = stack,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        var grid = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        grid.Children.Add(scroll);
        var ok = new Button { Content = Loc.T("sc.ok"), Classes = { "primary" }, HorizontalAlignment = HorizontalAlignment.Right, IsDefault = true, IsCancel = true, Margin = new Thickness(24, 10, 24, 16) };
        ok.Click += (_, _) => box.Close();
        Grid.SetRow(ok, 1);
        grid.Children.Add(ok);
        body.Content = grid;
        box.KeyDown += (_, e) =>
        {
            if (e.Key is Key.Escape or Key.Enter or Key.F1) { box.Close(); e.Handled = true; }
        };
        box.Opened += (_, _) => { try { ok.Focus(); } catch { /* ignore */ } };
        await box.ShowDialog(owner);
    }
}