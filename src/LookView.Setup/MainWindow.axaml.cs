using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using LookView.Core;
using LookView.Setup.Controls;
using Microsoft.Win32;

namespace LookView.Setup;

public partial class MainWindow : Window
{
    private enum Phase { Ready, Installing, Done, Error, Uninstalling, UninstallDone }

    private const string PrefRegSubKey = @"Software\LookView";
    private const string PrefLangValue = "InstallerLanguage";

    private static IReadOnlyList<string> InstallSteps => new[]
    {
        Loc.T("setup.stage.prepare_install"), Loc.T("setup.stage.copy"), Loc.T("setup.stage.integration"), Loc.T("setup.stage.complete"),
    };

    private static IReadOnlyList<string> UninstallSteps => new[]
    {
        Loc.T("setup.stage.prepare_uninstall"), Loc.T("setup.stage.remove"), Loc.T("setup.stage.cleanup"), Loc.T("setup.stage.complete"),
    };

    private static readonly IBrush MutedBrush = new SolidColorBrush(Color.Parse("#7D8CA6"));
    private static readonly IBrush ErrorBrush = new SolidColorBrush(Color.Parse("#FDA4AF"));

    private readonly InstallerEngine _engine = new();
    private readonly bool _uninstallMode;
    private readonly DispatcherTimer _smoothing;

    private CancellationTokenSource? _cts;
    private Phase _phase = Phase.Ready;
    private string _installDir = string.Empty;
    private string _uninstallDir = string.Empty;
    private string? _pendingCleanupDir;
    private double _target;
    private double _displayed;
    private PayloadStats? _stats;
    private bool _cancelRequested;
    private bool _associateImages;
    private bool _suppressLanguageChange;

    public MainWindow() : this(false)
    {
    }

    public MainWindow(bool uninstallMode)
    {
        _uninstallMode = uninstallMode;
        InitializeComponent();

        try
        {
            using (var ico = AssetLoader.Open(new Uri("avares://LookView-Setup/Assets/app.ico")))
                Icon = new WindowIcon(ico);
            using (var png = AssetLoader.Open(new Uri("avares://LookView-Setup/Assets/app.png")))
            {
                var bitmap = new Bitmap(png);
                LogoImage.Source = bitmap;
                LangLogoImage.Source = bitmap;
            }
        }
        catch
        {
            // 图标资源缺失不影响安装流程
        }

        VersionChip.Text = $"v{InstallerEngine.AppVersion} · Windows x64";

        // 语言：优先使用上次安装器选择的语言，否则跟随系统语言。
        string initialLang = LoadInstallerLanguage() ?? Loc.DetectFromSystem();
        Loc.SetLanguage(initialLang);

        _suppressLanguageChange = true;
        foreach (var opt in Loc.Languages)
            LanguageCombo.Items.Add(opt.NativeName);
        int selected = 0;
        for (int i = 0; i < Loc.Languages.Count; i++)
            if (Loc.Languages[i].Code == Loc.CurrentCode) { selected = i; break; }
        LanguageCombo.SelectedIndex = selected;
        _suppressLanguageChange = false;
        LanguageCombo.SelectionChanged += (_, _) =>
        {
            if (_suppressLanguageChange) return;
            int idx = LanguageCombo.SelectedIndex;
            if (idx < 0 || idx >= Loc.Languages.Count) return;
            Loc.SetLanguage(Loc.Languages[idx].Code);
            ApplyLanguage();
        };

        _smoothing = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(33) };
        _smoothing.Tick += (_, _) => OnSmoothTick();
        _smoothing.Start();

        KeyDown += OnWindowKeyDown;
        Closing += OnWindowClosing;
        Closed += (_, _) =>
        {
            _smoothing.Stop();
            try { _cts?.Cancel(); } catch { /* 忽略 */ }
            _cts?.Dispose();
            _cts = null;
        };

