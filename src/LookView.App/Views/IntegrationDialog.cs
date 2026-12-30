using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using LookView.App.Services;
using LookView.Core;

namespace LookView.App.Views;

/// <summary>Dialog for per-user file associations and the Explorer "用 LookView 打开" context-menu verb.</summary>
internal static class IntegrationDialog
{
    private static readonly IBrush Bg = new SolidColorBrush(Color.Parse("#15181E"));
    private static readonly IBrush Fg = new SolidColorBrush(Color.Parse("#E7E9EE"));
    private static readonly IBrush Muted = new SolidColorBrush(Color.Parse("#9AA3B2"));
    private static readonly IBrush Ok = new SolidColorBrush(Color.Parse("#7BD88F"));
    private static readonly IBrush Err = new SolidColorBrush(Color.Parse("#E8737A"));

    public static async Task ShowAsync(Window owner, AppPaths paths)
    {
        var svc = new ShellIntegration();

        var box = Dialogs.CreateChromeWindow(Loc.T("int.title"), 640, 600, out var content);

        var panel = new StackPanel { Margin = new Thickness(26, 18, 26, 18) };
        panel.Children.Add(new TextBlock { Text = Loc.T("int.title"), Foreground = Fg, FontSize = 17, FontWeight = FontWeight.SemiBold });
        panel.Children.Add(new TextBlock
        {
            Text = Loc.T("int.sub"),
            Foreground = Muted, FontSize = 12, Margin = new Thickness(0, 6, 0, 14), TextWrapping = TextWrapping.Wrap,
        });

        bool rasterInstalled = paths.IsPackInstalled(Packs.Raster);
        bool cadInstalled = paths.IsPackInstalled(Packs.Cad);

        CheckBox Make(string text, bool isChecked, bool enabled, string? hint = null)
        {
            var cb = new CheckBox
            {
                Content = text,
                IsChecked = isChecked,
                IsEnabled = enabled,
                Foreground = enabled ? Fg : Muted,
                FontSize = 13.5,
                Margin = new Thickness(0, 0, 0, 10),
                Padding = new Thickness(6, 0, 0, 0),
            };
            if (hint is not null) ToolTip.SetTip(cb, hint);
            return cb;
        }

        string coreExts = string.Join(" / ", ShellIntegrationSpec.ExtensionsFor(Packs.Core).Select(e => e.TrimStart('.').ToUpperInvariant()));
        var cbImages = Make(Loc.F("int.cb_images", coreExts), svc.IsGroupRegistered(Packs.Core), true);
        var cbRaster = Make(
            rasterInstalled ? Loc.T("int.cb_raster_on") : Loc.T("int.cb_raster_off"),
            svc.IsGroupRegistered(Packs.Raster), rasterInstalled,
            rasterInstalled ? null : Loc.F("int.pack_missing_tip", Packs.DisplayName(Packs.Raster)));
        var cbCad = Make(
            cadInstalled ? Loc.T("int.cb_cad_on") : Loc.T("int.cb_cad_off"),
            svc.IsGroupRegistered(Packs.Cad), cadInstalled,
            cadInstalled ? null : Loc.F("int.pack_missing_tip", Packs.DisplayName(Packs.Cad)));
        var cbMenu = Make(Loc.T("int.cb_menu"), svc.IsContextMenuRegistered, true);

        foreach (var cb in new[] { cbImages, cbRaster, cbCad, cbMenu }) panel.Children.Add(cb);

        var guide = new TextBlock
        {
            Foreground = Muted, FontSize = 11.5, LineHeight = 19, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap,
            Text = Loc.T("int.guide"),
        };
        panel.Children.Add(guide);

        var status = new TextBlock { Foreground = Ok, FontSize = 12, Margin = new Thickness(0, 12, 0, 0), TextWrapping = TextWrapping.Wrap, MinHeight = 52 };
        panel.Children.Add(status);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0), Spacing = 8 };

        var defaultBtn = new Button { Content = Loc.T("int.default_btn"), Classes = { "secondary" }, Padding = new Thickness(12, 7), FontSize = 12.5 };
        ToolTip.SetTip(defaultBtn, Loc.T("int.default_tip"));
        defaultBtn.Click += (_, _) => SystemActions.OpenDefaultAppsSettings();

        var removeBtn = new Button { Content = Loc.T("common.remove_all"), Classes = { "secondary" } };
        var closeBtn = new Button { Content = Loc.T("common.close"), Classes = { "secondary" }, IsCancel = true };
        var applyBtn = new Button { Content = Loc.T("common.apply"), Classes = { "primary" }, IsDefault = true };
        buttons.Children.Add(defaultBtn);
        buttons.Children.Add(removeBtn);
        buttons.Children.Add(closeBtn);
        buttons.Children.Add(applyBtn);
        panel.Children.Add(buttons);

        var scroll = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        content.Content = scroll;

        string Summary(bool images, bool raster, bool cad, bool menu)
        {
            var parts = new List<string>();
            if (images) parts.Add(Loc.T("settings.system.item_images"));
            if (raster) parts.Add(Loc.T("settings.system.item_raster"));
            if (cad) parts.Add(Loc.T("settings.system.item_cad"));
            if (menu) parts.Add(Loc.T("settings.system.item_menu"));
            return parts.Count == 0 ? Loc.T("int.summary_empty") : string.Join(", ", parts);
        }

        void RefreshChecks()
        {
            cbImages.IsChecked = svc.IsGroupRegistered(Packs.Core);
            cbRaster.IsChecked = rasterInstalled && svc.IsGroupRegistered(Packs.Raster);
            cbCad.IsChecked = cadInstalled && svc.IsGroupRegistered(Packs.Cad);
            cbMenu.IsChecked = svc.IsContextMenuRegistered;
        }

        applyBtn.Click += (_, _) =>
        {
            try
            {
                bool images = cbImages.IsChecked == true;
                bool raster = rasterInstalled && cbRaster.IsChecked == true;
                bool cad = cadInstalled && cbCad.IsChecked == true;
                bool menu = cbMenu.IsChecked == true;
                svc.Apply(images, raster, cad, menu);
                RefreshChecks();
                status.Foreground = Ok;
                if (svc.IsAnyRegistered)
                {
                    status.Text = Loc.F("int.applied", Summary(images, raster, cad, menu));
                    if (!rasterInstalled || !cadInstalled)
                    {
                        status.Text += "\n" + Loc.T("int.applied_pack_note");
                    }
                }
                else
                {
                    status.Text = Loc.T("int.cleared");
                }
            }
            catch (Exception ex)
            {
                status.Foreground = Err;
                status.Text = Loc.F("int.failed", ex.Message);
            }
        };

        removeBtn.Click += (_, _) =>
        {
            try
            {
                svc.UnregisterAll();
                RefreshChecks();
                status.Foreground = Ok;
                status.Text = Loc.T("int.removed");
            }
            catch (Exception ex)
            {
                status.Foreground = Err;
                status.Text = Loc.F("int.remove_failed", ex.Message);
            }
        };

        closeBtn.Click += (_, _) => box.Close();
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { box.Close(); e.Handled = true; }
        };

        await box.ShowDialog(owner);
    }
}
