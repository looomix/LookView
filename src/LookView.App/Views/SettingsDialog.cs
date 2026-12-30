using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using LookView.App.Services;
using LookView.Core;

namespace LookView.App.Views;

/// <summary>Grouped settings window (left navigation + right pages).</summary>
internal static class SettingsDialog
{
    private static readonly IBrush Fg = Dialogs.Fg;
    private static readonly IBrush Muted = Dialogs.Muted;
    private static readonly IBrush PathBrush = new SolidColorBrush(Color.Parse("#9AA3B2"));

    public static async Task ShowAsync(Window owner, AppPaths paths, AppSettings settings, Action apply, Action<SortMode> setSort,
        Func<string, Task>? changeLanguage = null)
    {
        var box = Dialogs.CreateChromeWindow(Loc.T("settings.title"), 760, 640, out var content);

        var pages = new List<Control>();
        var pageNames = new List<string>();

        // ---------- 语言 ----------
        pages.Add(NewPage("settings.nav.language", "settings.language.subtitle"));
        pageNames.Add("settings.nav.language");
        var pLang = (StackPanel)pages[^1];
        pLang.Children.Add(SubTitle(Loc.T("settings.language.label")));
        var langDesc = Body(Loc.T("settings.language.desc"));
        pLang.Children.Add(langDesc);
        var langCombo = new ComboBox { Width = 300, HorizontalAlignment = HorizontalAlignment.Left, Foreground = Fg, FontSize = 13.5, Margin = new Thickness(0, 8, 0, 8) };
        foreach (var opt in Loc.Languages) langCombo.Items.Add(opt.NativeName);
        int curIdx = 0;
        for (int i = 0; i < Loc.Languages.Count; i++)
            if (Loc.Languages[i].Code == Loc.CurrentCode) { curIdx = i; break; }
        langCombo.SelectedIndex = curIdx;
        bool loadingLang = true;
        langCombo.SelectionChanged += async (_, _) =>
        {
            if (loadingLang) return;
            int idx = langCombo.SelectedIndex;
            if (idx < 0 || idx >= Loc.Languages.Count) return;
            string code = Loc.Languages[idx].Code;
            if (code == Loc.CurrentCode) return;
            settings.Language = code;
            Loc.SetLanguage(code);
            if (changeLanguage is not null)
            {
                // Apply the language before closing: the owner may reopen this dialog as soon as Close() returns.
                await changeLanguage(code);
                box.Close();
            }
            else
            {
                apply();
            }
        };
        loadingLang = false;
        pLang.Children.Add(langCombo);
        pLang.Children.Add(new TextBlock
        {
            Text = "简体中文 · 繁體中文 · English · 한국어 · 日本語 · Русский · Deutsch · Français · Español · العربية",
            Foreground = Muted, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 6),
        });
        pLang.Children.Add(new TextBlock
        {
            Text = Loc.T("settings.language.tip"),
            Foreground = Muted, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, LineHeight = 18,
        });

