using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace LookView.App.Views;

/// <summary>F1 / ? help window: every shortcut, mouse gesture and behaviour in one glanceable place.</summary>
internal static class ShortcutsDialog
{
    private static readonly IBrush SectionBrush = new SolidColorBrush(Color.Parse("#8E97A6"));
    private static readonly IBrush KeyBrush = new SolidColorBrush(Color.Parse("#9FC1FF"));
    private static readonly IBrush DescBrush = new SolidColorBrush(Color.Parse("#C9D0DC"));
    private static readonly IBrush KeyBg = new SolidColorBrush(Color.Parse("#1B212B"));
    private static readonly IBrush NoteBrush = new SolidColorBrush(Color.Parse("#7C8594"));

    private static readonly (string Section, (string Keys, string Desc)[] Rows)[] Content =
    {
        ("浏览与导航", new[]
        {
            ("← / →", "上一张 / 下一张（可循环，可在设置中关闭）"),
            ("Home / End", "第一张 / 最后一张"),
            ("Ctrl + O", "打开图片或图纸（按 Ctrl / Shift 可多选）"),
            ("文件夹按钮", "打开整个文件夹并按顺序浏览"),
            ("拖放", "把文件或文件夹拖进窗口；一次拖入多个文件时只打开支持的那些，并用 ←/→ 切换"),
        }),
        ("缩放、平移与旋转", new[]
        {
            ("滚轮", "以鼠标所在位置为中心缩放"),
            ("左键拖动", "平移画面（放大后）"),
            ("双击画面", "在「适应窗口」与「100%」之间切换"),
            ("0", "适应窗口"),
            ("1", "原始大小 100%"),
            ("+ / −", "放大 / 缩小（含小键盘）"),
            ("点击顶部百分比", "选择缩放预设（25% ~ 800%）或回到适应窗口"),
            ("R", "顺时针旋转 90°（保持当前缩放与位置）"),
            ("空格", "静态图：切换 适应窗口 / 100%（动图：暂停 / 继续）"),
        }),
        ("动图（GIF / WebP）", new[]
        {
            ("空格 或 工具栏按钮", "暂停 / 继续；播放完有限次数后按钮变为「重播」"),
            ("状态栏", "显示帧数以及 播放中 / 已暂停 / 已播完"),
            ("信息面板 (I)", "显示帧数、循环次数与总时长"),
        }),
        ("CAD 图纸（DWG / DXF）", new[]
        {
            ("L", "在 模型空间 → 图纸布局 之间循环切换"),
            ("工具栏「布局」按钮", "显示当前所在空间（如「布局：模型」/「布局：Layout1」），点击切换"),
            ("状态栏", "持续显示当前布局或模型空间"),
        }),
        ("文件操作", new[]
        {
            ("F2", "重命名（只改主名时自动保留原扩展名；改扩展名前会确认）"),
            ("Delete", "移到回收站（默认先确认；可在设置中关闭「删除前确认」）"),
            ("Ctrl + Shift + C", "复制当前文件的完整路径"),
            ("信息面板顶部", "一键「复制路径」「定位文件」（在资源管理器中选中）"),
        }),
        ("窗口与界面", new[]
        {
            ("I", "显示 / 隐藏信息面板"),
            ("P", "窗口置顶"),
            ("F11", "全屏；Esc 退出全屏"),
            ("Esc", "退出全屏 / 取消正在进行的加载 / 离开提示页回到起始页"),
            ("F1 或 ?", "打开本帮助"),
            ("Ctrl + ,", "打开设置"),
        }),
    };

    public static async Task ShowAsync(Window owner)
    {
        var box = Dialogs.CreateChromeWindow("快捷键与操作帮助", 680, 640, out var body);

        var stack = new StackPanel { Margin = new Thickness(24, 16, 24, 10), Spacing = 2 };
        stack.Children.Add(new TextBlock { Text = "快捷键与操作帮助", Foreground = Dialogs.Fg, FontSize = 17, FontWeight = FontWeight.SemiBold });
        stack.Children.Add(new TextBlock
        {
            Text = "全部按键与鼠标操作都在这里；工具栏按钮上也带有快捷键小徽标（可在设置中关闭）。",
            Foreground = Dialogs.Muted, FontSize = 12, Margin = new Thickness(0, 4, 0, 8), TextWrapping = TextWrapping.Wrap,
        });

        foreach (var (section, rows) in Content)
        {
            stack.Children.Add(new TextBlock
            {
                Text = section, Foreground = SectionBrush, FontSize = 12, FontWeight = FontWeight.SemiBold,
                Margin = new Thickness(0, 12, 0, 4),
            });
            foreach (var (keys, desc) in rows)
            {
                var rowGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("188,*"), Margin = new Thickness(0, 2) };
                var keyText = new TextBlock
                {
                    Text = keys, Foreground = KeyBrush, FontSize = 12, FontFamily = new FontFamily("Consolas, Microsoft YaHei UI, Segoe UI"),
                    Margin = new Thickness(0, 1, 10, 0), TextWrapping = TextWrapping.Wrap,
                };
                var descText = new TextBlock { Text = desc, Foreground = DescBrush, FontSize = 12.5, TextWrapping = TextWrapping.Wrap };
                Grid.SetColumn(descText, 1);
                rowGrid.Children.Add(keyText);
                rowGrid.Children.Add(descText);
                stack.Children.Add(rowGrid);
            }
        }

        stack.Children.Add(new TextBlock
        {
            Text = "提示：输入框获得焦点时（例如重命名对话框），所有单键快捷键自动让位给输入。",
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
        var ok = new Button { Content = "知道了 (Esc)", Classes = { "primary" }, HorizontalAlignment = HorizontalAlignment.Right, IsDefault = true, IsCancel = true, Margin = new Thickness(24, 10, 24, 16) };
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
