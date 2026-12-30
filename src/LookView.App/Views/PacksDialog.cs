using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using LookView.App.Services;
using LookView.Core;

namespace LookView.App.Views;

/// <summary>Offline extension-pack manager: live status, folders, 3-step install guide and release address (no auto network access).</summary>
internal static class PacksDialog
{
    private static readonly IBrush CardBg = new SolidColorBrush(Color.Parse("#1A1E26"));
    private static readonly IBrush CardBorder = new SolidColorBrush(Color.Parse("#2A303B"));
    private static readonly IBrush PathBrush = new SolidColorBrush(Color.Parse("#9AA3B2"));

    public static async Task ShowAsync(Window owner, AppPaths paths)
    {
        var box = Dialogs.CreateChromeWindow(Loc.T("packs.dialog_title"), 680, 620, out var content);

        var stack = new StackPanel { Margin = new Thickness(24, 16, 24, 8), Spacing = 6 };
        stack.Children.Add(new TextBlock { Text = Loc.T("packs.dialog_title"), Foreground = Dialogs.Fg, FontSize = 17, FontWeight = FontWeight.SemiBold });
        stack.Children.Add(new TextBlock
        {
            Text = Loc.T("packs.dialog_sub"),
            Foreground = Dialogs.Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, LineHeight = 19,
        });

        var statusLabels = new Dictionary<string, TextBlock>();

        void AddPackCard(string pack, string title, string desc)
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), RowDefinitions = new RowDefinitions("Auto,Auto,Auto") };
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            titleRow.Children.Add(new TextBlock { Text = title, Foreground = Dialogs.Fg, FontSize = 13.5, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            var status = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            titleRow.Children.Add(status);
            statusLabels[pack] = status;
            grid.Children.Add(titleRow);

            var d = new TextBlock { Text = desc, Foreground = Dialogs.Muted, FontSize = 11.5, Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap };
            Grid.SetRow(d, 1);
            grid.Children.Add(d);

            var dir = Path.Combine(paths.ExtensionsDir, pack);
            var pathText = new SelectableTextBlock { Text = dir, Foreground = PathBrush, FontSize = 11, FontFamily = new FontFamily("Consolas, Microsoft YaHei UI, Segoe UI"), Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };
            Grid.SetRow(pathText, 2);
            grid.Children.Add(pathText);

            var btn = new Button { Content = Loc.T("common.open_folder"), Classes = { "secondary" }, Padding = new Thickness(12, 6), FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            btn.Click += (_, _) => SystemActions.OpenFolder(dir, create: true);
            Grid.SetColumn(btn, 1);
            Grid.SetRowSpan(btn, 3);
            grid.Children.Add(btn);

            var card = new Border
            {
                Background = CardBg, BorderBrush = CardBorder, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 6, 0, 0), Child = grid,
            };
            stack.Children.Add(card);
        }

        AddPackCard(Packs.Raster, Loc.T("packs.raster_title"), Packs.Description(Packs.Raster));
        AddPackCard(Packs.Cad, Loc.T("packs.cad_title"), Packs.Description(Packs.Cad));

        // install steps
        stack.Children.Add(new TextBlock { Text = Loc.T("packs.steps_title"), Foreground = Dialogs.Muted, FontSize = 12, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 10, 0, 0) });
        var steps = new TextBlock
        {
            Foreground = new SolidColorBrush(Color.Parse("#C9D0DC")), FontSize = 12, LineHeight = 20, TextWrapping = TextWrapping.Wrap,
            Text = Loc.T("packs.steps"),
        };
        stack.Children.Add(steps);

        var urlRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 4, 0, 0) };
        urlRow.Children.Add(new SelectableTextBlock
        {
            Text = AppInfo.ReleasesUrl, Foreground = Dialogs.AccentBrush, FontSize = 11.5,
            FontFamily = new FontFamily("Consolas, Microsoft YaHei UI, Segoe UI"), VerticalAlignment = VerticalAlignment.Center,
        });
        var copyUrl = new Button { Content = Loc.T("packs.copy_url"), Classes = { "link" }, FontSize = 11.5 };
        var url = AppInfo.ReleasesUrl;
        copyUrl.Click += async (_, _) =>
        {
            try
            {
                var cb = TopLevel.GetTopLevel(box)?.Clipboard;
                if (cb is not null)
                {
                    await cb.SetTextAsync(url);
                    copyUrl.Content = Loc.T("packs.copied");
                }
            }
            catch (Exception ex)
            {
                Log.Warn("复制失败: " + ex.Message);
            }
        };
        urlRow.Children.Add(copyUrl);
        var openUrl = new Button { Content = Loc.T("packs.open_url"), Classes = { "link" }, FontSize = 11.5 };
        openUrl.Click += (_, _) => SystemActions.OpenUrl(AppInfo.ReleasesUrl);
        urlRow.Children.Add(openUrl);
        stack.Children.Add(urlRow);

        var scroll = new ScrollViewer { Content = stack, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };

        var grid2 = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        grid2.Children.Add(scroll);

        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(24, 10, 24, 16) };
        var refresh = new Button { Content = Loc.T("packs.refresh"), Classes = { "secondary" } };
        var integration = new Button { Content = Loc.T("settings.system.button"), Classes = { "secondary" }, IsVisible = ShellIntegration.IsSupported };
        var close = new Button { Content = Loc.T("common.close"), Classes = { "primary" }, IsCancel = true };
        footer.Children.Add(integration);
        footer.Children.Add(refresh);
        footer.Children.Add(close);
        Grid.SetRow(footer, 1);
        grid2.Children.Add(footer);

        void Refresh()
        {
            foreach (var pack in new[] { Packs.Raster, Packs.Cad })
            {
                bool installed = paths.IsPackInstalled(pack);
                var label = statusLabels[pack];
                label.Text = installed ? Loc.T("packs.status_installed") : Loc.T("packs.status_missing");
                label.Foreground = installed ? Dialogs.OkBrush : new SolidColorBrush(Color.Parse("#F0B44C"));
            }
        }

        refresh.Click += (_, _) => Refresh();
        integration.Click += async (_, _) => await IntegrationDialog.ShowAsync(box, paths);
        close.Click += (_, _) => box.Close();
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { box.Close(); e.Handled = true; }
        };

        Refresh();
        content.Content = grid2;
        await box.ShowDialog(owner);
    }
}
