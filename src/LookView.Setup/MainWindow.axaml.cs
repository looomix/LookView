using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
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

    private static readonly IReadOnlyList<string> InstallSteps = new[] { "准备", "复制文件", "写入集成", "完成" };
    private static readonly IReadOnlyList<string> UninstallSteps = new[] { "准备", "移除文件", "清理登记", "完成" };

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

    public MainWindow() : this(false)
    {
    }

    public MainWindow(bool uninstallMode)
    {
        _uninstallMode = uninstallMode;
        InitializeComponent();
        Title = _uninstallMode ? "LookView 卸载程序" : "LookView 安装程序";

        try
        {
            using (var ico = AssetLoader.Open(new Uri("avares://LookView-Setup/Assets/app.ico")))
                Icon = new WindowIcon(ico);
            using (var png = AssetLoader.Open(new Uri("avares://LookView-Setup/Assets/app.png")))
                LogoImage.Source = new Bitmap(png);
        }
        catch
        {
            // 图标资源缺失不影响安装流程
        }

        VersionChip.Text = $"v{InstallerEngine.AppVersion} · Windows x64";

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
            InitUninstallMode();
        else
            InitInstallMode();
    }

    private void InitInstallMode()
    {
        _installDir = InstallerEngine.DefaultInstallDir;
        DestText.Text = _installDir;
        ProgressLine.Labels = InstallSteps;
        StageText.Text = "准备安装";
        DestHint.Text = "正在读取安装包信息…";
        ApplyReadyUi();
        _ = LoadStatsAsync();
    }

    private void InitUninstallMode()
    {
        _uninstallDir = ResolveUninstallDir();
        HeadlineText.Text = "卸载 LookView";
        SubText.Text = "将移除 LookView 的程序文件、快捷方式、文件关联与卸载登记，默认保留你的设置与浏览记录。";
        DestinationLabel.Text = "卸载位置";
        DestText.Text = _uninstallDir;
        ChangeDirButton.IsVisible = false;
        DesktopShortcutBox.IsVisible = false;
        AssociateImagesBox.IsVisible = false;
        LaunchAfterBox.IsVisible = false;
        RemoveDataBox.IsVisible = true;
        ProgressLine.Labels = UninstallSteps;
        StageText.Text = "准备卸载";
        FootNote.Text = "仅移除当前用户的安装 · 无需管理员权限 · 完全离线";

        bool exists = SafeFileExists(Path.Combine(_uninstallDir, "LookView.exe"));
        DestHint.Text = exists
            ? "程序目录、快捷方式、文件关联与卸载登记将被移除"
            : "未找到已安装的 LookView，可能已被移除。";
        ApplyReadyUi();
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
            ? $"约 {Math.Max(1, s.InstalledBytes / 1048576.0):0} MB"
            : "约 250 MB";
        DestHint.Text = existing
            ? $"检测到已有 LookView，将覆盖升级到 v{InstallerEngine.AppVersion} · 需要{space} 空间"
            : $"需要{space} 空间 · 无需管理员权限 · 完全离线安装";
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
        DetailText.Text = "正在取消…";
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
                Title = "选择 LookView 的安装位置",
                AllowMultiple = false,
                SuggestedStartLocation = start
            };
            var folders = await StorageProvider.OpenFolderPickerAsync(options);
            if (folders.Count == 0)
                return;
            string? path = folders[0].TryGetLocalPath();
            if (string.IsNullOrWhiteSpace(path))
                return;

            string normalized = InstallerEngine.NormalizeDirectory(path);
            InstallerEngine.ValidateInstallDirectory(normalized, out _);
            _installDir = normalized;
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
                ShowErrorOnDetail("安装目录不存在。");
            }
        }
        catch (Exception ex)
        {
            ShowErrorOnDetail("无法打开安装目录：" + ex.Message);
        }
    }

    private void OpenDefaultApps_Click(object? sender, RoutedEventArgs e)
    {
        if (!ShellIntegration.OpenDefaultAppsForLookView())
            ShowErrorOnDetail("无法打开 Windows 默认应用设置，请在「设置 → 应用 → 默认应用」中手动选择 LookView。");
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (_phase is Phase.Installing or Phase.Uninstalling)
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
            DetailText.Text = "正在处理，请等待完成或先点击「取消」。";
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
        StageText.Text = "准备安装";
        BytesText.Text = string.Empty;
        DetailText.Foreground = MutedBrush;
        DetailText.Text = "正在准备…";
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

            _phase = Phase.Done;
            _target = 1;
            ProgressLine.StepIndex = 3;
            ProgressLine.State = AuroraState.Success;
            StageText.Text = "全部完成";
            DetailText.Text = string.Empty;
            var s = _stats;
            BytesText.Text = s is { FileCount: > 0 }
                ? $"{s.FileCount} 个文件 · {s.InstalledBytes / 1048576.0:0.0} MB 已就绪"
                : "已就绪";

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
            StageText.Text = "准备安装";
            BytesText.Text = string.Empty;
            DetailText.Foreground = MutedBrush;
            DetailText.Text = "已取消安装，没有留下半成品文件。";
        }
        catch (Exception ex)
        {
            _phase = Phase.Error;
            ProgressLine.State = AuroraState.Error;
            StageText.Text = "安装失败";
            BytesText.Text = string.Empty;
            DetailText.Foreground = ErrorBrush;
            DetailText.Text = ex.Message;
            ToolTip.SetTip(DetailText, ex.Message);
            UpdateDestHint();
            ApplyErrorUi("重试安装");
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
                ShowErrorOnDetail("未找到 LookView.exe，请重新安装。");
                return false;
            }
            Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                WorkingDirectory = _installDir,
                UseShellExecute = true
            });
            return true;
        }
        catch (Exception ex)
        {
            ShowErrorOnDetail("启动 LookView 失败：" + ex.Message);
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
        StageText.Text = "准备卸载";
        BytesText.Text = string.Empty;
        DetailText.Foreground = MutedBrush;
        DetailText.Text = "正在检查安装目录…";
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
            StageText.Text = "全部完成";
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
            StageText.Text = "准备卸载";
            DetailText.Foreground = MutedBrush;
            if (!SafeFileExists(Path.Combine(_uninstallDir, "LookView.exe")))
            {
                _pendingCleanupDir = _uninstallDir;
                PrimaryButton.IsEnabled = false;
                DestHint.Text = "部分程序文件已移除；关闭窗口后将清理剩余安装目录。";
                DetailText.Text = "已取消卸载（部分文件已移除）。";
            }
            else
            {
                DetailText.Text = "已取消卸载。";
            }
        }
        catch (Exception ex)
        {
            _phase = Phase.Error;
            ProgressLine.State = AuroraState.Error;
            StageText.Text = "卸载未完成";
            DetailText.Foreground = ErrorBrush;
            DetailText.Text = ex.Message;
            ToolTip.SetTip(DetailText, ex.Message);
            if (!SafeFileExists(Path.Combine(_uninstallDir, "LookView.exe")))
            {
                _pendingCleanupDir = _uninstallDir;
                DestHint.Text = "程序文件已大部分移除，关闭窗口后将清理剩余安装目录。";
            }
            else
            {
                DestHint.Text = "部分项目未能移除，请先关闭 LookView 后重试。";
            }
            ApplyErrorUi("重试卸载");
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
        SecondaryButton.Content = "取消";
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
            PrimaryButton.Content = "卸载 LookView";
            PrimaryButton.IsEnabled = SafeFileExists(Path.Combine(_uninstallDir, "LookView.exe"));
        }
        else
        {
            PrimaryButton.Content = "立即安装";
            PrimaryButton.IsEnabled = true;
        }
    }

    private void ApplyBusyUi()
    {
        PrimaryButton.IsVisible = true;
        PrimaryButton.IsEnabled = false;
        PrimaryButton.Content = _uninstallMode ? "正在卸载…" : "正在安装…";
        SecondaryButton.Content = "取消";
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
        SecondaryButton.Content = "关闭";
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
        HeadlineText.Text = "安装完成";
        SubText.Text = _associateImages
            ? "LookView 已安装，图片图标已生效。Windows 不允许程序直接修改默认应用，请在已打开的「默认应用」页面点选图片类型（如 .jpg），选择 LookView 并设为默认。"
            : "LookView 已安装到你的电脑。双击任意图片或 CAD 图纸即可开始使用。";
        DestHint.Text = $"已安装 v{InstallerEngine.AppVersion} · 可在 Windows「设置 → 应用」中随时卸载";
        ChangeDirButton.IsEnabled = false;
        OptionsPanel.IsVisible = false;
        OpenDefaultAppsButton.IsVisible = _associateImages;
        OpenFolderButton.IsVisible = true;
        FootNote.IsVisible = false;
        SecondaryButton.Content = "完成";
        SecondaryButton.IsEnabled = true;
        PrimaryButton.IsVisible = true;
        PrimaryButton.Content = "启动 LookView";
        PrimaryButton.IsEnabled = true;
        DetailText.Foreground = MutedBrush;
        DetailText.Text = string.Empty;
        ToolTip.SetTip(DetailText, null);
    }

    private void ApplyUninstallDoneUi(bool removedUserData)
    {
        HeadlineText.Text = "卸载完成";
        SubText.Text = "LookView 已从这台电脑移除。关闭此窗口后将自动清理安装目录。";
        DestHint.Text = removedUserData ? "已一并删除设置、缓存与日志" : "设置、缓存与日志已保留";
        ChangeDirButton.IsEnabled = false;
        OptionsPanel.IsVisible = false;
        OpenDefaultAppsButton.IsVisible = false;
        OpenFolderButton.IsVisible = false;
        FootNote.IsVisible = false;
        SecondaryButton.Content = "完成";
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