        // ---------- 浏览 ----------
        pageNames.Add("settings.nav.browse");
        pages.Add(NewPage("settings.nav.browse", "settings.browse.subtitle"));
        var pBrowse = (StackPanel)pages[^1];
        pBrowse.Children.Add(SubTitle(Loc.T("settings.sort.title")));
        var sortRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 18, Margin = new Thickness(0, 0, 0, 12) };
        foreach (var (text, mode) in new[] { (Loc.T("sort.name"), SortMode.Name), (Loc.T("sort.modified"), SortMode.Modified), (Loc.T("sort.size"), SortMode.Size) })
        {
            var m = mode;
            var rb = new RadioButton { Content = text, GroupName = "sort", IsChecked = settings.SortMode == m, Foreground = Fg, FontSize = 13 };
            rb.Click += (_, _) => setSort(m);
            sortRow.Children.Add(rb);
        }
        pBrowse.Children.Add(sortRow);

        pBrowse.Children.Add(Check(Loc.T("settings.check.loop"), settings.LoopNavigation, v => { settings.LoopNavigation = v; apply(); }));
        pBrowse.Children.Add(Check(Loc.T("settings.check.info"), settings.ShowInfoPanel, v => { settings.ShowInfoPanel = v; apply(); }));
        pBrowse.Children.Add(Check(Loc.T("settings.check.confirm"), settings.ConfirmDelete, v => { settings.ConfirmDelete = v; apply(); }, Loc.T("settings.confirm.hint")));
        pBrowse.Children.Add(Check(Loc.T("settings.check.badges"), settings.ShowShortcutBadges, v => { settings.ShowShortcutBadges = v; apply(); }, Loc.T("settings.badges.hint")));
        pBrowse.Children.Add(Check(Loc.T("settings.check.topmost"), settings.AlwaysOnTop, v => { settings.AlwaysOnTop = v; apply(); }));

        // ---------- 画布 ----------
        pageNames.Add("settings.nav.canvas");
        pages.Add(NewPage("settings.nav.canvas", "settings.canvas.subtitle"));
        var pCanvas = (StackPanel)pages[^1];
        pCanvas.Children.Add(SubTitle(Loc.T("settings.bg.title")));
        foreach (var (text, mode) in new[] { (Loc.T("menu.bg_checker"), "checker"), (Loc.T("menu.bg_dark"), "dark"), (Loc.T("menu.bg_black"), "black"), (Loc.T("menu.bg_light"), "light") })
        {
            var m = mode;
            var rb = new RadioButton { Content = text, GroupName = "bg", IsChecked = settings.BackgroundMode == m, Foreground = Fg, FontSize = 13, Margin = new Thickness(0, 0, 0, 8) };
            rb.Click += (_, _) => { settings.BackgroundMode = m; apply(); };
            pCanvas.Children.Add(rb);
        }

        // ---------- 扩展包与数据 ----------
        pageNames.Add("settings.nav.packs");
        pages.Add(NewPage("settings.nav.packs", "settings.packs.subtitle"));
        var pPacks = (StackPanel)pages[^1];
        pPacks.Children.Add(SubTitle(Loc.T("settings.packs.section")));
        var rasterStatus = Body("");
        var cadStatus = Body("");
        void RefreshPackStatus()
        {
            rasterStatus.Text = Loc.F("settings.packs.raster_status", Status(paths.IsPackInstalled(Packs.Raster)));
            cadStatus.Text = Loc.F("settings.packs.cad_status", Status(paths.IsPackInstalled(Packs.Cad)));
        }
        RefreshPackStatus();
        pPacks.Children.Add(rasterStatus);
        pPacks.Children.Add(cadStatus);
        async Task OpenPacksAsync()
        {
            await PacksDialog.ShowAsync(box, paths);
            RefreshPackStatus();
        }
        pPacks.Children.Add(ButtonRow(
            (Loc.T("settings.packs.manage"), () => _ = OpenPacksAsync()),
            (Loc.T("action.open_pack_dir"), () => SystemActions.OpenFolder(paths.ExtensionsDir, create: true))));

        pPacks.Children.Add(SubTitle(Loc.T("settings.data.title")));
        pPacks.Children.Add(KeyValue(Loc.T("settings.data.config"), paths.DataDir));
        pPacks.Children.Add(KeyValue(Loc.T("settings.data.ext"), paths.ExtensionsDir));
        pPacks.Children.Add(KeyValue(Loc.T("settings.data.log"), Path.Combine(paths.LogDir, "lookview.log")));
        pPacks.Children.Add(ButtonRow(
            (Loc.T("settings.data.open_config"), () => SystemActions.OpenFolder(paths.DataDir)),
            (Loc.T("settings.data.open_log"), () => { if (!SystemActions.OpenPath(Path.Combine(paths.LogDir, "lookview.log"))) SystemActions.OpenFolder(paths.LogDir, create: true); })));

        pPacks.Children.Add(SubTitle(Loc.T("settings.portable.title")));
        string FlagPath() => Path.Combine(paths.BaseDir, "portable.flag");
        var portableStatus = Body("");
        var portableNote = new TextBlock { Foreground = Muted, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 6) };
        var portableBtn = new Button { Classes = { "secondary" }, FontSize = 12.5, Padding = new Thickness(12, 6) };
        void RefreshPortable()
        {
            bool on = File.Exists(FlagPath());
            portableStatus.Text = Loc.F("settings.portable.current", on ? Loc.T("settings.portable.on") : Loc.T("settings.portable.off"), paths.BaseDir);
            portableBtn.Content = on ? Loc.T("settings.portable.exit") : Loc.T("settings.portable.enter");
        }
        portableBtn.Click += (_, _) =>
        {
            try
            {
                if (File.Exists(FlagPath())) File.Delete(FlagPath());
                else File.WriteAllText(FlagPath(), "");
                RefreshPortable();
                portableNote.Text = Loc.T("settings.portable.switched");
            }
            catch (Exception ex)
            {
                portableNote.Text = Loc.F("settings.portable.failed", ex.Message);
            }
        };
        RefreshPortable();
        pPacks.Children.Add(portableStatus);
        pPacks.Children.Add(portableBtn);
        pPacks.Children.Add(portableNote);
        pPacks.Children.Add(new TextBlock
        {
            Text = Loc.T("settings.portable.note"),
            Foreground = Muted, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0),
        });

        // ---------- 系统集成 ----------
        pageNames.Add("settings.nav.system");
        pages.Add(NewPage("settings.nav.system", "settings.system.subtitle"));
        var pSystem = (StackPanel)pages[^1];
        var integStatus = Body("");
        void RefreshIntegration()
        {
            if (!ShellIntegration.IsSupported) { integStatus.Text = Loc.T("settings.system.unavailable"); return; }
            var svc = new ShellIntegration();
            var parts = new List<string>();
            if (svc.IsGroupRegistered(Packs.Core)) parts.Add(Loc.T("settings.system.item_images"));
            if (svc.IsGroupRegistered(Packs.Raster)) parts.Add(Loc.T("settings.system.item_raster"));
            if (svc.IsGroupRegistered(Packs.Cad)) parts.Add(Loc.T("settings.system.item_cad"));
            if (svc.IsContextMenuRegistered) parts.Add(Loc.T("settings.system.item_menu"));
            integStatus.Text = parts.Count == 0 ? Loc.T("settings.system.status_none") : Loc.F("settings.system.status_registered", string.Join(", ", parts));
        }
        RefreshIntegration();
        pSystem.Children.Add(integStatus);
        var integBtn = new Button { Content = Loc.T("settings.system.button"), Classes = { "primary" }, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 10) };
        integBtn.IsVisible = ShellIntegration.IsSupported;
        integBtn.Click += async (_, _) => { await IntegrationDialog.ShowAsync(box, paths); RefreshIntegration(); };
        pSystem.Children.Add(integBtn);
        pSystem.Children.Add(new TextBlock
        {
            Foreground = Muted, FontSize = 12, LineHeight = 19, TextWrapping = TextWrapping.Wrap,
            Text = Loc.T("settings.system.note"),
        });

        // ---------- 关于 ----------
        pageNames.Add("settings.nav.about");
        pages.Add(NewPage("settings.nav.about", "settings.about.subtitle"));
        var pAbout = (StackPanel)pages[^1];
        pAbout.Children.Add(Body(Loc.F("settings.about.version", AppInfo.DisplayName, AppInfo.Version)));
        pAbout.Children.Add(Body(Loc.T("empty.tagline")));
        pAbout.Children.Add(new TextBlock
        {
            Foreground = Muted, FontSize = 12, LineHeight = 19, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 8),
            Text = Loc.T("settings.about.tagline2"),
        });
        pAbout.Children.Add(KeyValue(Loc.T("settings.about.mode"), paths.IsPortable ? Loc.T("settings.portable.on") : Loc.T("settings.portable.off")));
        pAbout.Children.Add(KeyValue(Loc.T("settings.about.data_dir"), paths.DataDir));
        pAbout.Children.Add(KeyValue(Loc.T("settings.about.project"), AppInfo.ProjectUrl));
        pAbout.Children.Add(KeyValue(Loc.T("settings.about.email"), AppInfo.ContactEmail));
        pAbout.Children.Add(ButtonRow(
            (Loc.T("settings.about.help_btn"), async () => await ShortcutsDialog.ShowAsync(box)),
            (Loc.T("settings.about.about_btn"), async () => await Dialogs.ShowMessageAsync(box, Loc.T("about.title"), "LookView " + AppInfo.Version, AppInfo.BuildAboutText(paths), 560, 520))));

        // ---------- 左侧导航 + 右侧页面 ----------
        var nav = new ListBox
        {
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = Fg,
            FontSize = 13.5,
            Padding = new Thickness(8, 12, 8, 8),
        };
        for (int i = 0; i < pages.Count; i++) nav.Items.Add(Loc.T(pageNames[i]));
        var host = new ContentControl { Margin = new Thickness(22, 16, 22, 8) };
        var hostScroll = new ScrollViewer { Content = host, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var pageGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("160,*") };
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

        var doneBtn = new Button { Content = Loc.T("common.done"), Classes = { "primary" }, IsDefault = true, IsCancel = true };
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
    }

    private static string Status(bool installed) => installed ? Loc.T("common.installed") : Loc.T("common.not_installed");

    private static StackPanel NewPage(string titleKey, string subtitleKey)
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock { Text = Loc.T(titleKey), Foreground = Fg, FontSize = 18, FontWeight = FontWeight.SemiBold });
        panel.Children.Add(new TextBlock { Text = Loc.T(subtitleKey), Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 14) });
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
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("88,*"), Margin = new Thickness(0, 2) };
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
