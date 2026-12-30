using System.Runtime.InteropServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using LookView.App.Services;
using LookView.Core;
using LookView.Imaging;
using Microsoft.VisualBasic.FileIO;

namespace LookView.App.Views;

public partial class MainWindow : Window
{
    private readonly AppPaths _paths;
    private readonly SettingsStore _settingsStore;
    private readonly AppSettings _settings;
    private readonly ImageLoader _loader;
    private readonly DispatcherTimer _toastTimer;

    // View state
    private string? _currentPath;
    private bool _hasImage;
    private ImageLoadResult? _lastLoadResult;
    private int _imgW;
    private int _imgH;
    private double _zoom = 1.0;
    private double _panX, _panY;
    private int _rotation; // 0, 90, 180, 270 clockwise
    private bool _fitMode = true;
    private bool _infoVisible;
    private bool _isFullscreen;
    private WindowState _stateBeforeFullscreen = WindowState.Normal;
    private long _currentFileSize;

    // Load pipeline
    private int _loadGeneration;
    private CancellationTokenSource? _loadCts;
    private readonly Dictionary<string, ImageLoadResult> _preload = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _inflight = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _cacheGate = new();
    private volatile int _preloadGeneration;
    private FileNavigator? _navigator;
    private int _navigatorIndex = -1;
    private bool _adHocNavigator;
    private DateTime _loadStartedUtc;
    private DispatcherTimer? _loadingTimer;

    // Message panel actions
    private Action? _messageAction;
    private Action? _messageSecondaryAction;
    private Action? _messageTertiaryAction;
    private string? _errorDetail;

    // Panning
    private bool _panning;
    private Point _panStartPointer;
    private double _panStartPanX, _panStartPanY;

    // CAD layout switching (null = model space)
    private string? _cadLayout;
    private List<string> _cadLayouts = new();
    private bool _cadLayoutsQueried;
    private bool _cadLayoutBusy;

    // Delete / rename guards
    private bool _deleting;
    private long _lastDeleteTicks;

    // Tiled loading for huge images
    private TiledImageSource? _tiled;
    private readonly Dictionary<long, Image> _tileCache = new();
    private readonly Queue<(long Key, Image Img)> _tileOrder = new();
    private readonly Dictionary<long, int> _tileFailures = new();
    private int _tileGen;
    private int _tileLevelIndex = -1;
    private DispatcherTimer? _tileTimer;

    // Animation
    private AnimationData? _animation;
    private WriteableBitmap? _animBitmap;
    private DispatcherTimer? _animTimer;
    private int _animFrame;
    private int _animLoopsDone;
    private bool _animPlaying;
    private bool _animPaused;
    private bool _animFinished;

    private static IBrush? _checkerBrush;

