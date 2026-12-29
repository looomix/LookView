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

        var box = Dialogs.CreateChromeWindow("文件关联与右键菜单", 640, 600, out var content);

        var panel = new StackPanel { Margin = new Thickness(26, 18, 26, 18) };
        panel.Children.Add(new TextBlock { Text = "文件关联与右键菜单", Foreground = Fg, FontSize = 17, FontWeight = FontWeight.SemiBold });
        panel.Children.Add(new TextBlock
        {
            Text = "只写入当前用户（HKCU），不需要管理员权限、不改动系统全局设置，可随时一键移除。",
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
        var cbImages = Make($"图片格式（内置）：{coreExts}", svc.IsGroupRegistered(Packs.Core), true);
        var cbRaster = Make(
            rasterInstalled ? "专业格式（扩展包）：TIFF / PSD / HEIC / AVIF / JXL / EXR / RAW 等" : "专业格式（扩展包）：未安装扩展包，安装后可勾选",
            svc.IsGroupRegistered(Packs.Raster), rasterInstalled,
            rasterInstalled ? null : "扩展包未安装：请先把 extensions\\Raster 放到程序目录（或解压扩展包 zip）。");
        var cbCad = Make(
            cadInstalled ? "CAD 图纸（DWG / DXF）" : "CAD 图纸（DWG / DXF）：未安装扩展包，安装后可勾选",
            svc.IsGroupRegistered(Packs.Cad), cadInstalled,
            cadInstalled ? null : "扩展包未安装：请先把 extensions\\Cad 放到程序目录（或解压扩展包 zip）。");
        var cbMenu = Make("右键菜单：在资源管理器里对文件右键 →「用 LookView 打开」", svc.IsContextMenuRegistered, true);

        foreach (var cb in new[] { cbImages, cbRaster, cbCad, cbMenu }) panel.Children.Add(cb);

        var guide = new TextBlock
        {
            Foreground = Muted, FontSize = 11.5, LineHeight = 19, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap,
            Text = "说明：Windows 10/11 不允许程序静默抢占默认打开方式。登记后 LookView 会出现在「打开方式」列表里；" +
                   "若想设为默认，请右键任意图片 → 打开方式 → 选择其他应用 → LookView → 始终使用，或点下方「打开「默认应用」设置」在系统设置里指定。",
        };
        panel.Children.Add(guide);

        var status = new TextBlock { Foreground = Ok, FontSize = 12, Margin = new Thickness(0, 12, 0, 0), TextWrapping = TextWrapping.Wrap, MinHeight = 52 };
        panel.Children.Add(status);

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0), Spacing = 8 };

        var defaultBtn = new Button { Content = "打开「默认应用」设置", Classes = { "secondary" }, Padding = new Thickness(12, 7), FontSize = 12.5 };
        ToolTip.SetTip(defaultBtn, "打开 Windows 设置 → 应用 → 默认应用中的 LookView 页面，可为图片 / DWG / DXF 选择 LookView 作为默认程序");
        defaultBtn.Click += (_, _) => SystemActions.OpenDefaultAppsSettings();

        var removeBtn = new Button { Content = "全部移除", Classes = { "secondary" } };
        var closeBtn = new Button { Content = "关闭", Classes = { "secondary" }, IsCancel = true };
        var applyBtn = new Button { Content = "应用", Classes = { "primary" }, IsDefault = true };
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
            if (images) parts.Add("图片格式");
            if (raster) parts.Add("专业格式");
            if (cad) parts.Add("CAD 图纸");
            if (menu) parts.Add("右键菜单");
            return parts.Count == 0 ? "（未勾选任何项目）" : string.Join("、", parts);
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
                    status.Text = $"已应用 ✔  {Summary(images, raster, cad, menu)}\n下一步：右键任意图片 → 打开方式 → 选择其他应用 → LookView → 始终使用（或点左侧「打开「默认应用」设置」）。";
                    if (!rasterInstalled || !cadInstalled)
                    {
                        status.Text += "\n提示：未安装的扩展包暂不能登记，把扩展包解压到程序目录后重新打开本窗口即可勾选。";
                    }
                }
                else
                {
                    status.Text = "已取消全部登记：LookView 不再是文件关联，也没有右键菜单。";
                }
            }
            catch (Exception ex)
            {
                status.Foreground = Err;
                status.Text = "操作失败：" + ex.Message;
            }
        };

        removeBtn.Click += (_, _) =>
        {
            try
            {
                svc.UnregisterAll();
                RefreshChecks();
                status.Foreground = Ok;
                status.Text = "已全部移除 ✔  文件关联、右键菜单与备份记录均已清理。";
            }
            catch (Exception ex)
            {
                status.Foreground = Err;
                status.Text = "移除失败：" + ex.Message;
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