        if (_uninstallMode)
        {
            LanguageOverlay.IsVisible = false;
            InitUninstallMode();
        }
        else
        {
            // 先选择语言，再进入安装界面。
            LanguageOverlay.IsVisible = true;
            MainContent.IsHitTestVisible = false;
            _installDir = InstallerEngine.DefaultInstallDir;
            DestText.Text = _installDir;
            ApplyLanguage();
            _ = LoadStatsAsync();
        }
    }

    private static string? LoadInstallerLanguage()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PrefRegSubKey);
            if (key?.GetValue(PrefLangValue) is string code && !string.IsNullOrWhiteSpace(code))
                return Loc.Normalize(code);
        }
        catch
        {
            // 忽略
        }
        return null;
    }

    private static void SaveInstallerLanguage(string code)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(PrefRegSubKey);
            key?.SetValue(PrefLangValue, Loc.Normalize(code));
        }
        catch
        {
            // 忽略
        }
    }

    private void LanguageContinue_Click(object? sender, RoutedEventArgs e)
    {
        int idx = LanguageCombo.SelectedIndex;
        if (idx >= 0 && idx < Loc.Languages.Count)
            Loc.SetLanguage(Loc.Languages[idx].Code);
        SaveInstallerLanguage(Loc.CurrentCode);
        LanguageOverlay.IsVisible = false;
        MainContent.IsHitTestVisible = true;
        InitInstallMode();
    }

    private void ApplyLanguage()
    {
        Title = Loc.T(_uninstallMode ? "setup.window.title.uninstall" : "setup.window.title.install");
        ToolTip.SetTip(MinButton, Loc.T("tip.min"));
        ToolTip.SetTip(CloseButton, Loc.T("tip.close"));

        LangHeadline.Text = Loc.T("setup.lang.headline");
        LangSubtitle.Text = Loc.T("setup.lang.subtitle");
        LangLabel.Text = Loc.T("setup.lang.label");
        LanguageContinueButton.Content = Loc.T("setup.lang.continue");
        LangFootnote.Text = $"LookView · {InstallerEngine.AppVersion} · Windows x64";

        if (_uninstallMode)
        {
            HeadlineText.Text = Loc.T("setup.headline.uninstall");
            SubText.Text = Loc.T("setup.sub.uninstall");
            DestinationLabel.Text = Loc.T("setup.dest.uninstall");
            DesktopShortcutBox.Content = Loc.T("setup.opt.desktop");
            AssociateImagesBox.Content = Loc.T("setup.opt.associate");
            LaunchAfterBox.Content = Loc.T("setup.opt.launch");
            RemoveDataBox.Content = Loc.T("setup.opt.remove_data");
            FootNote.Text = Loc.T("setup.foot.uninstall");
            ProgressLine.Labels = UninstallSteps;
            if (_phase == Phase.Ready)
            {
                StageText.Text = Loc.T("setup.status.preparing_uninstall");
                bool exists = SafeFileExists(Path.Combine(_uninstallDir, "LookView.exe"));
                DestHint.Text = exists ? Loc.T("setup.hint.uninstall_exists") : Loc.T("setup.hint.uninstall_missing");
            }
        }
        else
        {
            HeadlineText.Text = Loc.T("setup.headline.install");
            SubText.Text = Loc.T("setup.sub.install");
            DestinationLabel.Text = Loc.T("setup.dest.install");
            ChangeDirButton.Content = Loc.T("setup.change_dir");
            ToolTip.SetTip(ChangeDirButton, Loc.T("setup.change_dir.tip"));
            DesktopShortcutBox.Content = Loc.T("setup.opt.desktop");
            AssociateImagesBox.Content = Loc.T("setup.opt.associate");
            LaunchAfterBox.Content = Loc.T("setup.opt.launch");
            RemoveDataBox.Content = Loc.T("setup.opt.remove_data");
            OpenDefaultAppsButton.Content = Loc.T("setup.btn.set_default");
            OpenFolderButton.Content = Loc.T("setup.btn.open_dir");
            FootNote.Text = Loc.T("setup.foot.install");
            ProgressLine.Labels = InstallSteps;
            if (_phase == Phase.Ready)
            {
                StageText.Text = Loc.T("setup.status.preparing_install");
                SecondaryButton.Content = Loc.T("common.cancel");
                PrimaryButton.Content = Loc.T("setup.btn.install");
                if (!LanguageOverlay.IsVisible)
                    UpdateDestHint();
            }
        }
    }

    private void InitInstallMode()
    {
        _phase = Phase.Ready;
        _installDir = InstallerEngine.DefaultInstallDir;
        DestText.Text = _installDir;
        ProgressLine.Labels = InstallSteps;
        StageText.Text = Loc.T("setup.status.preparing_install");
        DestHint.Text = Loc.T("setup.status.reading");
        ApplyReadyUi();
        ApplyLanguage();
        UpdateDestHint();
        _ = LoadStatsAsync();
    }

    private void InitUninstallMode()
    {
        _uninstallDir = ResolveUninstallDir();
        DestinationLabel.Text = Loc.T("setup.dest.uninstall");
        DestText.Text = _uninstallDir;
        ChangeDirButton.IsVisible = false;
        DesktopShortcutBox.IsVisible = false;
        AssociateImagesBox.IsVisible = false;
        LaunchAfterBox.IsVisible = false;
        RemoveDataBox.IsVisible = true;
        ProgressLine.Labels = UninstallSteps;
        StageText.Text = Loc.T("setup.status.preparing_uninstall");
        FootNote.Text = Loc.T("setup.foot.uninstall");

        bool exists = SafeFileExists(Path.Combine(_uninstallDir, "LookView.exe"));
        DestHint.Text = exists ? Loc.T("setup.hint.uninstall_exists") : Loc.T("setup.hint.uninstall_missing");
        ApplyReadyUi();
        ApplyLanguage();
    }

    private static string ResolveUninstallDir()
    {
        try
        {
            string? exeDir = Path.GetDirectoryName(Environment.ProcessPath ?? string.Empty);
            if (!string.IsNullOrEmpty(exeDir) && SafeFileExists(Path.Combine(exeDir, "LookView.exe")))
                return exeDir;
        }
        catch
        {
            // 忽略
        }

        var def = InstallerEngine.DefaultInstallDir;
        if (SafeFileExists(Path.Combine(def, "LookView.exe")))
            return def;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(InstallerEngine.UninstallRegSubKey);
            if (key?.GetValue("InstallLocation") is string loc && !string.IsNullOrWhiteSpace(loc) &&
                SafeFileExists(Path.Combine(loc, "LookView.exe")))
                return loc;
        }
        catch
        {
            // 忽略
        }

        return def;
    }

    private static bool SafeFileExists(string path)
    {
        try { return File.Exists(path); } catch { return false; }
    }

    private async Task LoadStatsAsync()
    {
        try
        {
            _stats = await Task.Run(InstallerEngine.GetPayloadStats);
        }
        catch
        {
            _stats = null;
        }
        if (_phase == Phase.Ready)
            UpdateDestHint();
    }

    private void UpdateDestHint()
    {
        if (_uninstallMode)
            return;

        bool existing = SafeFileExists(Path.Combine(_installDir, "LookView.exe"));
        string space = _stats is { InstalledBytes: > 0 } s
            ? $"≈ {Math.Max(1, s.InstalledBytes / 1048576.0):0} MB"
            : "≈ 250 MB";
        DestHint.Text = existing
            ? Loc.F("setup.hint.existing", InstallerEngine.AppVersion, space)
            : Loc.F("setup.hint.new", space);
    }

    // ── 动画与进度 ──

    private void OnSmoothTick()
    {
        if (Math.Abs(_target - _displayed) < 0.0003)
            return;

        double delta = _target - _displayed;
        double factor = delta > 0.18 ? 0.34 : (delta < 0 ? 0.35 : 0.17);
        _displayed += delta * factor;
        if (Math.Abs(_target - _displayed) < 0.0004)
            _displayed = _target;
        _displayed = Math.Clamp(_displayed, 0, 1);

        ProgressLine.Progress = _displayed;
        UpdatePercentText();
    }

    private void UpdatePercentText()
    {
        int pct = (int)Math.Floor(_displayed * 100.0 + 0.00001);
        PercentText.Text = Math.Clamp(pct, 0, 100).ToString();
    }

    private void ResetProgress()
    {
        _target = 0;
        _displayed = 0;
        PercentText.Text = "0";
        ProgressLine.Progress = 0;
        ProgressLine.StepIndex = 0;
        ProgressLine.State = AuroraState.Idle;
    }

    private void OnInstallProgress(InstallProgress p)
    {
        if (_phase != Phase.Installing)
            return;

        _target = p.Fraction;
        ProgressLine.StepIndex = p.StepIndex;
        StageText.Text = p.Stage;
        DetailText.Text = p.Detail;
        if (p.BytesTotal > 0)
        {
            string bytes = $"{p.BytesDone / 1048576.0:0.0} / {p.BytesTotal / 1048576.0:0.0} MB";
            if (p.BytesPerSecond > 64 * 1024)
                bytes += $"  ·  {p.BytesPerSecond / 1048576.0:0.0} MB/s";
            BytesText.Text = bytes;
        }
        else
        {
            BytesText.Text = string.Empty;
        }
    }

    private void OnUninstallProgress(UninstallProgress p)
    {
        if (_phase != Phase.Uninstalling)
            return;

        _target = p.Fraction;
        ProgressLine.StepIndex = p.StepIndex;
        StageText.Text = p.Stage;
        DetailText.Text = p.Detail;
        BytesText.Text = string.Empty;
    }

    // ── 交互事件 ──

    private async void Primary_Click(object? sender, RoutedEventArgs e)
    {
        if (_phase is Phase.Installing or Phase.Uninstalling)
            return;

        // 卸载已删掉主程序但仍有残留文件时，没有可重试的安装目录：主按钮改为“关闭”。
        if (_phase == Phase.Error && _uninstallMode && _pendingCleanupDir != null)
        {
            Close();
            return;
        }

        if (_phase == Phase.Done)
        {
            if (TryLaunchApp())
                Close();
            return;
        }

        if (_phase == Phase.UninstallDone)
        {
            Close();
            return;
        }

        if (_uninstallMode)
            await RunUninstallAsync();
        else
            await RunInstallAsync();
    }

    private void Secondary_Click(object? sender, RoutedEventArgs e)
    {
        if (_phase is Phase.Installing or Phase.Uninstalling)
        {
            RequestCancel();
            return;
        }
        Close();
    }

    private void RequestCancel()
    {
        if (_cancelRequested)
            return;
        if (_phase is not (Phase.Installing or Phase.Uninstalling))
            return;

        _cancelRequested = true;
        try { _cts?.Cancel(); } catch (ObjectDisposedException) { /* 已结束 */ }
        SecondaryButton.IsEnabled = false;
        DetailText.Foreground = MutedBrush;
        DetailText.Text = Loc.T("setup.cancelling");
    }

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();

    private void Minimize_Click(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void TitleBar_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            BeginMoveDrag(e);
    }

    private async void ChangeDir_Click(object? sender, RoutedEventArgs e)
    {
        if (_uninstallMode || _phase is Phase.Installing or Phase.Uninstalling or Phase.Done or Phase.UninstallDone)
            return;

        try
        {
            IStorageFolder? start = null;
            try
            {
                var parent = Path.GetDirectoryName(_installDir);
                if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent))
                    start = await StorageProvider.TryGetFolderFromPathAsync(parent);
            }
            catch
            {
                // 起始目录不可用时不指定
            }

            var options = new FolderPickerOpenOptions
            {
                Title = Loc.T("setup.picker.title"),
                AllowMultiple = false,
                SuggestedStartLocation = start
            };
            var folders = await StorageProvider.OpenFolderPickerAsync(options);
            if (folders.Count == 0)
                return;
            string? path = folders[0].TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(path))
                return;

            string resolved = InstallerEngine.ResolveInstallDirectory(path);
            _installDir = resolved;
            DestText.Text = _installDir;
            UpdateDestHint();
            ClearDetail();
        }
        catch (Exception ex)
        {
            ShowErrorOnDetail(ex.Message);
        }
    }

    private void OpenFolder_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (Directory.Exists(_installDir))
            {
                Process.Start(new ProcessStartInfo { FileName = _installDir, UseShellExecute = true });
            }
            else
            {
                ShowErrorOnDetail(Loc.T("setup.err.open_dir_missing"));
            }
        }
        catch (Exception ex)
        {
            ShowErrorOnDetail(Loc.F("setup.err.open_dir", ex.Message));
        }
    }

    private void OpenDefaultApps_Click(object? sender, RoutedEventArgs e)
    {
        if (!ShellIntegration.OpenDefaultAppsForLookView())
            ShowErrorOnDetail(Loc.T("setup.err.default_apps"));
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (LanguageOverlay.IsVisible)
            {
                Close();
            }
            else if (_phase is Phase.Installing or Phase.Uninstalling)
                RequestCancel();
            else
                Close();
            e.Handled = true;
        }
    }

    private void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_phase is Phase.Installing or Phase.Uninstalling)
        {
            e.Cancel = true;
            DetailText.Foreground = MutedBrush;
            DetailText.Text = Loc.T("setup.wait_processing");
            return;
        }

        if (_pendingCleanupDir != null)
        {
            string dir = _pendingCleanupDir;
            _pendingCleanupDir = null;
            ShortcutHelper.ScheduleDirectoryCleanup(dir);
        }
    }

    // ── 安装流程 ──

    private void PersistAppLanguage()
    {
        try
        {
            var paths = AppPaths.CreateAt(_installDir);
            paths.EnsureDataDirectories();
            var store = new SettingsStore(paths);
            var settings = store.Load();
            settings.Language = Loc.CurrentCode;
            store.Save(settings);
        }
        catch
        {
            // 语言写入失败不影响安装结果
        }
    }

    private async Task RunInstallAsync()
    {
        _phase = Phase.Installing;
        _cancelRequested = false;
        _target = 0;
        _displayed = 0;
        PercentText.Text = "0";
        ProgressLine.Progress = 0;
        ProgressLine.StepIndex = 0;
        ProgressLine.State = AuroraState.Working;
        StageText.Text = Loc.T("setup.status.preparing_install");
        BytesText.Text = string.Empty;
        DetailText.Foreground = MutedBrush;
        DetailText.Text = Loc.T("setup.preparing");
        ToolTip.SetTip(DetailText, null);
        _cts = new CancellationTokenSource();
        ApplyBusyUi();

        try
        {
            var progress = new CallbackProgress<InstallProgress>(OnInstallProgress);
            bool desktopShortcut = DesktopShortcutBox.IsChecked == true;
            bool associateImages = AssociateImagesBox.IsChecked == true;
            bool launchAfter = LaunchAfterBox.IsChecked == true;
            _associateImages = associateImages;
            await Task.Run(() => _engine.InstallAsync(_installDir, desktopShortcut, associateImages, progress, _cts.Token));
            PersistAppLanguage();

            _phase = Phase.Done;
            _target = 1;
            ProgressLine.StepIndex = 3;
            ProgressLine.State = AuroraState.Success;
            StageText.Text = Loc.T("setup.done.all");
            DetailText.Text = string.Empty;
            var s = _stats;
            BytesText.Text = s is { FileCount: > 0 }
                ? Loc.F("setup.files.ready", s.FileCount, (s.InstalledBytes / 1048576.0).ToString("0.0"))
                : Loc.T("setup.files.ready_short");

            for (int i = 0; i < 30 && _displayed < 0.999; i++)
                await Task.Delay(20);
            _displayed = 1;
            ProgressLine.Progress = 1;
            PercentText.Text = "100";
            ApplyDoneUi();

            // Windows 11 禁止程序静默改写默认打开方式（UserChoice 受 UCPD 保护），
            // 因此登记完图标/打开方式后，直接打开系统官方「默认应用」页面让用户一键确认。
            if (associateImages)
                ShellIntegration.OpenDefaultAppsForLookView();

            // 勾选「安装完成后启动」时，安装完成后直接启动主程序并关闭安装窗口。
            if (launchAfter && TryLaunchApp())
                Close();
        }
        catch (OperationCanceledException)
        {
            ResetProgress();
            _phase = Phase.Ready;
            ApplyReadyUi();
            StageText.Text = Loc.T("setup.status.preparing_install");
            BytesText.Text = string.Empty;
            DetailText.Foreground = MutedBrush;
            DetailText.Text = Loc.T("setup.cancel.install");
            UpdateDestHint();
        }
        catch (Exception ex)
        {
            _phase = Phase.Error;
            ProgressLine.State = AuroraState.Error;
            StageText.Text = Loc.T("setup.fail.install");
            BytesText.Text = string.Empty;
            DetailText.Foreground = ErrorBrush;
            DetailText.Text = ex.Message;
            ToolTip.SetTip(DetailText, ex.Message);
            UpdateDestHint();
            ApplyErrorUi(Loc.T("setup.btn.retry_install"));
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            _cancelRequested = false;
        }
    }

    private bool TryLaunchApp()
    {
        try
        {
            string exe = Path.Combine(_installDir, "LookView.exe");
            if (!File.Exists(exe))
            {
                ShowErrorOnDetail(Loc.T("setup.err.launch_missing"));
                return false;
            }
            Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                WorkingDirectory = _installDir,
                Arguments = $"--lang={Loc.CurrentCode}",
                UseShellExecute = true
            });
            return true;
        }
        catch (Exception ex)
        {
            ShowErrorOnDetail(Loc.F("setup.err.launch", ex.Message));
            return false;
        }
    }

    // ── 卸载流程 ──

    private async Task RunUninstallAsync()
    {
        _phase = Phase.Uninstalling;
        _cancelRequested = false;
        _target = 0;
        _displayed = 0;
        PercentText.Text = "0";
        ProgressLine.Progress = 0;
        ProgressLine.StepIndex = 0;
        ProgressLine.State = AuroraState.Working;
        ProgressLine.Labels = UninstallSteps;
        StageText.Text = Loc.T("setup.status.preparing_uninstall");
        BytesText.Text = string.Empty;
        DetailText.Foreground = MutedBrush;
        DetailText.Text = Loc.T("setup.checking_dir");
        ToolTip.SetTip(DetailText, null);
        _cts = new CancellationTokenSource();
        ApplyBusyUi();

        try
        {
            var progress = new CallbackProgress<UninstallProgress>(OnUninstallProgress);
            bool removeData = RemoveDataBox.IsChecked == true;
            await Task.Run(() => _engine.UninstallAsync(_uninstallDir, removeData, progress, _cts.Token));

            _phase = Phase.UninstallDone;
            _target = 1;
            ProgressLine.StepIndex = 3;
            ProgressLine.State = AuroraState.Success;
            StageText.Text = Loc.T("setup.done.all");
            DetailText.Text = string.Empty;
            BytesText.Text = string.Empty;
            for (int i = 0; i < 30 && _displayed < 0.999; i++)
                await Task.Delay(20);
            _displayed = 1;
            ProgressLine.Progress = 1;
            PercentText.Text = "100";
            _pendingCleanupDir = _uninstallDir;
            ApplyUninstallDoneUi(removeData);
        }
        catch (OperationCanceledException)
        {
            ResetProgress();
            _phase = Phase.Ready;
            ApplyReadyUi();
            StageText.Text = Loc.T("setup.status.preparing_uninstall");
            DetailText.Foreground = MutedBrush;
            if (!SafeFileExists(Path.Combine(_uninstallDir, "LookView.exe")))
            {
                _pendingCleanupDir = _uninstallDir;
                PrimaryButton.IsEnabled = false;
                SecondaryButton.Content = Loc.T("common.close");
                DestHint.Text = Loc.T("setup.hint.partial_cleanup");
                DetailText.Text = Loc.T("setup.cancel.uninstall_partial");
            }
            else
            {
                DetailText.Text = Loc.T("setup.cancel.uninstall");
            }
        }
        catch (Exception ex)
        {
            _phase = Phase.Error;
            ProgressLine.State = AuroraState.Error;
            StageText.Text = Loc.T("setup.fail.uninstall");
            DetailText.Foreground = ErrorBrush;
            DetailText.Text = ex.Message;
            ToolTip.SetTip(DetailText, ex.Message);
            bool partial = !SafeFileExists(Path.Combine(_uninstallDir, "LookView.exe"));
            if (partial)
            {
                _pendingCleanupDir = _uninstallDir;
                DestHint.Text = Loc.T("setup.hint.uninstall_partial_cleanup");
                ApplyErrorUi(Loc.T("common.close"));
            }
            else
            {
                DestHint.Text = Loc.T("setup.hint.uninstall_fail_retry");
                ApplyErrorUi(Loc.T("setup.btn.retry_uninstall"));
            }
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            _cancelRequested = false;
        }
    }

    // ── 界面状态 ──

    private void ApplyReadyUi()
    {
        PrimaryButton.IsVisible = true;
        SecondaryButton.Content = Loc.T("common.cancel");
        SecondaryButton.IsEnabled = true;
        ChangeDirButton.IsEnabled = !_uninstallMode;
        DesktopShortcutBox.IsEnabled = true;
        AssociateImagesBox.IsEnabled = true;
        LaunchAfterBox.IsEnabled = true;
        RemoveDataBox.IsEnabled = true;
        OptionsPanel.IsVisible = true;
        OpenDefaultAppsButton.IsVisible = false;
        OpenFolderButton.IsVisible = false;
        FootNote.IsVisible = true;
        ToolTip.SetTip(DetailText, null);
        if (_uninstallMode)
        {
            PrimaryButton.Content = Loc.T("setup.btn.uninstall");
            PrimaryButton.IsEnabled = SafeFileExists(Path.Combine(_uninstallDir, "LookView.exe"));
        }
        else
        {
            PrimaryButton.Content = Loc.T("setup.btn.install");
            PrimaryButton.IsEnabled = true;
        }
    }

    private void ApplyBusyUi()
    {
        PrimaryButton.IsVisible = true;
        PrimaryButton.IsEnabled = false;
        PrimaryButton.Content = _uninstallMode ? Loc.T("setup.btn.uninstalling") : Loc.T("setup.btn.installing");
        SecondaryButton.Content = Loc.T("common.cancel");
        SecondaryButton.IsEnabled = true;
        ChangeDirButton.IsEnabled = false;
        DesktopShortcutBox.IsEnabled = false;
        AssociateImagesBox.IsEnabled = false;
        LaunchAfterBox.IsEnabled = false;
        RemoveDataBox.IsEnabled = false;
        OpenDefaultAppsButton.IsVisible = false;
        OpenFolderButton.IsVisible = false;
        FootNote.IsVisible = true;
    }

    private void ApplyErrorUi(string primaryText)
    {
        PrimaryButton.IsVisible = true;
        PrimaryButton.IsEnabled = true;
        PrimaryButton.Content = primaryText;
        SecondaryButton.Content = Loc.T("common.close");
        SecondaryButton.IsEnabled = true;
        ChangeDirButton.IsEnabled = !_uninstallMode && _phase == Phase.Error;
        DesktopShortcutBox.IsEnabled = true;
        AssociateImagesBox.IsEnabled = true;
        LaunchAfterBox.IsEnabled = true;
        RemoveDataBox.IsEnabled = true;
        OptionsPanel.IsVisible = true;
        OpenDefaultAppsButton.IsVisible = false;
        OpenFolderButton.IsVisible = false;
        FootNote.IsVisible = true;
    }

    private void ApplyDoneUi()
    {
        HeadlineText.Text = Loc.T("setup.done.install.headline");
        SubText.Text = _associateImages
            ? Loc.T("setup.done.install.sub_assoc")
            : Loc.T("setup.done.install.sub_normal");
        DestHint.Text = Loc.F("setup.done.install.hint", InstallerEngine.AppVersion);
        ChangeDirButton.IsEnabled = false;
        OptionsPanel.IsVisible = false;
        OpenDefaultAppsButton.IsVisible = _associateImages;
        OpenFolderButton.IsVisible = true;
        FootNote.IsVisible = false;
        SecondaryButton.Content = Loc.T("common.done");
        SecondaryButton.IsEnabled = true;
        PrimaryButton.IsVisible = true;
        PrimaryButton.Content = Loc.T("setup.btn.launch");
        PrimaryButton.IsEnabled = true;
        DetailText.Foreground = MutedBrush;
        DetailText.Text = string.Empty;
        ToolTip.SetTip(DetailText, null);
    }

    private void ApplyUninstallDoneUi(bool removedUserData)
    {
        HeadlineText.Text = Loc.T("setup.done.uninstall.headline");
        SubText.Text = Loc.T("setup.done.uninstall.sub");
        DestHint.Text = removedUserData ? Loc.T("setup.done.uninstall.removed") : Loc.T("setup.done.uninstall.kept");
        ChangeDirButton.IsEnabled = false;
        OptionsPanel.IsVisible = false;
        OpenDefaultAppsButton.IsVisible = false;
        OpenFolderButton.IsVisible = false;
        FootNote.IsVisible = false;
        SecondaryButton.Content = Loc.T("common.done");
        SecondaryButton.IsEnabled = true;
        PrimaryButton.IsVisible = false;
        PrimaryButton.IsEnabled = false;
        DetailText.Foreground = MutedBrush;
        DetailText.Text = string.Empty;
        ToolTip.SetTip(DetailText, null);
    }

    private void ClearDetail()
    {
        DetailText.Foreground = MutedBrush;
        DetailText.Text = string.Empty;
        ToolTip.SetTip(DetailText, null);
    }

    private void ShowErrorOnDetail(string message)
    {
        DetailText.Foreground = ErrorBrush;
        DetailText.Text = message;
        ToolTip.SetTip(DetailText, message);
    }

    private sealed class CallbackProgress<T> : IProgress<T>
    {
        private readonly Action<T> _handler;

        public CallbackProgress(Action<T> handler) => _handler = handler;

        public void Report(T value)
        {
            if (Dispatcher.UIThread.CheckAccess())
                _handler(value);
            else
                Dispatcher.UIThread.Post(() => _handler(value));
        }
    }
}