    public MainWindow()
    {
        InitializeComponent();

        _paths = AppPaths.Create();
        _paths.EnsureDataDirectories();
        Log.Attach(_paths);
        _settingsStore = new SettingsStore(_paths);
        _settings = _settingsStore.Load();
        _loader = new ImageLoader(_paths);

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2200) };
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); ToastBorder.IsVisible = false; };

        Width = _settings.WindowWidth;
        Height = _settings.WindowHeight;
        if (_settings.WindowX is int wx && _settings.WindowY is int wy)
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = new PixelPoint(wx, wy);
        }
        Topmost = _settings.AlwaysOnTop;
        _infoVisible = _settings.ShowInfoPanel;
        InfoPanel.IsVisible = false;

        ApplyBackground();
        ApplyLanguage();
        ApplyBadgeVisibility();
        UpdatePinVisual();
        RefreshEmptyPanel();
        UpdateToolbarState();

        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DragLeaveEvent, OnDragLeave);
        AddHandler(DragDrop.DropEvent, OnDrop);

        Opened += OnOpened;
        Closing += OnClosing;
        SizeChanged += (_, e) => UpdateToolbarHint(e.NewSize.Width);

        ViewportHost.SizeChanged += (_, _) =>
        {
            if (!_hasImage) return;
            if (_fitMode) LayoutImage(resetPan: true);
            else ApplyTransform();
        };
        ViewportHost.PointerWheelChanged += OnWheel;
        ViewportHost.PointerPressed += OnViewportPointerPressed;
        ViewportHost.PointerMoved += OnViewportPointerMoved;
        ViewportHost.PointerReleased += OnViewportPointerReleased;
        ViewportHost.PointerCaptureLost += (_, _) => EndPan();
        ViewportHost.DoubleTapped += OnViewportDoubleTapped;
    }

    // =====================================================================
    // Localization
    // =====================================================================

    /// <summary>Refresh every visible caption/tooltip after the UI language changes.</summary>
    private void ApplyLanguage()
    {
        try { FlowDirection = Loc.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight; } catch { }

        PinButton.Content = Loc.T("app.pin");
        ToolTip.SetTip(PinButton, Loc.T("tip.pin"));
        ToolTip.SetTip(MinButton, Loc.T("tip.min"));
        ToolTip.SetTip(MaxButton, Loc.T("tip.max"));
        ToolTip.SetTip(CloseButton, Loc.T("tip.close"));

        OpenText.Text = Loc.T("btn.open");
        ToolTip.SetTip(OpenButton, Loc.T("tip.open"));
        OpenFolderButton.Content = Loc.T("btn.folder");
        ToolTip.SetTip(OpenFolderButton, Loc.T("tip.folder"));

        PrevText.Text = Loc.T("btn.prev");
        ToolTip.SetTip(PrevButton, Loc.T("tip.prev"));
        NextText.Text = Loc.T("btn.next");
        ToolTip.SetTip(NextButton, Loc.T("tip.next"));

        ToolTip.SetTip(ZoomOutButton, Loc.T("tip.zoom_out"));
        ToolTip.SetTip(ZoomInButton, Loc.T("tip.zoom_in"));
        ToolTip.SetTip(ZoomLabel, Loc.T("tip.zoom_label"));
        FitText.Text = Loc.T("btn.fit");
        ToolTip.SetTip(FitButton, Loc.T("tip.fit"));
        RotateText.Text = Loc.T("btn.rotate");
        ToolTip.SetTip(RotateButton, Loc.T("tip.rotate"));
        LayoutButton.Content = Loc.T("btn.layout");
        ToolTip.SetTip(LayoutButton, Loc.T("tip.layout_cad"));
        DeleteText.Text = Loc.T("btn.delete");
        ToolTip.SetTip(DeleteButton, Loc.T("tip.delete"));
        InfoText.Text = Loc.T("btn.info");
        ToolTip.SetTip(InfoButton, Loc.T("tip.info"));
        FullscreenText.Text = Loc.T("btn.fullscreen");
        ToolTip.SetTip(FullscreenButton, Loc.T("tip.fullscreen"));
        HelpText.Text = Loc.T("btn.help");
        ToolTip.SetTip(HelpButton, Loc.T("tip.help"));
        SettingsButton.Content = Loc.T("btn.settings");
        ToolTip.SetTip(SettingsButton, Loc.T("tip.settings"));
        ToolbarHint.Text = Loc.T("tip.toolbar_hint");

        EmptyTagline.Text = Loc.T("empty.tagline");
        EmptyOpenButton.Content = Loc.T("empty.open");
        EmptyFolderButton.Content = Loc.T("empty.folder");
        EmptyHelpButton.Content = Loc.T("empty.help");
        EmptyDrop.Text = Loc.T("empty.drop");
        EmptyBuiltin.Text = Loc.T("empty.builtin");
        EmptyPacks.Text = Loc.T("empty.packs");
        ToolTip.SetTip(PacksStatusButton, Loc.T("empty.packs_tip"));
        RecentHeader.Text = Loc.T("empty.recent");
        RecentClearButton.Content = Loc.T("empty.clear");
        ToolTip.SetTip(RecentClearButton, Loc.T("empty.clear_tip"));

        DropTitle.Text = Loc.T("drop.title");
        DropSub.Text = Loc.T("drop.sub");

        LoadingCancelButton.Content = Loc.T("loading.cancel");
        ToolTip.SetTip(LoadingCancelButton, Loc.T("loading.cancel_tip"));
        MessageHomeButton.Content = Loc.T("message.home");
        ToolTip.SetTip(MessageHomeButton, Loc.T("message.home_tip"));

        InfoHeader.Text = Loc.T("info.title");
        InfoCopyPathButton.Content = Loc.T("info.copy");
        ToolTip.SetTip(InfoCopyPathButton, Loc.T("info.copy_tip"));
        InfoRevealButton.Content = Loc.T("info.reveal");
        ToolTip.SetTip(InfoRevealButton, Loc.T("info.reveal_tip"));

        if (!_hasImage)
        {
            TitleText.Text = Loc.T("empty.tagline");
            StatusNav.Text = Loc.T("status.none");
        }
        UpdateAnimButton();
        RefreshEmptyPanel();
        UpdateToolbarState();
        // 切换语言后状态栏与信息面板的 EXIF/格式文案也要立刻跟随，而不是等下一次翻图。
        if (_hasImage)
        {
            UpdateStatus();
            if (_lastLoadResult is not null) UpdateInfoPanel(_lastLoadResult);
        }
    }

    // =====================================================================
    // Startup / shutdown
    // =====================================================================

    /// <summary>窗口较窄时隐藏工具栏右侧的操作提示，优先保证“帮助 / 设置”等所有按钮完整可见。</summary>
    private void UpdateToolbarHint(double width)
    {
        try
        {
            ToolbarHint.IsVisible = WindowState == WindowState.Maximized || WindowState == WindowState.FullScreen || width >= 1600;
        }
        catch { /* 布局尚未就绪时忽略 */ }
    }

    private void OnOpened(object? sender, EventArgs e)
    {
        UpdateToolbarHint(Bounds.Width);
        // Clamp to the screen the window is on (first run on a 1366x768 laptop, DPI scaling, multi-monitor…).
        try
        {
            var primary = Screens.Primary;
            var current = Screens.ScreenFromWindow(this) ?? primary;
            if (current is not null)
            {
                // Avalonia Width/Height are DIPs; convert the screen's working area from physical pixels to DIPs too.
                double sw = current.WorkingArea.Width / current.Scaling;
                double sh = current.WorkingArea.Height / current.Scaling;
                double maxW = Math.Max(MinWidth, sw * 0.96);
                double maxH = Math.Max(MinHeight, sh * 0.94);
                if (Width > maxW) Width = maxW;
                if (Height > maxH) Height = maxH;

                // Window.Position is in physical pixels while Width/Height are DIPs: convert with the screen scaling
                // and require the saved position to overlap some monitor (negative coordinates are valid for left/top monitors).
                double scale = current.Scaling > 0 ? current.Scaling : 1.0;
                var winRect = new PixelRect(Position.X, Position.Y,
                    (int)Math.Round(Width * scale), (int)Math.Round(Height * scale));
                bool visible = false;
                foreach (var screen in Screens.All)
                {
                    var wa = screen.WorkingArea;
                    int overlapX = Math.Min(winRect.X + winRect.Width, wa.X + wa.Width) - Math.Max(winRect.X, wa.X);
                    int overlapY = Math.Min(winRect.Y + winRect.Height, wa.Y + wa.Height) - Math.Max(winRect.Y, wa.Y);
                    if (overlapX >= 120 && overlapY >= 60) { visible = true; break; }
                }
                if (!visible && primary is not null)
                {
                    var wa = primary.WorkingArea;
                    double pScale = primary.Scaling > 0 ? primary.Scaling : 1.0;
                    int pw = Math.Min(wa.Width, (int)Math.Round(Width * pScale));
                    int ph = Math.Min(wa.Height, (int)Math.Round(Height * pScale));
                    Position = new PixelPoint(
                        wa.X + Math.Max(0, (wa.Width - pw) / 2),
                        wa.Y + Math.Max(0, (wa.Height - ph) / 2));
                }
            }
        }
        catch (Exception ex)
        {
            Log.Warn("调整窗口尺寸失败: " + ex.Message);
        }

        if (_settings.Maximized)
        {
            WindowState = WindowState.Maximized;
        }

        var start = Program.StartupArgs.FirstOrDefault(a => !a.StartsWith("--") && (File.Exists(a) || Directory.Exists(a)));
        if (start is not null)
        {
            if (Directory.Exists(start)) _ = OpenDirectoryAsync(start);
            else _ = LoadFileAsync(Path.GetFullPath(start));
        }
    }

    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        // 使仍在后台进行的加载/布局查询在完成时失效，避免回调触碰已关闭的窗口
        _loadGeneration++;
        _preloadGeneration++;
        CancelLoadToken();
        _loadingTimer?.Stop();
        _toastTimer.Stop();
        StopAnimation();
        ResetTiled();
        EndPan();
        var cts = _loadCts;
        _loadCts = null;
        cts?.Dispose();
        if (WindowState == WindowState.Normal)
        {
            _settings.WindowWidth = Bounds.Width;
            _settings.WindowHeight = Bounds.Height;
            _settings.WindowX = Position.X;
            _settings.WindowY = Position.Y;
        }
        _settings.Maximized = WindowState == WindowState.Maximized;
        _settings.ShowInfoPanel = _infoVisible;
        _settings.AlwaysOnTop = Topmost;
        _settingsStore.Save(_settings);
    }

    /// <summary>Opens a file or folder forwarded from another LookView invocation (file association, second launch, pipe).</summary>
    public void ApplyExternalLanguage(string code)
    {
        string normalized = Loc.Normalize(code);
        if (normalized == Loc.CurrentCode) return;
        _settings.Language = normalized;
        Loc.SetLanguage(normalized);
        SaveSettings();
        ApplyLanguage();
    }

    public void OpenFromExternal(string path)
    {
        BringToFront();
        if (Directory.Exists(path))
        {
            _ = OpenDirectoryAsync(path);
            return;
        }
        if (File.Exists(path)) _ = LoadFileAsync(path);
    }

    public void BringToFront()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    /// <summary>Last-resort UI handler: surface the problem as a toast + log line instead of crashing the window.</summary>
    public void HandleUnexpectedException(Exception ex)
    {
        try
        {
            HideLoading();
            ShowToast(Loc.F("toast.unexpected", ex.Message), 4200);
        }
        catch
        {
            // ignore
        }
    }

    // =====================================================================
    // Loading
    // =====================================================================

    private static string SafeTicks(string path)
    {
        try { return File.GetLastWriteTimeUtc(path).Ticks.ToString(); }
        catch { return "0"; }
    }

    private static string CacheKey(string path) => path.ToLowerInvariant() + "|" + SafeTicks(path);

    private void CancelLoadToken()
    {
        try { _loadCts?.Cancel(); } catch { /* ignore */ }
    }

    /// <returns>true 表示本次加载已成功提交（或由分块流程接管）；false 表示被取消、被更新的请求取代或失败。</returns>
    private async Task<bool> LoadFileAsync(string path, bool addToRecent = true, bool preserveView = false)
    {
        int gen = 0;
        try
        {
            path = Path.GetFullPath(path);
            bool sameFile = string.Equals(path, _currentPath, StringComparison.OrdinalIgnoreCase);
            // 注意：CAD 布局状态只在“新文件加载成功提交”后重置，取消/失败时保留当前图片的布局状态。
            gen = ++_loadGeneration;
            // A newer request supersedes the previous one: cancel its decode / extension-host process.
            var prev = _loadCts;
            _loadCts = new CancellationTokenSource();
            try { prev?.Cancel(); } catch { /* ignore */ }
            var ct = _loadCts.Token;

            TitleText.Text = Path.GetFileName(path);
            EmptyPanel.IsVisible = false;
            MessagePanel.IsVisible = false;
            ShowLoading(path);

            ImageLoadResult result;
            var key = CacheKey(path);
            ImageLoadResult? cached;
            lock (_cacheGate)
            {
                _preload.TryGetValue(key, out cached);
            }

            if (cached is not null && cached.Status == LoadStatus.Ok)
            {
                result = cached;
            }
            else
            {
                // Huge core rasters open through the tiled pipeline (fast overview first, detail tiles on demand).
                if (TiledImageSource.IsTiledCandidate(path, out _, out _) && await TryLoadTiledAsync(path, gen, addToRecent, preserveView, ct))
                {
                    return true;
                }
                if (gen != _loadGeneration) return false;
                var layout = sameFile ? _cadLayout : null;
                result = await Task.Run(() =>
                {
                    ct.ThrowIfCancellationRequested();
                    return _loader.Load(path, ImageLoader.DefaultMaxDimension, layout, null, ct);
                }, ct);
            }

            ct.ThrowIfCancellationRequested();
            if (gen != _loadGeneration) return false; // a newer request superseded this one
            HideLoading();
            _currentPath = path;
            if (!sameFile)
            {
                _cadLayout = null;
                _cadLayouts = new List<string>();
                _cadLayoutsQueried = false;
            }

            if (result.Status == LoadStatus.Ok && result.Pixels is not null)
            {
                ApplyImage(result.Pixels, preserveView && sameFile);
                StartAnimation(result.Animation);
                EnsureNavigator(path);
                UpdateAfterLoad(path, result, addToRecent);
                SchedulePreload();
                return true;
            }
            else if (result.Status == LoadStatus.NeedsExtensionPack)
            {
                ShowPackNeeded(path, result);
                EnsureNavigator(path);
                UpdateAfterMissing();
                return false;
            }
            else
            {
                ShowLoadError(path, result);
                EnsureNavigator(path);
                UpdateAfterMissing();
                return false;
            }
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer request, cancelled by the user, or the window is closing.
            if (gen == _loadGeneration)
            {
                HideLoading();
            }
            return false;
        }
        catch (Exception ex)
        {
            Log.Error("加载流程异常: " + path, ex);
            if (gen == _loadGeneration)
            {
                HideLoading();
                StopAnimation();
                ResetTiled();
                _hasImage = false;
                if (!string.Equals(_currentPath, path, StringComparison.OrdinalIgnoreCase))
                {
                    _cadLayout = null;
                    _cadLayouts = new List<string>();
                    _cadLayoutsQueried = false;
                }
                _currentPath = path;
                _currentFileSize = 0;
                MainImage.Source = null;
                MainImage.IsVisible = false;
                ShowLoadError(path, ImageLoadResult.Fail(LoadFailureKind.DecoderFailed, Loc.F("error.load_unexpected", ex.Message)));
                try { EnsureNavigator(path); } catch { /* ignore */ }
                UpdateAfterMissing();
            }
            return false;
        }
    }

    private void ShowLoading(string path)
    {
        LoadingPanel.IsVisible = true;
        _loadStartedUtc = DateTime.UtcNow;
        var spec = FormatRegistry.Find(path);
        var ext = Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
        LoadingTitle.Text = Loc.F("loading.opening", Path.GetFileName(path)) + (ext.Length > 0 ? $" ({ext})" : "");
        string hint = spec?.Pack switch
        {
            Packs.Cad => Loc.T("loading.cad"),
            Packs.Raster => Loc.T("loading.raster"),
            _ => "",
        };
        LoadingHint.Text = hint;
        LoadingHint.IsVisible = hint.Length > 0;
        LoadingElapsed.Text = "";
        LoadingCancelButton.IsVisible = false;
        if (_loadingTimer is null)
        {
            _loadingTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            _loadingTimer.Tick += (_, _) => UpdateLoadingElapsed();
        }
        _loadingTimer.Start();
    }

    private void UpdateLoadingElapsed()
    {
        if (!LoadingPanel.IsVisible) { _loadingTimer?.Stop(); return; }
        double sec = (DateTime.UtcNow - _loadStartedUtc).TotalSeconds;
        LoadingElapsed.Text = sec >= 0.8 ? Loc.F("loading.elapsed", sec) : "";
        LoadingCancelButton.IsVisible = sec >= 1.0;
    }

    private void HideLoading()
    {
        LoadingPanel.IsVisible = false;
        _loadingTimer?.Stop();
    }

    /// <summary>User pressed "取消 (Esc)" or Esc while loading: invalidate the request and return to the previous state.</summary>
    private void CancelLoad()
    {
        if (!LoadingPanel.IsVisible) return;
        _loadGeneration++;
        CancelLoadToken();
        HideLoading();
        if (_hasImage && _currentPath is not null)
        {
            TitleText.Text = Path.GetFileName(_currentPath);
        }
        else
        {
            ShowEmptyState();
        }
        ShowToast(Loc.T("toast.load_cancelled"));
    }

    private void ApplyImage(DecodedPixels px, bool preserveView = false)
    {
        StopAnimation();
        ResetTiled();
        bool keepView = preserveView && _hasImage;
        var writeable = new WriteableBitmap(new PixelSize(px.Width, px.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (var fb = writeable.Lock())
        {
            int rowBytes = px.Width * 4;
            if (fb.RowBytes == rowBytes)
            {
                Marshal.Copy(px.Bgra, 0, fb.Address, px.Bgra.Length);
            }
            else
            {
                for (int y = 0; y < px.Height; y++)
                {
                    Marshal.Copy(px.Bgra, y * rowBytes, fb.Address + y * fb.RowBytes, rowBytes);
                }
            }
        }

        MainImage.Source = writeable;
        MainImage.IsVisible = true;
        _imgW = px.Width;
        _imgH = px.Height;
        _hasImage = true;
        EmptyPanel.IsVisible = false;
        MessagePanel.IsVisible = false;
        InfoPanel.IsVisible = _infoVisible;
        if (keepView)
        {
            // e.g. switching CAD layouts: keep rotation, zoom and position instead of snapping back to "fit".
            if (_fitMode) LayoutImage(resetPan: true);
            else ApplyTransform();
        }
        else
        {
            _rotation = 0;
            _panX = _panY = 0;
            _fitMode = true;
            LayoutImage(resetPan: true);
        }
    }

    // =====================================================================
    // Tiled loading for very large images
    // =====================================================================

    private async Task<bool> TryLoadTiledAsync(string path, int gen, bool addToRecent, bool preserveView, CancellationToken ct)
    {
        var session = await Task.Run(() =>
        {
            try { return TiledImageSource.TryOpen(path, out _); }
            catch (Exception ex) { Log.Warn("打开分块图源失败: " + ex.Message); return null; }
        }, ct);
        if (gen != _loadGeneration)
        {
            session?.Dispose();
            return true;
        }
        if (session is null) return false;

        try
        {
            DecodedPixels? overview = null;
            await Task.Run(() =>
            {
                try { overview = session.GetOverview(); }
                catch (Exception ex) { Log.Warn("生成大图预览失败: " + ex.Message); }
            }, ct);
            if (gen != _loadGeneration)
            {
                session.Dispose();
                return true;
            }
            if (overview is null)
            {
                session.Dispose();
                return false;
            }

            HideLoading();
            if (!string.Equals(path, _currentPath, StringComparison.OrdinalIgnoreCase))
            {
                _cadLayout = null;
                _cadLayouts = new List<string>();
                _cadLayoutsQueried = false;
            }
            _currentPath = path;
            ApplyImage(overview, preserveView);
            // Coordinate space is the native pixel grid so that 100% means 1:1; the overview bitmap is stretched to it.
            _imgW = session.Width;
            _imgH = session.Height;
            _tiled = session;
            TileLayer.IsVisible = true;
            _tileLevelIndex = -1;
            _tileFailures.Clear();
            LayoutImage(resetPan: true);
            ScheduleTiles(0);

            var spec = FormatRegistry.Find(path);
            var res = ImageLoadResult.Ok(overview, FormatRegistry.LocalizedDisplayName(spec));
            EnsureNavigator(path);
            UpdateAfterLoad(path, res, addToRecent);
            SchedulePreload();
            return true;
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    private void ResetTiled()
    {
        _tileGen++;
        if (_tileTimer is not null)
        {
            _tileTimer.Stop();
            _tileTimer = null;
        }
        TileLayer.Children.Clear();
        foreach (var img in _tileCache.Values) img.Source = null;
        _tileCache.Clear();
        _tileOrder.Clear();
        _tileFailures.Clear();
        TileLayer.IsVisible = false;
        TileLayer.RenderTransform = null;
        _tileLevelIndex = -1;
        _tiled?.Dispose();
        _tiled = null;
    }

    private void ScheduleTiles(int delayMs)
    {
        if (_tiled is null) return;
        if (_tileTimer is null)
        {
            _tileTimer = new DispatcherTimer();
            _tileTimer.Tick += (_, _) => { _tileTimer?.Stop(); UpdateTiles(); };
        }
        _tileTimer.Stop();
        _tileTimer.Interval = TimeSpan.FromMilliseconds(delayMs);
        _tileTimer.Start();
    }

    private void UpdateTiles()
    {
        var src = _tiled;
        if (src is null || !_hasImage) return;
        double vw = ViewportHost.Bounds.Width, vh = ViewportHost.Bounds.Height;
        if (vw <= 1 || vh <= 1 || _imgW <= 0 || _imgH <= 0) return;

        // Visible rectangle in image coordinates: map the four viewport corners back through the inverse transform.
        double rad = _rotation * Math.PI / 180.0;
        double cos = Math.Cos(rad), sin = Math.Sin(rad);
        double cx = _imgW / 2.0, cy = _imgH / 2.0;
        double vcx = vw / 2.0 + _panX, vcy = vh / 2.0 + _panY;
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        foreach (var (sx, sy) in new[] { (0.0, 0.0), (vw, 0.0), (0.0, vh), (vw, vh) })
        {
            double dx = sx - vcx, dy = sy - vcy;
            double ux = (dx * cos + dy * sin) / _zoom;
            double uy = (-dx * sin + dy * cos) / _zoom;
            double px = ux + cx, py = uy + cy;
            minX = Math.Min(minX, px); maxX = Math.Max(maxX, px);
            minY = Math.Min(minY, py); maxY = Math.Max(maxY, py);
        }
        minX = Math.Max(0, minX); minY = Math.Max(0, minY);
        maxX = Math.Min(_imgW, maxX); maxY = Math.Min(_imgH, maxY);
        if (maxX <= minX || maxY <= minY) return;

        // Pick the coarsest level that still provides at least ~1 level pixel per device pixel:
        // a level pixel covers (imgW / levelW) image px, which at `zoom` spans zoom * imgW / levelW screen px.
        double needW = _imgW * _zoom;
        int chosen = src.FinestLevelIndex;
        for (int i = src.Levels.Count - 1; i >= 0; i--)
        {
            if (src.Levels[i].Width >= needW * 0.9) { chosen = i; break; }
        }

        if (chosen == src.OverviewLevelIndex)
        {
            // The whole-image preview already covers this zoom; tiles would add nothing.
            if (_tileLevelIndex != chosen)
            {
                _tileLevelIndex = chosen;
                TileLayer.Children.Clear();
                _tileCache.Clear();
                _tileOrder.Clear();
                _tileFailures.Clear();
            }
            return;
        }

        if (chosen != _tileLevelIndex)
        {
            _tileLevelIndex = chosen;
            TileLayer.Children.Clear();
            _tileCache.Clear();
            _tileOrder.Clear();
            _tileFailures.Clear();
        }

        var lv = src.Levels[chosen];
        double scale = (double)_imgW / lv.Width;          // image px per level px
        double tileImg = TiledImageSource.TileSize * scale; // image px covered by one tile
        var grid = src.TileGrid(chosen);
        int c0 = Math.Max(0, (int)Math.Floor(minX / tileImg) - 1);
        int c1 = Math.Min(grid.Cols - 1, (int)Math.Floor(maxX / tileImg) + 1);
        int r0 = Math.Max(0, (int)Math.Floor(minY / tileImg) - 1);
        int r1 = Math.Min(grid.Rows - 1, (int)Math.Floor(maxY / tileImg) + 1);

        int gen = _tileGen;
        for (int r = r0; r <= r1; r++)
        {
            for (int c = c0; c <= c1; c++)
            {
                long key = ((long)chosen << 48) | ((long)c << 24) | (long)(uint)r;
                if (_tileCache.ContainsKey(key)) continue;
                // Give up on a tile after two failed attempts (the stretched overview stays visible underneath).
                if (_tileFailures.TryGetValue(key, out var failed) && failed >= 2) continue;

                // Reserve a hidden placeholder so the same tile is not requested twice while decoding.
                var placeholder = new Image { Width = tileImg, Height = tileImg, Stretch = Stretch.Fill, IsVisible = false };
                Canvas.SetLeft(placeholder, c * tileImg);
                Canvas.SetTop(placeholder, r * tileImg);
                TileLayer.Children.Add(placeholder);
                _tileCache[key] = placeholder;
                _tileOrder.Enqueue((key, placeholder));

                int cc = c, rr = r, level = chosen;
                _ = Task.Run(() =>
                {
                    DecodedPixels? tile = null;
                    try { tile = src.GetTile(level, cc, rr); } catch (Exception ex) { Log.Warn("分块解码失败: " + ex.Message); }
                    Dispatcher.UIThread.Post(() =>
                    {
                        // A stale async result must not touch a newer placeholder that reused the same key.
                        if (gen != _tileGen || !_tileCache.TryGetValue(key, out var img) || !ReferenceEquals(img, placeholder)) return;
                        if (tile is null)
                        {
                            DropTile(key, img);
                            _tileFailures[key] = _tileFailures.TryGetValue(key, out var n) ? n + 1 : 1;
                            return;
                        }
                        try
                        {
                            img.Source = ToWriteableBitmap(tile);
                            img.Width = tile.Width * scale;
                            img.Height = tile.Height * scale;
                            img.IsVisible = true;
                            _tileFailures.Remove(key);
                        }
                        catch (Exception ex)
                        {
                            Log.Warn("分块显示失败: " + ex.Message);
                            DropTile(key, img);
                            _tileFailures[key] = _tileFailures.TryGetValue(key, out var n) ? n + 1 : 1;
                        }
                    });
                });
            }
        }

        // Bound live tile memory (~1 MB each): drop oldest entries first.
        // Only drop the entry if the queued placeholder is still the active one for that key
        // (failed/retried tiles leave stale queue entries behind, and keys can be reused).
        while (_tileOrder.Count > 96)
        {
            var old = _tileOrder.Dequeue();
            if (_tileCache.TryGetValue(old.Key, out var current) && ReferenceEquals(current, old.Img))
                DropTile(old.Key, current);
        }
    }

    /// <summary>Removes a tile (placeholder or failed one) so it can be requested again later.</summary>
    private void DropTile(long key, Image img)
    {
        if (img.Parent is Canvas parent) parent.Children.Remove(img);
        img.Source = null;
        _tileCache.Remove(key);
    }

    private static WriteableBitmap ToWriteableBitmap(DecodedPixels px)
    {
        var writeable = new WriteableBitmap(new PixelSize(px.Width, px.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        using var fb = writeable.Lock();
        int rowBytes = px.Width * 4;
        if (fb.RowBytes == rowBytes)
        {
            Marshal.Copy(px.Bgra, 0, fb.Address, px.Bgra.Length);
        }
        else
        {
            for (int y = 0; y < px.Height; y++)
            {
                Marshal.Copy(px.Bgra, y * rowBytes, fb.Address + y * fb.RowBytes, rowBytes);
            }
        }
        return writeable;
    }

    private void EnsureNavigator(string path)
    {
        // Ad-hoc list from multi-select open / multi-file drop: keep it while the file is part of it.
        if (_adHocNavigator && _navigator is not null && _navigator.IndexOf(path) >= 0)
        {
            _navigatorIndex = _navigator.IndexOf(path);
            return;
        }
        _adHocNavigator = false;

        var dir = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(dir))
        {
            _navigator = null;
            _navigatorIndex = -1;
            return;
        }

        if (_navigator is null || !string.Equals(_navigator.Directory, dir, StringComparison.OrdinalIgnoreCase))
        {
            _navigator = FileNavigator.Load(dir, _settings.SortMode);
        }

        if (_navigator.IndexOf(path) < 0 && File.Exists(path))
        {
            // File was created after the folder listing was built (or is hidden): rebuild the listing.
            _navigator = FileNavigator.Load(dir, _settings.SortMode);
        }
        _navigatorIndex = _navigator.IndexOf(path);
    }

    private void UpdateAfterLoad(string path, ImageLoadResult result, bool addToRecent)
    {
        _lastLoadResult = result;
        _currentFileSize = SafeLength(path);
        _settings.LastFolder = Path.GetDirectoryName(path);
        if (addToRecent)
        {
            _settings.AddRecent(path);
            _settingsStore.Save(_settings);
        }
        TitleText.Text = Path.GetFileName(path);
        UpdateInfoPanel(result);
        UpdateStatus();
        UpdateToolbarState();
    }

    private static long SafeLength(string path)
    {
        try { return new FileInfo(path).Length; }
        catch { return 0; }
    }

    private void UpdateAfterMissing()
    {
        _lastLoadResult = null;
        InfoPanel.IsVisible = false;
        InfoContent.Children.Clear();
        UpdateToolbarState();
    }

    // =====================================================================
    // Empty / message states
    // =====================================================================

    private void ShowEmptyState()
    {
        CancelLoadToken();
        StopAnimation();
        ResetTiled();
        EndPan();
        _loadGeneration++;
        HideLoading();
        DropOverlay.IsVisible = false;
        _hasImage = false;
        _lastLoadResult = null;
        _currentPath = null;
        _currentFileSize = 0;
        _imgW = _imgH = 0;
        _rotation = 0;
        _fitMode = true;
        _zoom = 1.0;
        _panX = _panY = 0;
        // 回到起始页后不再保留上一个文件夹的导航列表，避免空态下 ←/→ 或上一张/下一张仍可触发。
        _navigator = null;
        _navigatorIndex = -1;
        _adHocNavigator = false;
        _cadLayout = null;
        _cadLayouts = new List<string>();
        _cadLayoutsQueried = false;
        _messageAction = null;
        _messageSecondaryAction = null;
        _messageTertiaryAction = null;
        _errorDetail = null;
        MainImage.Source = null;
        MainImage.IsVisible = false;
        MessagePanel.IsVisible = false;
        EmptyPanel.IsVisible = true;
        InfoPanel.IsVisible = false;
        InfoContent.Children.Clear();
        TitleText.Text = Loc.T("empty.tagline");
        StatusNav.Text = Loc.T("status.none");
        ToolTip.SetTip(StatusNav, null);
        StatusCenter.Text = "";
        StatusRight.Text = "";
        UpdateToolbarState();
        RefreshEmptyPanel();
    }

    private void RefreshEmptyPanel()
    {
        RecentPanel.Children.Clear();
        if (_settings.PruneRecent()) SaveSettings();
        var recent = _settings.RecentFiles.Where(File.Exists).Take(6).ToList();
        RecentHeader.IsVisible = recent.Count > 0;
        RecentClearButton.IsVisible = recent.Count > 0;
        foreach (var path in recent)
        {
            string name = Path.GetFileName(path);
            string dir = Path.GetDirectoryName(path) ?? "";
            var btn = new Button
            {
                Classes = { "recent" },
                Content = new StackPanel
                {
                    Spacing = 2,
                    Children =
                    {
                        new TextBlock { Text = name, FontSize = 12.5, Foreground = new SolidColorBrush(Color.Parse("#DCE1EA")), TextTrimming = TextTrimming.CharacterEllipsis },
                        new TextBlock { Text = dir, FontSize = 11, Foreground = new SolidColorBrush(Color.Parse("#77808F")), TextTrimming = TextTrimming.CharacterEllipsis },
                    },
                },
                Tag = path,
            };
            ToolTip.SetTip(btn, path);
            btn.Click += (_, _) => { if (btn.Tag is string p) _ = LoadFileAsync(p); };

            var reveal = new Button { Classes = { "mini" }, Content = "↗", Tag = path };
            ToolTip.SetTip(reveal, Loc.T("recent.reveal_tip"));
            reveal.Click += (_, _) => { if (reveal.Tag is string p) SystemActions.RevealInExplorer(p); };

            var remove = new Button { Classes = { "mini" }, Content = "✕", Tag = path };
            ToolTip.SetTip(remove, Loc.T("recent.remove_tip"));
            remove.Click += (_, _) =>
            {
                if (remove.Tag is string p && _settings.RemoveRecent(p))
                {
                    SaveSettings();
                    RefreshEmptyPanel();
                }
            };

            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
            row.Children.Add(btn);
            row.Children.Add(reveal);
            row.Children.Add(remove);
            RecentPanel.Children.Add(row);
        }

        bool raster = _paths.IsPackInstalled(Packs.Raster);
        bool cad = _paths.IsPackInstalled(Packs.Cad);
        PacksStatusButton.Content = Loc.F("pack.status_bar",
            raster ? Loc.T("common.installed") : Loc.T("common.not_installed"),
            cad ? Loc.T("common.installed") : Loc.T("common.not_installed"));
    }

    private void ShowPackNeeded(string path, ImageLoadResult result)
    {
        StopAnimation();
        ResetTiled();
        _hasImage = false;
        MainImage.Source = null;
        MainImage.IsVisible = false;
        EmptyPanel.IsVisible = false;
        HideLoading();

        string pack = result.RequiredPack ?? Packs.Cad;
        string packName = Packs.DisplayName(pack);
        string formatName = FormatRegistry.LocalizedDisplayName(FormatRegistry.Find(path));
        string packDir = Path.Combine(_paths.ExtensionsDir, pack);
        string exeName = pack == Packs.Cad ? "LookView.Ext.Cad.exe" : "LookView.Ext.Raster.exe";

        MessageIcon.Text = Loc.T("pack.icon");
        MessageTitle.Text = Loc.F("pack.needed_title", packName);
        MessageBody.Text = Loc.F("pack.needed_body", Path.GetFileName(path), formatName, packDir, exeName, AppInfo.ReleasesUrl, AppInfo.Version);

        _messageAction = () => SystemActions.OpenUrl(AppInfo.ReleasesUrl);
        _messageSecondaryAction = () => SystemActions.OpenFolder(packDir, create: true);
        _messageTertiaryAction = () => _ = LoadFileAsync(path);
        _errorDetail = null;
        MessageAction.Content = Loc.T("action.download_pack");
        MessageSecondary.Content = Loc.T("action.open_pack_dir");
        MessageTertiary.Content = Loc.T("common.retry");
        MessagePanel.IsVisible = true;

        TitleText.Text = Path.GetFileName(path);
        StatusNav.Text = Loc.T("status.pack_needed");
        StatusCenter.Text = "";
        StatusRight.Text = "";
    }

    private void ShowLoadError(string path, ImageLoadResult result)
    {
        StopAnimation();
        ResetTiled();
        _hasImage = false;
        MainImage.Source = null;
        MainImage.IsVisible = false;
        EmptyPanel.IsVisible = false;
        HideLoading();

        var (title, suggestion) = result.FailureKind switch
        {
            LoadFailureKind.NotFound => (Loc.T("err.notfound.title"), Loc.T("err.notfound.body")),
            LoadFailureKind.AccessDenied => (Loc.T("err.access.title"), Loc.T("err.access.body")),
            LoadFailureKind.Unsupported => (Loc.T("err.unsupported.title"), Loc.T("err.unsupported.body")),
            LoadFailureKind.TooLarge => (Loc.T("err.toolarge.title"), Loc.T("err.toolarge.body")),
            LoadFailureKind.Corrupted => (Loc.T("err.corrupted.title"), Loc.T("err.corrupted.body")),
            LoadFailureKind.Timeout => (Loc.T("err.timeout.title"), Loc.T("err.timeout.body")),
            LoadFailureKind.ExtensionHost => (Loc.T("err.ext.title"), Loc.T("err.ext.body")),
            _ => (Loc.T("err.default.title"), Loc.T("err.default.body")),
        };

        MessageIcon.Text = result.FailureKind == LoadFailureKind.Timeout ? "⏱" : "!";
        MessageTitle.Text = title;
        _errorDetail = $"[{result.FailureKind}] {path}\n{result.Error ?? ""}";
        MessageBody.Text = $"{Path.GetFileName(path)}\n\n{suggestion}\n\n" + Loc.F("error.detail", result.Error ?? Loc.T("error.unknown"));
        _messageAction = () => _ = LoadFileAsync(path);
        _messageSecondaryAction = () => SystemActions.RevealInExplorer(path);
        _messageTertiaryAction = CopyErrorDetail;
        MessageAction.Content = Loc.T("common.retry");
        MessageSecondary.Content = Loc.T("action.reveal");
        MessageTertiary.Content = Loc.T("action.copy_error");
        MessagePanel.IsVisible = true;

        TitleText.Text = Path.GetFileName(path);
        StatusNav.Text = Loc.T("status.open_failed");
        StatusCenter.Text = "";
        StatusRight.Text = "";
    }

    private void CopyErrorDetail()
    {
        if (_errorDetail is null) return;
        _ = CopyTextAsync(_errorDetail, Loc.T("toast.copied_error"));
    }

    private async Task CopyTextAsync(string text, string okMessage)
    {
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null) return;
            await clipboard.SetTextAsync(text);
            ShowToast(okMessage);
        }
        catch (Exception ex)
        {
            Log.Warn("复制失败: " + ex.Message);
            ShowToast(Loc.F("toast.copy_failed", ex.Message));
        }
    }

    private void ShowToast(string text, int? durationMs = null)
    {
        ToastText.Text = text;
        ToastBorder.IsVisible = true;
        _toastTimer.Stop();
        // Longer messages stay on screen long enough to read.
        _toastTimer.Interval = TimeSpan.FromMilliseconds(durationMs ?? Math.Clamp(2200 + text.Length * 45, 2200, 4800));
        _toastTimer.Start();
    }

    // =====================================================================
    // Info panel
    // =====================================================================

    private void UpdateInfoPanel(ImageLoadResult result)
    {
        InfoContent.Children.Clear();
        if (_currentPath is null) return;

        var fi = new FileInfo(_currentPath);
        string name = fi.Name;
        string dir = fi.DirectoryName ?? "";
        string sizeText = Loc.T("info.unreadable");
        string modifiedText = Loc.T("info.unreadable");
        try
        {
            sizeText = FormatSize(fi.Length);
            modifiedText = fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss");
        }
        catch (Exception ex)
        {
            Log.Warn("读取文件信息失败: " + ex.Message);
        }
        AddInfoSection(Loc.T("info.sec.file"));
        AddInfoRow(Loc.T("info.name"), name);
        string fmt = FormatRegistry.LocalizedDisplayName(FormatRegistry.Find(_currentPath));
        AddInfoRow(Loc.T("info.format"), Loc.F("info.format_value", fmt, Path.GetExtension(_currentPath).TrimStart('.').ToUpperInvariant()));
        AddInfoRow(Loc.T("info.size"), sizeText);
        AddInfoRow(Loc.T("info.modified"), modifiedText);
        AddInfoRow(Loc.T("info.path"), dir);

        AddInfoSection(Loc.T("info.sec.image"));
        AddInfoRow(Loc.T("info.dimensions"), $"{_imgW} × {_imgH}");
        AddInfoRow(Loc.T("info.pixels"), $"{_imgW * (long)_imgH / 1_000_000.0:0.0} MP");
        AddInfoRow(Loc.T("info.decoder"), result.Decoder ?? "Skia");
        if (_tiled is not null)
        {
            var s = _tiled.FinestLevelScale;
            AddInfoRow(Loc.T("info.loading"), s > 1.001
                ? Loc.F("info.tiled_approx", 100 / s)
                : Loc.T("info.tiled_exact"));
        }
        if (result.Animation is { IsAnimated: true } anim)
        {
            string loops = anim.LoopCount == 0 ? Loc.T("info.loop_infinite") : Loc.F("info.loop_times", anim.LoopCount);
            double totalSec = anim.DelaysMs.Sum() / 1000.0;
            AddInfoRow(Loc.T("info.anim"), Loc.F("info.anim_value", anim.Frames.Count, loops, totalSec));
            if (anim.Truncated)
                AddInfoRow(Loc.T("info.hint"), Loc.F("info.anim_truncated", anim.Frames.Count));
        }

        try
        {
            var exif = ExifReader.Read(_currentPath);
            if (exif.Count > 0)
            {
                AddInfoSection(Loc.T("info.sec.exif"));
                foreach (var e in exif) AddInfoRow(e.Label, e.Value);
            }
        }
        catch (Exception ex)
        {
            Log.Warn("读取 EXIF 失败: " + ex.Message);
        }
    }

    private void AddInfoSection(string title)
    {
        InfoContent.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 11.5,
            FontWeight = FontWeight.SemiBold,
            Foreground = new SolidColorBrush(Color.Parse("#7C8594")),
            Margin = new Thickness(0, 12, 0, 4),
        });
    }

    private void AddInfoRow(string label, string value)
    {
        // Values are selectable so paths, camera data etc. can be copied right out of the panel.
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("86,*"), Margin = new Thickness(0, 1) };
        var l = new TextBlock { Text = label, FontSize = 11.5, Foreground = new SolidColorBrush(Color.Parse("#7C8594")), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Top };
        var v = new SelectableTextBlock { Text = value, FontSize = 12, Foreground = new SolidColorBrush(Color.Parse("#C9D0DC")), TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(v, 1);
        grid.Children.Add(l);
        grid.Children.Add(v);
        InfoContent.Children.Add(grid);
    }

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024) return bytes + " B";
        double kb = bytes / 1024.0;
        if (kb < 1024) return kb.ToString("0.0") + " KB";
        double mb = kb / 1024.0;
        if (mb < 1024) return mb.ToString("0.00") + " MB";
        return (mb / 1024.0).ToString("0.00") + " GB";
    }

    // =====================================================================
    // Zoom / pan / transform
    // =====================================================================

    private void LayoutImage(bool resetPan)
    {
        if (!_hasImage) return;
        if (resetPan) _panX = _panY = 0;

        double vw = ViewportHost.Bounds.Width;
        double vh = ViewportHost.Bounds.Height;
        if (vw <= 1 || vh <= 1) return;

        if (_fitMode)
        {
            bool rotated = (_rotation % 180) != 0;
            double iw = rotated ? _imgH : _imgW;
            double ih = rotated ? _imgW : _imgH;
            _zoom = Math.Min(vw / iw, vh / ih);
            _zoom = Math.Min(_zoom, 1.0);
            if (_zoom < 0.01) _zoom = 0.01;
            _panX = _panY = 0;
        }
        ApplyTransform();
    }

    /// <summary>Keeps at least ~72 px of the image inside the viewport so it can never be dragged completely out of sight.</summary>
    private void ClampPan(double vw, double vh)
    {
        bool rotated = (_rotation % 180) != 0;
        double dw = _zoom * (rotated ? _imgH : _imgW);
        double dh = _zoom * (rotated ? _imgW : _imgH);
        const double margin = 72;
        double mx = Math.Max(0, (dw + vw) / 2 - Math.Min(margin, dw / 2 + 1));
        double my = Math.Max(0, (dh + vh) / 2 - Math.Min(margin, dh / 2 + 1));
        _panX = Math.Clamp(_panX, -mx, mx);
        _panY = Math.Clamp(_panY, -my, my);
    }

    private void ApplyTransform()
    {
        if (!_hasImage) return;
        double vw = ViewportHost.Bounds.Width;
        double vh = ViewportHost.Bounds.Height;
        if (vw <= 1 || vh <= 1) return;

        ClampPan(vw, vh);

        double cx = _imgW / 2.0;
        double cy = _imgH / 2.0;

        // Single affine matrix (Avalonia row-vector form):
        //   x' = x*M11 + y*M21 + M31 ; y' = x*M12 + y*M22 + M32
        //   p' = zoom * RotateClockwise(rotation) * (p - imageCentre) + viewportCentre + pan
        double rad = _rotation * Math.PI / 180.0;
        double cos = Math.Cos(rad), sin = Math.Sin(rad);
        double m11 = _zoom * cos, m12 = _zoom * sin, m21 = -_zoom * sin, m22 = _zoom * cos;
        double tx = vw / 2.0 + _panX - (m11 * cx + m21 * cy);
        double ty = vh / 2.0 + _panY - (m12 * cx + m22 * cy);
        var matrix = new Matrix(m11, m12, m21, m22, tx, ty);

        MainImage.Width = _imgW;
        MainImage.Height = _imgH;
        MainImage.RenderTransform = new MatrixTransform(matrix);
        if (_tiled is not null)
        {
            TileLayer.Width = _imgW;
            TileLayer.Height = _imgH;
            TileLayer.RenderTransform = new MatrixTransform(matrix);
            ScheduleTiles(45);
        }
        ZoomLabel.Content = $"{Math.Round(_zoom * 100)}% ▾";
        UpdateStatusRight();
    }

    private void ZoomAt(Point pointer, double factor)
    {
        if (!_hasImage) return;
        double old = _zoom;
        double target = Math.Clamp(old * factor, 0.02, 32.0);
        if (Math.Abs(target - old) < 1e-6) return;

        double vw = ViewportHost.Bounds.Width;
        double vh = ViewportHost.Bounds.Height;
        _fitMode = false;

        // Keep the image point under the cursor stationary: screen = centre + pan + u * zoom (pan lives in screen space,
        // so the same formula also holds for rotated views; ClampPan in ApplyTransform keeps the image on screen).
        _panX = pointer.X - vw / 2.0 - (pointer.X - vw / 2.0 - _panX) * (target / old);
        _panY = pointer.Y - vh / 2.0 - (pointer.Y - vh / 2.0 - _panY) * (target / old);
        _zoom = target;
        ApplyTransform();
    }

    private void ZoomStep(double factor)
    {
        ZoomAt(new Point(ViewportHost.Bounds.Width / 2.0, ViewportHost.Bounds.Height / 2.0), factor);
    }

    private void SetZoomPercent(double zoom)
    {
        if (!_hasImage) return;
        _fitMode = false;
        double target = Math.Clamp(zoom, 0.02, 32.0);
        if (Math.Abs(target - _zoom) < 1e-6)
        {
            ApplyTransform();
            return;
        }
        ZoomAt(new Point(ViewportHost.Bounds.Width / 2.0, ViewportHost.Bounds.Height / 2.0), target / _zoom);
    }

    private void FitToWindow()
    {
        if (!_hasImage) return;
        _fitMode = true;
        _panX = _panY = 0;
        LayoutImage(resetPan: true);
    }

    private void ActualSize()
    {
        if (!_hasImage) return;
        _fitMode = false;
        _zoom = 1.0;
        _panX = _panY = 0;
        ApplyTransform();
    }

    private void RotateView()
    {
        if (!_hasImage) return;
        _rotation = (_rotation + 90) % 360;
        if (_fitMode)
        {
            LayoutImage(resetPan: true);
        }
        else
        {
            // Keep the point at the viewport centre fixed: rotating the view by +90° rotates the pan vector the same way.
            (_panX, _panY) = (-_panY, _panX);
            ApplyTransform();
        }
        ShowToast(_rotation == 0 ? Loc.T("toast.rotated_zero") : Loc.F("toast.rotated", _rotation));
    }

    private void OnWheel(object? sender, PointerWheelEventArgs e)
    {
        if (!_hasImage) return;
        double factor = Math.Pow(1.18, e.Delta.Y);
        if (Math.Abs(factor - 1.0) < 1e-4) return;
        ZoomAt(e.GetPosition(ViewportHost), factor);
        e.Handled = true;
    }

    private void OnViewportPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!_hasImage) return;
        var pt = e.GetCurrentPoint(ViewportHost);
        if (!pt.Properties.IsLeftButtonPressed) return;
        _panning = true;
        _panStartPointer = pt.Position;
        _panStartPanX = _panX;
        _panStartPanY = _panY;
        e.Pointer.Capture(ViewportHost);
        ViewportHost.Cursor = new Cursor(StandardCursorType.SizeAll);
        e.Handled = true;
    }

    private void OnViewportPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_panning || !_hasImage) return;
        var pos = e.GetPosition(ViewportHost);
        double dx = pos.X - _panStartPointer.X;
        double dy = pos.Y - _panStartPointer.Y;
        _panX = _panStartPanX + dx;
        _panY = _panStartPanY + dy;
        if (Math.Abs(dx) > 2 || Math.Abs(dy) > 2)
        {
            _fitMode = false;
            ViewportHost.Cursor = new Cursor(StandardCursorType.SizeAll);
        }
        ApplyTransform();
    }

    private void OnViewportPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        e.Pointer.Capture(null);
        EndPan();
    }

    private void EndPan()
    {
        if (!_panning) return;
        _panning = false;
        ViewportHost.Cursor = Cursor.Default;
    }

    private void OnViewportDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (!_hasImage) return;
        if (_fitMode || Math.Abs(_zoom - 1.0) > 0.001) ActualSize();
        else FitToWindow();
        e.Handled = true;
    }

    // =====================================================================
    // Animation playback (GIF / animated WebP)
    // =====================================================================

    private void StartAnimation(AnimationData? anim)
    {
        StopAnimation();
        if (anim is null || !anim.IsAnimated) return;
        if (MainImage.Source is not WriteableBitmap wb) return;
        if (wb.PixelSize.Width != anim.Width || wb.PixelSize.Height != anim.Height) return;
        _animation = anim;
        _animBitmap = wb;
        _animFrame = 0;
        _animLoopsDone = 0;
        _animPlaying = true;
        _animPaused = false;
        _animFinished = false;
        _animTimer = new DispatcherTimer();
        _animTimer.Tick += OnAnimTick;
        ScheduleAnimTick();
        UpdateAnimButton();
    }

    private void ScheduleAnimTick()
    {
        if (_animTimer is null || _animation is null || _animation.DelaysMs.Count == 0) return;
        int d = _animation.DelaysMs[Math.Clamp(_animFrame, 0, _animation.DelaysMs.Count - 1)];
        _animTimer.Interval = TimeSpan.FromMilliseconds(Math.Clamp(d, 10, 60000));
        _animTimer.Start();
    }

    private void OnAnimTick(object? sender, EventArgs e)
    {
        _animTimer?.Stop();
        if (!_animPlaying || _animPaused || _animation is null || _animBitmap is null) return;
        var frames = _animation.Frames;
        if (frames.Count <= 1) return;

        int next = _animFrame + 1;
        if (next >= frames.Count)
        {
            // LoopCount = total plays (0 = infinite). After the final pass rest on the last frame and offer "重播".
            if (_animation.LoopCount > 0 && _animLoopsDone + 1 >= _animation.LoopCount)
            {
                _animPlaying = false;
                _animFinished = true;
                UpdateAnimButton();
                UpdateStatusRight();
                return;
            }
            next = 0;
            _animLoopsDone++;
        }
        _animFrame = next;
        try
        {
            BlitFrame(_animBitmap, frames[_animFrame]);
        }
        catch (Exception ex)
        {
            Log.Warn("动画帧渲染失败: " + ex.Message);
            _animPlaying = false;
            _animPaused = true;
            UpdateAnimButton();
            UpdateStatusRight();
            return;
        }
        ScheduleAnimTick();
    }

    /// <summary>Space / toolbar button: pause → resume, or restart after a finite animation finished.</summary>
    private void ToggleAnimationPlayback()
    {
        if (_animation is not { IsAnimated: true } anim || _animBitmap is null) return;
        if (_animFinished)
        {
            // Replay from the first frame.
            _animFinished = false;
            _animPaused = false;
            _animLoopsDone = 0;
            _animFrame = 0;
            _animPlaying = true;
            try { BlitFrame(_animBitmap, anim.Frames[0]); }
            catch (Exception ex) { Log.Warn("动画重播失败: " + ex.Message); }
            ScheduleAnimTick();
            ShowToast(Loc.T("toast.anim_replay"));
        }
        else if (_animPaused)
        {
            _animPaused = false;
            _animPlaying = true;
            ScheduleAnimTick();
            ShowToast(Loc.T("toast.anim_resume"));
        }
        else
        {
            _animPaused = true;
            _animPlaying = false;
            _animTimer?.Stop();
            ShowToast(Loc.T("toast.anim_pause"));
        }
        UpdateAnimButton();
        UpdateStatusRight();
    }

    private void UpdateAnimButton()
    {
        bool animated = _animation is { IsAnimated: true };
        AnimButton.IsVisible = animated && _hasImage;
        if (!animated) return;
        AnimButton.Content = _animFinished ? "↻ " + Loc.T("anim.replay") : _animPaused ? "▶ " + Loc.T("anim.resume") : "⏸ " + Loc.T("anim.pause");
        ToolTip.SetTip(AnimButton, _animFinished ? Loc.T("tip.anim_replay") : _animPaused ? Loc.T("tip.anim_resume") : Loc.T("tip.anim_pause"));
    }

    private static void BlitFrame(WriteableBitmap target, DecodedPixels px)
    {
        using var fb = target.Lock();
        int rowBytes = px.Width * 4;
        if (fb.RowBytes == rowBytes)
        {
            Marshal.Copy(px.Bgra, 0, fb.Address, px.Bgra.Length);
        }
        else
        {
            for (int y = 0; y < px.Height; y++)
            {
                Marshal.Copy(px.Bgra, y * rowBytes, fb.Address + y * fb.RowBytes, rowBytes);
            }
        }
    }

    private void StopAnimation()
    {
        _animPlaying = false;
        _animPaused = false;
        _animFinished = false;
        if (_animTimer is not null)
        {
            _animTimer.Stop();
            _animTimer.Tick -= OnAnimTick;
            _animTimer = null;
        }
        _animation = null;
        _animBitmap = null;
        _animFrame = 0;
        _animLoopsDone = 0;
        if (AnimButton is not null) UpdateAnimButton();
    }

    // =====================================================================
    // Navigation / preload
    // =====================================================================

    private void GoRelative(int delta)
    {
        if (_navigator is null || _navigator.Count == 0)
        {
            ShowToast(Loc.T("toast.nav_empty"));
            return;
        }
        int from = _currentPath is null ? -1 : _navigator.IndexOf(_currentPath);
        int idx = _navigator.NeighbourIndex(from, delta, _settings.LoopNavigation);
        if (idx < 0)
        {
            ShowToast(delta > 0 ? Loc.T("toast.last") : Loc.T("toast.first"));
            return;
        }
        var path = _navigator.FileAt(idx);
        if (path is not null) _ = LoadFileAsync(path);
    }

    private void GoEdge(bool first)
    {
        if (_navigator is null || _navigator.Count == 0) return;
        var path = _navigator.FileAt(first ? 0 : _navigator.Count - 1);
        if (path is not null && !string.Equals(path, _currentPath, StringComparison.OrdinalIgnoreCase))
            _ = LoadFileAsync(path);
    }

    private void SchedulePreload()
    {
        if (_navigator is null || _currentPath is null) return;
        int cur = _navigator.IndexOf(_currentPath);
        if (cur < 0) return;

        var targets = new List<string>(2);
        int next = _navigator.NeighbourIndex(cur, 1, _settings.LoopNavigation);
        int prev = _navigator.NeighbourIndex(cur, -1, _settings.LoopNavigation);
        foreach (int i in new[] { next, prev })
        {
            if (i >= 0 && i != cur)
            {
                var p = _navigator.FileAt(i);
                // Only preload small static core images: extension-pack files (CAD, RAW…), animated GIF/WebP and
                // huge images (tiled pipeline) are decoded on demand so a preload can never cost hundreds of MB.
                if (p is not null && ImageLoader.CanPreloadNeighbor(p) && !targets.Contains(p, StringComparer.OrdinalIgnoreCase))
                    targets.Add(p);
            }
        }

        // Drop cached neighbours that are no longer adjacent, and invalidate older background preloads.
        var keepKeys = targets.Select(CacheKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int generation = ++_preloadGeneration;
        lock (_cacheGate)
        {
            foreach (var k in _preload.Keys.Where(k => !keepKeys.Contains(k)).ToList()) _preload.Remove(k);
        }

        foreach (var target in targets)
        {
            var key = CacheKey(target);
            lock (_cacheGate)
            {
                if (_preload.ContainsKey(key) || _inflight.Contains(key)) continue;
                _inflight.Add(key);
            }
            _ = Task.Run(() =>
            {
                ImageLoadResult r;
                try { r = _loader.Load(target, ImageLoader.PreloadMaxDimension); }
                catch { r = ImageLoadResult.Fail("preload failed"); }
                lock (_cacheGate)
                {
                    _inflight.Remove(key);
                    // Only cache results that are still relevant: the user may have moved on while decoding.
                    if (r.Status == LoadStatus.Ok && generation == _preloadGeneration && keepKeys.Contains(key))
                    {
                        if (_preload.Count >= 2 && !_preload.ContainsKey(key))
                        {
                            var first = _preload.Keys.FirstOrDefault();
                            if (first is not null) _preload.Remove(first);
                        }
                        _preload[key] = r;
                    }
                }
            });
        }
    }

    private void Layout_Click(object? sender, RoutedEventArgs e) => _ = CycleCadLayoutAsync();

    /// <summary>Cycles model space → layout 1 → layout 2 → … → model space for CAD drawings.</summary>
    private async Task CycleCadLayoutAsync()
    {
        if (_cadLayoutBusy) return;
        if (_currentPath is null || !_hasImage || LoadingPanel.IsVisible) return;
        var spec = FormatRegistry.Find(_currentPath);
        if (spec is null || spec.Pack != Packs.Cad)
        {
            ShowToast(Loc.T("toast.layout_cad_only"));
            return;
        }

        _cadLayoutBusy = true;
        var path = _currentPath;
        try
        {
            if (!_cadLayoutsQueried)
            {
                // Query the layout list once per file; afterwards an empty list simply means "model space only".
                LayoutButton.IsEnabled = false;
                try { _cadLayouts = await Task.Run(() => _loader.ListCadLayouts(path)); }
                catch { _cadLayouts = new List<string>(); }
                finally
                {
                    _cadLayoutsQueried = true;
                    // Recompute from the actual current file: navigation may have moved to a non-CAD image while we waited.
                    UpdateToolbarState();
                }
                if (!string.Equals(path, _currentPath, StringComparison.OrdinalIgnoreCase)) return;
            }

            string? next;
            if (_cadLayout is null)
            {
                if (_cadLayouts.Count == 0)
                {
                    ShowToast(Loc.T("toast.layout_none"));
                    return;
                }
                next = _cadLayouts[0];
            }
            else
            {
                int idx = _cadLayouts.FindIndex(x => string.Equals(x, _cadLayout, StringComparison.OrdinalIgnoreCase));
                next = (idx < 0 || idx + 1 >= _cadLayouts.Count) ? null : _cadLayouts[idx + 1];
            }

            var previousLayout = _cadLayout;
            _cadLayout = next;
            var total = _cadLayouts.Count + 1;
            var pos = next is null ? 1 : _cadLayouts.FindIndex(x => string.Equals(x, next, StringComparison.OrdinalIgnoreCase)) + 2;
            UpdateToolbarState();
            ShowToast(next is null ? Loc.F("toast.model_space", pos, total) : Loc.F("toast.layout", next, pos, total));
            bool loaded = await LoadFileAsync(path, addToRecent: false, preserveView: true);
            if (!loaded && string.Equals(path, _currentPath, StringComparison.OrdinalIgnoreCase))
            {
                // 用户取消了布局切换：图片仍停留在旧布局，把状态恢复成实际显示的布局
                _cadLayout = previousLayout;
                UpdateToolbarState();
                UpdateStatusRight();
            }
        }
        finally
        {
            _cadLayoutBusy = false;
            if (!LoadingPanel.IsVisible && string.Equals(path, _currentPath, StringComparison.OrdinalIgnoreCase))
                UpdateToolbarState();
        }
    }

    // =====================================================================
    // File operations
    // =====================================================================

    private FilePickerFileType MakeFilter(string name, IEnumerable<string> extensions) => new(name)
    {
        Patterns = extensions.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).Select(x => "*" + x).ToArray(),
    };

    private async Task OpenFileDialogAsync()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider is null) return;

        string[] ExtsForPack(string pack) => FormatRegistry.AllExtensions.Where(e => FormatRegistry.Find("x" + e)?.Pack == pack).ToArray();
        var filters = new List<FilePickerFileType>
        {
            MakeFilter(Loc.T("picker.all"), FormatRegistry.AllExtensions),
            MakeFilter(Loc.T("picker.core"), ExtsForPack(Packs.Core)),
            MakeFilter(Loc.T("picker.raster"), ExtsForPack(Packs.Raster)),
            MakeFilter(Loc.T("picker.cad"), ExtsForPack(Packs.Cad)),
            FilePickerFileTypes.All,
        };

        var start = _settings.LastFolder;
        if (start is not null && !Directory.Exists(start)) start = null;
        var options = new FilePickerOpenOptions
        {
            Title = Loc.T("picker.open_title"),
            AllowMultiple = true,
            FileTypeFilter = filters,
            SuggestedStartLocation = start is not null ? await top.StorageProvider.TryGetFolderFromPathAsync(start) : null,
        };

        var files = await top.StorageProvider.OpenFilePickerAsync(options);
        var paths = files.Select(f => f.TryGetLocalPath()).Where(p => !string.IsNullOrEmpty(p)).Select(p => p!).ToList();
        if (paths.Count > 0) await OpenFilesAsync(paths);
    }

    /// <summary>Opens one file (folder navigation) or several files (ad-hoc list navigated with ←/→).</summary>
    private async Task OpenFilesAsync(IReadOnlyList<string> files)
    {
        var list = files.Where(File.Exists).ToList();
        if (list.Count == 0) return;
        if (list.Count == 1)
        {
            // 从临时多选列表回到单文件打开时，不能用旧的多选列表继续做上一张/下一张导航。
            if (_adHocNavigator)
            {
                _navigator = null;
                _navigatorIndex = -1;
            }
            _adHocNavigator = false;
            await LoadFileAsync(list[0]);
            return;
        }
        _navigator = FileNavigator.FromFiles(Path.GetDirectoryName(list[0]) ?? "", list, _settings.SortMode);
        _adHocNavigator = true;
        await LoadFileAsync(_navigator.FileAt(0)!);
    }

    private async Task OpenDirectoryAsync(string dir)
    {
        var nav = FileNavigator.Load(dir, _settings.SortMode);
        if (nav.Count == 0)
        {
            ShowToast(Loc.T("toast.dir_empty"));
            return;
        }
        _adHocNavigator = false;
        _navigator = nav;
        var first = nav.FileAt(0);
        if (first is not null) await LoadFileAsync(first);
    }

    private async Task OpenFolderDialogAsync()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider is null) return;
        var start = _settings.LastFolder;
        if (start is not null && !Directory.Exists(start)) start = null;
        var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = Loc.T("picker.folder_title"),
            AllowMultiple = false,
            SuggestedStartLocation = start is not null ? await top.StorageProvider.TryGetFolderFromPathAsync(start) : null,
        });
        var dir = folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
        if (string.IsNullOrEmpty(dir)) return;
        await OpenDirectoryAsync(dir);
    }

    private async Task DeleteCurrentAsync()
    {
        if (_currentPath is null || !_hasImage || _deleting) return;
        // Guard against key auto-repeat / double activation deleting several files in a row.
        long now = Environment.TickCount64;
        if (now - _lastDeleteTicks < 400) return;
        _lastDeleteTicks = now;
        _deleting = true;
        try
        {
            await DeleteCurrentCoreAsync();
        }
        finally
        {
            _deleting = false;
        }
    }

    private async Task DeleteCurrentCoreAsync()
    {
        if (_currentPath is null) return;
        var path = _currentPath;
        var name = Path.GetFileName(path);

        if (_settings.ConfirmDelete)
        {
            var (ok, dontAsk) = await Dialogs.ConfirmAsync(this, Loc.T("delete.title"), Loc.F("delete.msg", name), Loc.T("delete.ok"), Loc.T("common.cancel"),
                Loc.T("delete.hint"), Loc.T("delete.check"));
            if (!ok) return;
            if (dontAsk)
            {
                _settings.ConfirmDelete = false;
                SaveSettings();
            }
        }
        if (!string.Equals(path, _currentPath, StringComparison.OrdinalIgnoreCase)) return; // state changed while the dialog was open

        try
        {
            FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
            Log.Info("已移到回收站: " + path);
        }
        catch (Exception ex)
        {
            Log.Warn("删除失败: " + ex.Message);
            ShowToast(Loc.F("toast.delete_failed", ex.Message));
            return;
        }

        _settings.RemoveRecent(path);
        _settingsStore.Save(_settings);
        ShowToast(Loc.F("toast.deleted", name));

        if (_navigator is not null)
        {
            int oldIdx = _navigator.IndexOf(path);
            _navigator.Remove(path);
            if (_navigator.Count == 0)
            {
                _navigator = null;
                _adHocNavigator = false;
                ShowEmptyState();
                return;
            }
            int nextIdx = Math.Clamp(oldIdx, 0, _navigator.Count - 1);
            var next = _navigator.FileAt(nextIdx)!;
            _currentPath = null;
            await LoadFileAsync(next);
        }
        else
        {
            ShowEmptyState();
        }
    }

    private async Task RenameCurrentAsync()
    {
        if (_currentPath is null || !_hasImage) return;
        var oldPath = _currentPath;
        var oldName = Path.GetFileName(oldPath);
        var newName = await Dialogs.PromptAsync(this, Loc.T("rename.title"), Loc.T("rename.msg"), oldName,
            Loc.F("rename.hint", Path.GetExtension(oldPath)),
            input => FileNameRules.Validate(input, oldName, out _));
        if (string.IsNullOrWhiteSpace(newName)) return;

        if (FileNameRules.Validate(newName, oldName, out var normalized) is not null || normalized is null) return;
        newName = normalized;

        var dir = Path.GetDirectoryName(oldPath)!;
        var dest = Path.Combine(dir, newName);
        if (string.Equals(dest, oldPath, StringComparison.Ordinal)) return; // 名称完全没变

        // Windows 文件系统不区分大小写：仅改变大小写时目标“已存在”其实是自己，需要走临时名两步改名
        bool caseOnlyRename = string.Equals(dest, oldPath, StringComparison.OrdinalIgnoreCase);

        if (FileNameRules.ChangesExtension(oldName, newName))
        {
            var (ok, _) = await Dialogs.ConfirmAsync(this, Loc.T("rename.ext_title"),
                Loc.F("rename.ext_msg", Path.GetExtension(oldName), Path.GetExtension(newName)), Loc.T("rename.ext_ok"), Loc.T("common.cancel"),
                Loc.T("rename.ext_hint"));
            if (!ok) return;
            if (!string.Equals(oldPath, _currentPath, StringComparison.OrdinalIgnoreCase)) return;
        }

        if (!caseOnlyRename && File.Exists(dest))
        {
            await Dialogs.ShowMessageAsync(this, Loc.T("rename.fail_title"), Loc.T("rename.exists_heading"), Loc.F("rename.exists_body", newName), 440, 220);
            return;
        }

        try
        {
            if (caseOnlyRename)
            {
                string temp = Path.Combine(dir, "~lookview-rename-" + Guid.NewGuid().ToString("N") + ".tmp");
                File.Move(oldPath, temp);
                try
                {
                    File.Move(temp, dest);
                }
                catch
                {
                    try { File.Move(temp, oldPath); } catch { /* 尽力恢复原名 */ }
                    throw;
                }
            }
            else
            {
                File.Move(oldPath, dest);
            }
        }
        catch (Exception ex)
        {
            Log.Warn("重命名失败: " + ex.Message);
            await Dialogs.ShowMessageAsync(this, Loc.T("rename.fail_title"), Loc.T("rename.error_heading"),
                Loc.F("rename.error_body", oldName, newName, ex.Message), 460, 240);
            return;
        }

        _settings.RemoveRecent(oldPath);
        _adHocNavigator = false;
        ShowToast(Loc.F("toast.renamed", newName));
        _currentPath = null;
        _navigator = null;
        _loadGeneration++;
        CancelLoadToken();
        StopAnimation();
        ResetTiled();
        MainImage.Source = null;
        MainImage.IsVisible = false;
        _hasImage = false;
        await LoadFileAsync(dest);
    }

    private void CopyPath()
    {
        if (_currentPath is null)
        {
            ShowToast(Loc.T("toast.no_image"));
            return;
        }
        _ = CopyTextAsync(_currentPath, Loc.T("toast.copied_path"));
    }

    private void RevealCurrent()
    {
        if (_currentPath is null)
        {
            ShowToast(Loc.T("toast.no_image"));
            return;
        }
        SystemActions.RevealInExplorer(_currentPath);
    }

    // =====================================================================
    // UI state helpers
    // =====================================================================

    private void UpdateToolbarState()
    {
        bool has = _hasImage;
        // Same rule as the ← / → keys: navigation stays available whenever a list with more than one file exists
        // (including the error / pack-needed pages, so users can skip past a broken file).
        bool nav = _navigator is { Count: > 1 };
        PrevButton.IsEnabled = nav;
        NextButton.IsEnabled = nav;
        ZoomInButton.IsEnabled = has;
        ZoomOutButton.IsEnabled = has;
        ZoomLabel.IsEnabled = has;
        if (!has) ZoomLabel.Content = "100% ▾";
        FitButton.IsEnabled = has;
        RotateButton.IsEnabled = has;
        bool cad = has && _currentPath is not null && FormatRegistry.Find(_currentPath)?.Pack == Packs.Cad;
        LayoutButton.IsEnabled = cad;
        LayoutButton.Content = cad ? (_cadLayout is null ? Loc.T("layout.model") : Loc.F("status.layout", _cadLayout)) : Loc.T("btn.layout");
        ToolTip.SetTip(LayoutButton, cad
            ? Loc.F("layout.tip_current", _cadLayout ?? Loc.T("layout.model_space"))
            : Loc.T("tip.layout_cad"));
        DeleteButton.IsEnabled = has && _currentPath is not null;
        InfoButton.IsEnabled = has;
        FullscreenButton.IsEnabled = has;
        UpdateAnimButton();
    }

    private void UpdateStatus()
    {
        // 导航位置与排序模式有关：即便当前停在错误页/缺少扩展包页，也同步刷新序号与总数
        if (_navigator is not null && _navigatorIndex >= 0)
        {
            StatusNav.Text = $"{_navigatorIndex + 1} / {_navigator.Count}";
            ToolTip.SetTip(StatusNav, Loc.F("status.folder_tip", _navigator.Directory));
        }
        else if (_navigator is not null && _navigator.Count > 0)
        {
            // The file is open but not part of the browsable list (hidden file, excluded directory, list out of date…).
            StatusNav.Text = Loc.T("status.not_in_list");
            ToolTip.SetTip(StatusNav, Loc.F("status.folder_count_tip", _navigator.Directory, _navigator.Count));
        }
        else if (_hasImage)
        {
            StatusNav.Text = "1 / 1";
            ToolTip.SetTip(StatusNav, _currentPath is not null ? Loc.F("status.folder_tip", Path.GetDirectoryName(_currentPath)) : null);
        }

        if (!_hasImage)
        {
            StatusRight.Text = "";
            return;
        }

        StatusCenter.Text = _currentPath is not null ? Path.GetFileName(_currentPath) : "";
        UpdateStatusRight();
    }

    private void UpdateStatusRight()
    {
        if (!_hasImage)
        {
            StatusRight.Text = "";
            return;
        }
        var sb = new StringBuilder();
        sb.Append($"{_imgW} × {_imgH}");
        if (_currentFileSize > 0) sb.Append($"  ·  {FormatSize(_currentFileSize)}");
        sb.Append($"  ·  {Math.Round(_zoom * 100)}%");
        if (_tiled is not null && _tiled.FinestLevelScale > 1.001)
            sb.Append(Loc.F("status.detail_pct", 100 / _tiled.FinestLevelScale));
        if (_rotation != 0) sb.Append($"  ·  ↻ {_rotation}°");
        if (_currentPath is not null && FormatRegistry.Find(_currentPath)?.Pack == Packs.Cad)
            sb.Append("  ·  " + Loc.F("status.layout", _cadLayout ?? Loc.T("layout.model_space")));
        if (_animation is { IsAnimated: true } anim)
        {
            string state = _animFinished ? Loc.T("anim.finished") : _animPaused ? Loc.T("anim.paused") : Loc.T("anim.playing");
            sb.Append("  ·  " + Loc.F("status.anim", anim.Frames.Count, state));
        }
        StatusRight.Text = sb.ToString();
    }

    private void UpdatePinVisual()
    {
        PinButton.Foreground = Topmost
            ? new SolidColorBrush(Color.Parse("#7BAEFF"))
            : new SolidColorBrush(Color.Parse("#C9CED8"));
    }

    private void ApplyBadgeVisibility()
    {
        RootGrid.Classes.Set("nobadge", !_settings.ShowShortcutBadges);
    }

    private void ApplyBackground()
    {
        ViewportHost.Background = _settings.BackgroundMode switch
        {
            "dark" => new SolidColorBrush(Color.Parse("#1B1E24")),
            "black" => Brushes.Black,
            "light" => new SolidColorBrush(Color.Parse("#E8EBEF")),
            _ => GetCheckerBrush(),
        };
    }

    private static IBrush GetCheckerBrush()
    {
        if (_checkerBrush is not null) return _checkerBrush;
        try
        {
            var group = new DrawingGroup();
            group.Children.Add(new GeometryDrawing
            {
                Brush = new SolidColorBrush(Color.Parse("#15181D")),
                Geometry = new RectangleGeometry(new Rect(0, 0, 20, 20)),
            });
            group.Children.Add(new GeometryDrawing
            {
                Brush = new SolidColorBrush(Color.Parse("#1C2027")),
                Geometry = new RectangleGeometry(new Rect(0, 0, 10, 10)),
            });
            group.Children.Add(new GeometryDrawing
            {
                Brush = new SolidColorBrush(Color.Parse("#1C2027")),
                Geometry = new RectangleGeometry(new Rect(10, 10, 10, 10)),
            });
            _checkerBrush = new DrawingBrush
            {
                Drawing = group,
                TileMode = TileMode.Tile,
                SourceRect = new RelativeRect(0, 0, 20, 20, RelativeUnit.Absolute),
                DestinationRect = new RelativeRect(0, 0, 20, 20, RelativeUnit.Absolute),
                Stretch = Stretch.None,
            };
        }
        catch (Exception ex)
        {
            Log.Warn("创建棋盘格背景失败: " + ex.Message);
            _checkerBrush = new SolidColorBrush(Color.Parse("#16191E"));
        }
        return _checkerBrush;
    }

    private void SaveSettings()
    {
        try { _settingsStore.Save(_settings); }
        catch (Exception ex) { Log.Warn("保存设置失败: " + ex.Message); }
    }

    /// <summary>Re-applies shared settings after they were changed in the settings dialog or quick menu.</summary>
    private void ApplySettingsChanged()
    {
        Topmost = _settings.AlwaysOnTop;
        UpdatePinVisual();
        _infoVisible = _settings.ShowInfoPanel;
        InfoPanel.IsVisible = _hasImage && _infoVisible;
        ApplyBackground();
        ApplyBadgeVisibility();
        UpdateToolbarState();
        RefreshEmptyPanel();
        SaveSettings();
    }

    private void ChangeSortMode(SortMode mode)
    {
        if (_settings.SortMode == mode) return;
        _settings.SortMode = mode;
        SaveSettings();
        var current = _currentPath;
        if (_navigator is not null)
        {
            if (_adHocNavigator)
            {
                _navigator = FileNavigator.FromFiles(_navigator.Directory, _navigator.Files.ToList(), mode);
            }
            else
            {
                var dir = _navigator.Directory;
                if (Directory.Exists(dir)) _navigator = FileNavigator.Load(dir, mode);
            }
            _navigatorIndex = current is not null ? _navigator.IndexOf(current) : -1;
            UpdateStatus();
        }
        string name = mode switch { SortMode.Modified => Loc.T("sort.modified"), SortMode.Size => Loc.T("sort.size"), _ => Loc.T("sort.name") };
        ShowToast(Loc.F("toast.sort", name));
    }

    private void SetBackgroundMode(string mode)
    {
        _settings.BackgroundMode = mode;
        ApplyBackground();
        SaveSettings();
    }

    // =====================================================================
    // Fullscreen
    // =====================================================================

    private void SetFullscreen(bool on)
    {
        if (_isFullscreen == on) return;
        _isFullscreen = on;
        if (on)
        {
            _stateBeforeFullscreen = WindowState == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;
            WindowState = WindowState.FullScreen;
            RootGrid.RowDefinitions[0].Height = new GridLength(0);
            RootGrid.RowDefinitions[1].Height = new GridLength(0);
            RootGrid.RowDefinitions[3].Height = new GridLength(0);
            InfoPanel.IsVisible = false;
            ShowToast(Loc.T("toast.fullscreen"));
        }
        else
        {
            WindowState = _stateBeforeFullscreen == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;
            RootGrid.RowDefinitions[0].Height = new GridLength(36);
            RootGrid.RowDefinitions[1].Height = new GridLength(44);
            RootGrid.RowDefinitions[3].Height = new GridLength(28);
            InfoPanel.IsVisible = _hasImage && _infoVisible;
        }
        Dispatcher.UIThread.Post(() => LayoutImage(resetPan: true), DispatcherPriority.Background);
    }

    // =====================================================================
    // Event handlers (XAML)
    // =====================================================================

    private void TitleBar_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var pt = e.GetCurrentPoint(this);
        if (!pt.Properties.IsLeftButtonPressed) return;
        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }
        if (WindowState == WindowState.Normal) BeginMoveDrag(e);
    }

    private void ToggleMaximize()
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void TogglePin(bool showToast = true)
    {
        Topmost = !Topmost;
        _settings.AlwaysOnTop = Topmost;
        UpdatePinVisual();
        SaveSettings();
        if (showToast) ShowToast(Topmost ? Loc.T("toast.pinned") : Loc.T("toast.unpinned"));
    }

    private void Pin_Click(object? sender, RoutedEventArgs e) => TogglePin();

    private void Min_Click(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Max_Click(object? sender, RoutedEventArgs e) => ToggleMaximize();

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();

    private void Open_Click(object? sender, RoutedEventArgs e) => _ = OpenFileDialogAsync();

    private void OpenFolder_Click(object? sender, RoutedEventArgs e) => _ = OpenFolderDialogAsync();

    private void Prev_Click(object? sender, RoutedEventArgs e) => GoRelative(-1);

    private void Next_Click(object? sender, RoutedEventArgs e) => GoRelative(1);

    private void ZoomOut_Click(object? sender, RoutedEventArgs e) => ZoomStep(1.0 / 1.25);

    private void ZoomIn_Click(object? sender, RoutedEventArgs e) => ZoomStep(1.25);

    private void ZoomLabel_Click(object? sender, RoutedEventArgs e)
    {
        if (!_hasImage) return;
        var menu = new MenuFlyout();
        void Add(string text, Action action)
        {
            var mi = new MenuItem { Header = text };
            mi.Click += (_, _) => action();
            menu.Items.Add(mi);
        }
        bool rotatedFit = (_rotation % 180) != 0;
        double fitW = rotatedFit ? _imgH : _imgW;
        double fitH = rotatedFit ? _imgW : _imgH;
        double fitPct = Math.Min(1.0, Math.Min(ViewportHost.Bounds.Width / Math.Max(1, fitW), ViewportHost.Bounds.Height / Math.Max(1, fitH))) * 100;
        Add(Loc.F("zoom.fit", Math.Round(fitPct)), FitToWindow);
        menu.Items.Add(new Separator());
        foreach (double p in new[] { 0.25, 0.5, 1.0, 2.0, 4.0, 8.0 })
        {
            double target = p;
            Add(p == 1.0 ? Loc.T("zoom.actual") : Loc.F("scale.percent", $"{p * 100:0}"), () => SetZoomPercent(target));
        }
        menu.ShowAt(ZoomLabel);
    }

    private void Fit_Click(object? sender, RoutedEventArgs e) => FitToWindow();

    private void Rotate_Click(object? sender, RoutedEventArgs e) => RotateView();

    private void Anim_Click(object? sender, RoutedEventArgs e) => ToggleAnimationPlayback();

    private void Delete_Click(object? sender, RoutedEventArgs e) => _ = DeleteCurrentAsync();

    private void Info_Click(object? sender, RoutedEventArgs e) => ToggleInfo();

    private void Fullscreen_Click(object? sender, RoutedEventArgs e) => SetFullscreen(!_isFullscreen);

    private void Help_Click(object? sender, RoutedEventArgs e) => _ = ShowShortcutsAsync();

    private void PacksStatus_Click(object? sender, RoutedEventArgs e) => _ = OpenPacksDialogAsync();

    private void ClearRecent_Click(object? sender, RoutedEventArgs e)
    {
        if (_settings.ClearRecent())
        {
            SaveSettings();
            RefreshEmptyPanel();
            ShowToast(Loc.T("toast.recent_cleared"));
        }
    }

    private void LoadingCancel_Click(object? sender, RoutedEventArgs e) => CancelLoad();

    private void InfoCopyPath_Click(object? sender, RoutedEventArgs e) => CopyPath();

    private void InfoReveal_Click(object? sender, RoutedEventArgs e) => RevealCurrent();

    private void ToggleInfo()
    {
        _infoVisible = !_infoVisible;
        _settings.ShowInfoPanel = _infoVisible;
        InfoPanel.IsVisible = _hasImage && _infoVisible;
        SaveSettings();
    }

    private void MessageAction_Click(object? sender, RoutedEventArgs e) => _messageAction?.Invoke();

    private void MessageSecondary_Click(object? sender, RoutedEventArgs e) => _messageSecondaryAction?.Invoke();

    private void MessageTertiary_Click(object? sender, RoutedEventArgs e) => _messageTertiaryAction?.Invoke();

    private void MessageHome_Click(object? sender, RoutedEventArgs e) => ShowEmptyState();

    private async Task ShowShortcutsAsync() => await ShortcutsDialog.ShowAsync(this);

    private async Task OpenPacksDialogAsync()
    {
        await PacksDialog.ShowAsync(this, _paths);
        RefreshEmptyPanel();
        UpdateToolbarState();
    }

    private async Task OpenIntegrationAsync()
    {
        if (!ShellIntegration.IsSupported) return;
        await IntegrationDialog.ShowAsync(this, _paths);
    }

    private async Task OpenSettingsDialogAsync()
    {
        while (true)
        {
            string? changedLanguage = null;
            await SettingsDialog.ShowAsync(this, _paths, _settings, ApplySettingsChanged, ChangeSortMode, async code =>
            {
                changedLanguage = code;
                _settings.Language = code;
                Loc.SetLanguage(code);
                SaveSettings();
                ApplyLanguage();
                await Task.CompletedTask;
            });
            ApplySettingsChanged();
            if (changedLanguage is null) break;
            // Let the closed modal finish unwinding before opening the freshly localized dialog again.
            await Task.Delay(80);
        }
    }

    private static string ShellIntegrationStatusSuffix()
    {
        try
        {
            if (!ShellIntegration.IsSupported) return "";
            return new ShellIntegration().IsAnyRegistered ? Loc.T("menu.registered") : Loc.T("menu.unregistered");
        }
        catch { return ""; }
    }

    /// <summary>Compact quick menu for high-frequency toggles; everything else lives in the grouped settings window.</summary>
    private void Settings_Click(object? sender, RoutedEventArgs e)
    {
        var menu = new MenuFlyout();

        MenuItem Item(string header, Action action, KeyGesture? gesture = null)
        {
            var mi = new MenuItem { Header = header };
            if (gesture is not null) mi.InputGesture = gesture;
            mi.Click += (_, _) => action();
            return mi;
        }
        MenuItem CheckItem(string header, bool isChecked, Action action)
        {
            var mi = new MenuItem { Header = header, ToggleType = MenuItemToggleType.CheckBox, IsChecked = isChecked };
            mi.Click += (_, _) => action();
            return mi;
        }
        MenuItem RadioItem(string header, string group, bool isChecked, Action action)
        {
            var mi = new MenuItem { Header = header, ToggleType = MenuItemToggleType.Radio, GroupName = group, IsChecked = isChecked };
            mi.Click += (_, _) => action();
            return mi;
        }

        menu.Items.Add(Item(Loc.T("menu.settings_all"), () => _ = OpenSettingsDialogAsync(), new KeyGesture(Key.OemComma, KeyModifiers.Control)));
        menu.Items.Add(new Separator());

        var sort = new MenuItem { Header = Loc.T("menu.sort") };
        sort.Items.Add(RadioItem(Loc.T("sort.name"), "sort", _settings.SortMode == SortMode.Name, () => ChangeSortMode(SortMode.Name)));
        sort.Items.Add(RadioItem(Loc.T("sort.modified"), "sort", _settings.SortMode == SortMode.Modified, () => ChangeSortMode(SortMode.Modified)));
        sort.Items.Add(RadioItem(Loc.T("sort.size"), "sort", _settings.SortMode == SortMode.Size, () => ChangeSortMode(SortMode.Size)));
        menu.Items.Add(sort);

        menu.Items.Add(CheckItem(Loc.T("menu.loop"), _settings.LoopNavigation, () =>
        {
            _settings.LoopNavigation = !_settings.LoopNavigation;
            SaveSettings();
            ShowToast(_settings.LoopNavigation ? Loc.T("toast.loop_on") : Loc.T("toast.loop_off"));
        }));
        menu.Items.Add(CheckItem(Loc.T("menu.info"), _infoVisible, ToggleInfo));
        menu.Items.Add(CheckItem(Loc.T("menu.topmost"), Topmost, () => TogglePin()));
        menu.Items.Add(CheckItem(Loc.T("menu.confirm_delete"), _settings.ConfirmDelete, () =>
        {
            _settings.ConfirmDelete = !_settings.ConfirmDelete;
            SaveSettings();
            ShowToast(_settings.ConfirmDelete ? Loc.T("toast.confirm_on") : Loc.T("toast.confirm_off"));
        }));

        var bg = new MenuItem { Header = Loc.T("menu.bg") };
        bg.Items.Add(RadioItem(Loc.T("menu.bg_checker"), "bg", _settings.BackgroundMode == "checker", () => SetBackgroundMode("checker")));
        bg.Items.Add(RadioItem(Loc.T("menu.bg_dark"), "bg", _settings.BackgroundMode == "dark", () => SetBackgroundMode("dark")));
        bg.Items.Add(RadioItem(Loc.T("menu.bg_black"), "bg", _settings.BackgroundMode == "black", () => SetBackgroundMode("black")));
        bg.Items.Add(RadioItem(Loc.T("menu.bg_light"), "bg", _settings.BackgroundMode == "light", () => SetBackgroundMode("light")));
        menu.Items.Add(bg);
        menu.Items.Add(new Separator());

        menu.Items.Add(Item(Loc.T("menu.packs"), () => _ = OpenPacksDialogAsync()));
        if (ShellIntegration.IsSupported)
            menu.Items.Add(Item(Loc.T("menu.integration") + ShellIntegrationStatusSuffix(), () => _ = OpenIntegrationAsync()));
        menu.Items.Add(Item(Loc.T("menu.help"), () => _ = ShowShortcutsAsync(), new KeyGesture(Key.F1)));
        menu.Items.Add(Item(Loc.T("menu.about"), () => _ = ShowAboutAsync()));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(Loc.T("menu.exit"), Close));

        menu.ShowAt(SettingsButton);
    }

    private async Task ShowAboutAsync()
    {
        await Dialogs.ShowMessageAsync(this, Loc.T("menu.about"), "LookView " + AppInfo.Version, AppInfo.BuildAboutText(_paths), 560, 520);
    }

    // =====================================================================
    // Input: keyboard / drag-drop
    // =====================================================================

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        if (e.Source is TextBox || focused is TextBox) return; // text inputs keep all of their keys (renaming, search boxes…)

        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        // Keyboard / assistive-tech users: Space and Enter must activate a focused button/checkbox/menu item, not be hijacked.
        bool onControl = focused is Button or MenuItem or ListBoxItem or ComboBox or TabItem;
        if (onControl && e.Key is Key.Space or Key.Enter) return;

        switch (e.Key)
        {
            case Key.Left: GoRelative(-1); e.Handled = true; break;
            case Key.Right: GoRelative(1); e.Handled = true; break;
            case Key.Home: GoEdge(true); e.Handled = true; break;
            case Key.End: GoEdge(false); e.Handled = true; break;
            case Key.O when ctrl: _ = OpenFileDialogAsync(); e.Handled = true; break;
            case Key.C when ctrl && shift: CopyPath(); e.Handled = true; break;
            case Key.OemComma when ctrl: _ = OpenSettingsDialogAsync(); e.Handled = true; break;
            case Key.OemPlus or Key.Add: ZoomStep(1.25); e.Handled = true; break;
            case Key.OemMinus or Key.Subtract: ZoomStep(1.0 / 1.25); e.Handled = true; break;
            case Key.D0 or Key.NumPad0: FitToWindow(); e.Handled = true; break;
            case Key.D1 or Key.NumPad1: ActualSize(); e.Handled = true; break;
            case Key.R: RotateView(); e.Handled = true; break;
            case Key.L: _ = CycleCadLayoutAsync(); e.Handled = true; break;
            case Key.I: ToggleInfo(); e.Handled = true; break;
            case Key.P: TogglePin(); e.Handled = true; break;
            case Key.F11: SetFullscreen(!_isFullscreen); e.Handled = true; break;
            case Key.F1: _ = ShowShortcutsAsync(); e.Handled = true; break;
            case Key.OemQuestion when shift: _ = ShowShortcutsAsync(); e.Handled = true; break;
            case Key.Escape:
                if (_isFullscreen) SetFullscreen(false);
                else if (LoadingPanel.IsVisible) CancelLoad();
                else if (MessagePanel.IsVisible) ShowEmptyState();
                e.Handled = true;
                break;
            case Key.Delete: _ = DeleteCurrentAsync(); e.Handled = true; break;
            case Key.F2: _ = RenameCurrentAsync(); e.Handled = true; break;
            case Key.Space:
                if (_animation is { IsAnimated: true }) ToggleAnimationPlayback();
                else if (_hasImage)
                {
                    if (_fitMode) ActualSize();
                    else FitToWindow();
                }
                e.Handled = true;
                break;
        }
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        bool ok = e.DataTransfer?.Contains(DataFormat.File) == true;
        e.DragEffects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        DropOverlay.IsVisible = ok;
        e.Handled = true;
    }

    private void OnDragLeave(object? sender, DragEventArgs e)
    {
        DropOverlay.IsVisible = false;
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        DropOverlay.IsVisible = false;
        var items = e.DataTransfer?.TryGetFiles();
        if (items is null) return;

        var known = new List<string>();
        string? dir = null;
        int ignored = 0;
        foreach (var item in items)
        {
            var p = item.TryGetLocalPath();
            if (string.IsNullOrEmpty(p)) continue;
            if (Directory.Exists(p)) { dir ??= p; }
            else if (File.Exists(p))
            {
                if (FormatRegistry.IsKnown(p)) known.Add(p);
                else ignored++;
            }
        }

        try
        {
            if (known.Count > 0)
            {
                if (ignored > 0) ShowToast(Loc.F("toast.drop_ignored", ignored));
                await OpenFilesAsync(known);
            }
            else if (dir is not null)
            {
                await OpenDirectoryAsync(dir);
            }
            else
            {
                ShowToast(ignored > 0 ? Loc.T("toast.drop_unsupported") : Loc.T("toast.drop_none"));
            }
        }
        catch (Exception ex)
        {
            Log.Warn("拖放打开失败: " + ex.Message);
            ShowToast(Loc.F("toast.drop_failed", ex.Message));
        }
        e.Handled = true;
    }
}
