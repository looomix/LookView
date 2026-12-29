using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using LookView.App.Services;
using LookView.Core;

namespace LookView.App.Views;

/// <summary>Grouped settings window (left navigation + right pages) replacing the old flat 20-item menu.</summary>
internal static class SettingsDialog
{
    private static readonly IBrush Fg = Dialogs.Fg;
    private static readonly IBrush Muted = Dialogs.Muted;
    private static readonly IBrush PathBrush = new SolidColorBrush(Color.Parse("#9AA3B2"));

    public static async Task ShowAsync(Window owner, AppPaths paths, AppSettings settings, Action apply, Action<SortMode> setSort)
    {
        var box = Dialogs.CreateChromeWindow("设置", 760, 620, out var content);

        var pages = new List<Control>();

        // ---------- 浏览 ----------
        var pBrowse = NewPage("浏览", "翻页顺序、面板与确认行为（修改立即生效并保存）。");
        pBrowse.Children.Add(SubTitle("排序方式"));
        var sortRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18, Margin = new Thickness(0, 0, 0, 12) };
        foreach (var (text, mode) in new[] { ("名称（自然排序）", SortMode.Name), ("修改时间", SortMode.Modified), ("文件大小", SortMode.Size) })
        {
            var m = mode;
            var rb = new RadioButton { Content = text, GroupName = "sort", IsChecked = settings.SortMode == m, Foreground = Fg, FontSize = 13 };
            rb.Click += (_, _) => setSort(m);
            sortRow.Children.Add(rb);
        }
        pBrowse.Children.Add(sortRow);

        pBrowse.Children.Add(Check("循环翻页（到末尾后回到第一张）", settings.LoopNavigation, v => { settings.LoopNavigation = v; apply(); }));
        pBrowse.Children.Add(Check("显示信息面板 (I)", settings.ShowInfoPanel, v => { settings.ShowInfoPanel = v; apply(); }));
        pBrowse.Children.Add(Check("删除前确认（移到回收站前先询问）", settings.ConfirmDelete, v => { settings.ConfirmDelete = v; apply(); },
            "关闭后按 Delete 会直接把文件移到回收站（仍可从回收站还原）。"));
        pBrowse.Children.Add(Check("工具栏显示快捷键徽标", settings.ShowShortcutBadges, v => { settings.ShowShortcutBadges = v; apply(); },
            "在工具栏按钮旁显示小号按键提示，例如「旋转 R」「适应 0」。"));
        pBrowse.Children.Add(Check("窗口置顶 (P)", settings.AlwaysOnTop, v => { settings.AlwaysOnTop = v; apply(); }));
        pages.Add(pBrowse);

        // ---------- 画布 ----------
        var pCanvas = NewPage("画布", "图片周围的背景样式，透明图片建议使用棋盘格。");
        pCanvas.Children.Add(SubTitle("画布背景"));
        foreach (var (text, mode) in new[] { ("棋盘格（透明底）", "checker"), ("深灰", "dark"), ("纯黑", "black"), ("浅灰", "light") })
        {
            var m = mode;
            var rb = new RadioButton { Content = text, GroupName = "bg", IsChecked = settings.BackgroundMode == m, Foreground = Fg, FontSize = 13, Margin = new Thickness(0, 0, 0, 8) };
            rb.Click += (_, _) => { settings.BackgroundMode = m; apply(); };
            pCanvas.Children.Add(rb);
        }
        pages.Add(pCanvas);

        // ---------- 扩展包与数据 ----------
        var pPacks = NewPage("扩展包与数据", "离线扩展包状态、数据位置与运行模式。");
        pPacks.Children.Add(SubTitle("离线扩展包"));
        pPacks.Children.Add(Body($"专业格式（TIFF / PSD / HEIC / RAW…）：{Status(paths.IsPackInstalled(Packs.Raster))}"));
        pPacks.Children.Add(Body($"CAD 图纸（DWG / DXF）：{Status(paths.IsPackInstalled(Packs.Cad))}"));
        pPacks.Children.Add(ButtonRow(
            ("扩展包管理…", async () => await PacksDialog.ShowAsync(box, paths)),
            ("打开扩展包目录", () => SystemActions.OpenFolder(paths.ExtensionsDir, create: true))));

        pPacks.Children.Add(SubTitle("数据与日志"));
        pPacks.Children.Add(KeyValue("配置目录", paths.DataDir));
        pPacks.Children.Add(KeyValue("扩展目录", paths.ExtensionsDir));
        pPacks.Children.Add(KeyValue("日志文件", Path.Combine(paths.LogDir, "lookview.log")));
        pPacks.Children.Add(ButtonRow(
            ("打开配置目录", () => SystemActions.OpenFolder(paths.DataDir)),
            ("打开日志文件", () => { if (!SystemActions.OpenPath(Path.Combine(paths.LogDir, "lookview.log"))) SystemActions.OpenFolder(paths.LogDir, create: true); })));

        pPacks.Children.Add(SubTitle("便携模式"));
        string FlagPath() => Path.Combine(paths.BaseDir, "portable.flag");
        var portableStatus = Body("");
        var portableNote = new TextBlock { Foreground = Muted, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 6) };
        var portableBtn = new Button { Classes = { "secondary" }, FontSize = 12.5, Padding = new Thickness(12, 6) };
        void RefreshPortable()
        {
            bool on = File.Exists(FlagPath());
            portableStatus.Text = $"当前：{(on ? "便携模式" : "标准模式")}（{paths.BaseDir}）";
            portableBtn.Content = on ? "退出便携模式" : "启用便携模式";
        }
        portableBtn.Click += (_, _) =>
        {
            try
            {
                if (File.Exists(FlagPath())) File.Delete(FlagPath());
                else File.WriteAllText(FlagPath(), "");
                RefreshPortable();
                portableNote.Text = "已切换：重启 LookView 后生效。 portable.flag 放在 LookView.exe 同目录，" +
                                    "便携模式下设置与日志写入程序目录的 Data 文件夹，不再写入用户目录。";
            }
            catch (Exception ex)
            {
                portableNote.Text = "切换便携模式失败：" + ex.Message;
            }
        };
        RefreshPortable();
        pPacks.Children.Add(portableStatus);
        pPacks.Children.Add(portableBtn);
        pPacks.Children.Add(portableNote);
        pPacks.Children.Add(new TextBlock
        {
            Text = "说明：便携模式通过程序目录下的 portable.flag 空文件开启；如果程序安装在只读目录（如 Program Files），请改用标准模式。",
            Foreground = Muted, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0),
        });
        pages.Add(pPacks);

        // ---------- 系统集成 ----------
        var pSystem = NewPage("系统集成", "文件关联与资源管理器右键菜单（仅 Windows，只写当前用户注册表）。");
        var integStatus = Body("");
        void RefreshIntegration()
        {
            if (!ShellIntegration.IsSupported) { integStatus.Text = "当前系统不支持（仅 Windows 可用）。"; return; }
            var svc = new ShellIntegration();
            var parts = new List<string>();
            if (svc.IsGroupRegistered(Packs.Core)) parts.Add("图片格式");
            if (svc.IsGroupRegistered(Packs.Raster)) parts.Add("专业格式");
            if (svc.IsGroupRegistered(Packs.Cad)) parts.Add("CAD 图纸");
            if (svc.IsContextMenuRegistered) parts.Add("右键菜单");
            integStatus.Text = parts.Count == 0 ? "当前状态：未登记" : "当前状态：已登记 — " + string.Join("、", parts);
        }
        RefreshIntegration();
        pSystem.Children.Add(integStatus);
        var integBtn = new Button { Content = "文件关联与右键菜单…", Classes = { "primary" }, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 10) };
        integBtn.IsVisible = ShellIntegration.IsSupported;
        integBtn.Click += async (_, _) => { await IntegrationDialog.ShowAsync(box, paths); RefreshIntegration(); };
        pSystem.Children.Add(integBtn);
        pSystem.Children.Add(new TextBlock
        {
            Foreground = Muted, FontSize = 12, LineHeight = 19, TextWrapping = TextWrapping.Wrap,
            Text = "Windows 10/11 不允许程序静默抢占默认打开方式：登记后 LookView 会出现在「打开方式」候选里，并添加右键菜单「用 LookView 打开」。" +
                   "如需设为默认，请在「打开方式 → 始终使用」或系统「默认应用」里选择一次。所有改动都可以在对话框里「全部移除」恢复原状。",
        });
        pages.Add(pSystem);

        // ---------- 关于 ----------
        var pAbout = NewPage("关于", "查看版本、快捷键帮助与项目信息。");
        pAbout.Children.Add(Body($"LookView · {AppInfo.DisplayName}   版本 {AppInfo.Version}"));
        pAbout.Children.Add(Body(AppInfo.Tagline));
        pAbout.Children.Add(new TextBlock
        {
            Foreground = Muted, FontSize = 12, LineHeight = 19, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 8),
            Text = "完全免费、开源（GPL-3.0）、无广告、无会员、无账号、不联网上传。\n" +
                   "内核只内置日常格式（JPG / PNG / GIF / WebP / BMP / ICO / SVG），专业格式与 CAD 图纸由可选离线扩展包提供。",
        });
        pAbout.Children.Add(KeyValue("运行模式", paths.IsPortable ? "便携模式" : "标准模式"));
        pAbout.Children.Add(KeyValue("数据目录", paths.DataDir));
        pAbout.Children.Add(KeyValue("项目主页", AppInfo.ProjectUrl));
        pAbout.Children.Add(ButtonRow(
            ("快捷键与操作帮助 (F1)…", async () => await ShortcutsDialog.ShowAsync(box)),
            ("关于 LookView…", async () => await Dialogs.ShowMessageAsync(box, "关于 LookView", "LookView " + AppInfo.Version, AboutText(paths), 560, 480))));
        pages.Add(pAbout);

        // ---------- 左侧导航 + 右侧页面 ----------
        var nav = new ListBox
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = Fg,
            FontSize = 13.5,
            Padding = new Thickness(8, 12, 8, 8),
        };
        for (int i = 0; i < pages.Count; i++) nav.Items.Add(pName(i));
        var host = new ContentControl { Margin = new Thickness(22, 16, 22, 8) };
        var hostScroll = new ScrollViewer { Content = host, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var pageGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("150,*") };
        var navBorder = new Border { Background = new SolidColorBrush(Color.Parse("#12151A")), BorderBrush = new SolidColorBrush(Color.Parse("#22262E")), BorderThickness = new Thickness(0, 0, 1, 0), Child = nav };
        pageGrid.Children.Add(navBorder);
        Grid.SetColumn(hostScroll, 1);
        pageGrid.Children.Add(hostScroll);

        nav.SelectionChanged += (_, _) =>
        {
            int i = nav.SelectedIndex;
            if (i >= 0 && i < pages.Count) host.Content = pages[i];
        };
        nav.SelectedIndex = 0;

        var doneBtn = new Button { Content = "完成", Classes = { "primary" }, IsDefault = true, IsCancel = true };
        doneBtn.Click += (_, _) => box.Close();
        var footer = new Border
        {
            Background = new SolidColorBrush(Color.Parse("#111318")),
            BorderBrush = new SolidColorBrush(Color.Parse("#22262E")),
            BorderThickness = new Thickness(0, 1, 0, 0),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(16, 10),
                Children = { doneBtn },
            },
        };

        var root = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        root.Children.Add(pageGrid);
        Grid.SetRow(footer, 1);
        root.Children.Add(footer);
        content.Content = root;

        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) { box.Close(); e.Handled = true; }
        };
        await box.ShowDialog(owner);

        string pName(int i) => i switch { 0 => "浏览", 1 => "画布", 2 => "扩展包与数据", 3 => "系统集成", _ => "关于" };
    }

    private static string Status(bool installed) => installed ? "已安装 ✓" : "未安装";

    private static string AboutText(AppPaths paths) =>
        "LookView（中文名：专业看图）是一款完全免费、开源、无广告、无会员、不联网的 Windows 看图软件。\n\n" +
        "内核只保留最常用的轻量解码（JPEG / PNG / GIF / WebP / BMP / ICO / SVG）；\n" +
        "专业格式（TIFF / PSD / HEIC / AVIF / JXL / EXR / RAW）与 CAD 图纸（DWG / DXF）\n" +
        "由可选的离线扩展包提供，不驻留后台、不拖慢启动。\n\n" +
        "【运行环境】\n" +
        $"版本      {AppInfo.Version}\n" +
        $"运行模式  {(paths.IsPortable ? "便携模式（数据在程序目录 Data\\）" : "标准模式（数据在 %LOCALAPPDATA%\\LookView）")}\n" +
        $"数据目录  {paths.DataDir}\n" +
        $"扩展目录  {paths.ExtensionsDir}\n" +
        $"日志文件  {Path.Combine(paths.LogDir, "lookview.log")}\n\n" +
        "【开源与许可】\n" +
        "许可证 GNU GPL-3.0\n" +
        $"项目主页  {AppInfo.ProjectUrl}\n" +
        $"发布页面  {AppInfo.ReleasesUrl}\n\n" +
        "快捷键与操作说明请按 F1 查看。";

    private static StackPanel NewPage(string title, string subtitle)
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = title, Foreground = Fg, FontSize = 18, FontWeight = FontWeight.SemiBold });
        panel.Children.Add(new TextBlock { Text = subtitle, Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 14) });
        return panel;
    }

    private static TextBlock SubTitle(string text) => new()
    {
        Text = text, Foreground = new SolidColorBrush(Color.Parse("#8E97A6")), FontSize = 12, FontWeight = FontWeight.SemiBold,
        Margin = new Thickness(0, 12, 0, 6),
    };

    private static TextBlock Body(string text) => new()
    {
        Text = text, Foreground = new SolidColorBrush(Color.Parse("#C9D0DC")), FontSize = 12.5, TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 2, 0, 4), LineHeight = 19,
    };

    private static Control KeyValue(string label, string value)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("72,*"), Margin = new Thickness(0, 2) };
        grid.Children.Add(new TextBlock { Text = label, Foreground = Muted, FontSize = 12, Margin = new Thickness(0, 1, 0, 0) });
        var v = new SelectableTextBlock { Text = value, Foreground = PathBrush, FontSize = 11.5, FontFamily = new FontFamily("Consolas, Microsoft YaHei UI, Segoe UI"), TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(v, 1);
        grid.Children.Add(v);
        return grid;
    }

    private static CheckBox Check(string text, bool value, Action<bool> onChange, string? hint = null)
    {
        var cb = new CheckBox { Content = text, IsChecked = value, Foreground = Fg, FontSize = 13, Margin = new Thickness(0, 0, 0, 8), Padding = new Thickness(6, 0, 0, 0) };
        if (hint is not null) ToolTip.SetTip(cb, hint);
        cb.Click += (_, _) => onChange(cb.IsChecked == true);
        return cb;
    }

    private static StackPanel ButtonRow(params (string Text, Action OnClick)[] buttons)
    {
        var row = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 6) };
        foreach (var (text, onClick) in buttons)
        {
            var btn = new Button { Content = text, Classes = { "secondary" }, FontSize = 12.5, Padding = new Thickness(12, 6), Margin = new Thickness(0, 0, 8, 6) };
            btn.Click += (_, _) => onClick();
            row.Children.Add(btn);
        }
        return new StackPanel { Children = { row } };
    }
}
