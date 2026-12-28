using System.Diagnostics;
using System.Runtime.InteropServices;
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
    private readonly Dictionary<string, ImageLoadResult> _preload = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _inflight = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _cacheGate = new();
    private FileNavigator? _navigator;
    private int _navigatorIndex = -1;

    // Message panel actions
    private Action? _messageAction;
    private Action? _messageSecondaryAction;

    // Panning
    private bool _panning;
    private Point _panStartPointer;
    private double _panStartPanX, _panStartPanY;

    // CAD layout switching (null = model space)
    private string? _cadLayout;
    private List<string> _cadLayouts = new();

    // Tiled loading for huge images
    private TiledImageSource? _tiled;
    private readonly Dictionary<long, Image> _tileCache = new();
    private readonly Queue<long> _tileOrder = new();
    private int _tileGen;
    private int _tileLevelIndex = -1;
    private DispatcherTimer? _tileTimer;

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
        Topmost = _settings.AlwaysOnTop;
        _infoVisible = _settings.ShowInfoPanel;
        InfoPanel.IsVisible = false;

        ApplyBackground();
        UpdatePinVisual();
        RefreshEmptyPanel();
        UpdateToolbarState();

        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);

        Opened += OnOpened;
        Closing += OnClosing;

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
        ViewportHost.DoubleTapped += OnViewportDoubleTapped;
    }

    // =====================================================================
    // Startup / shutdown
    // =====================================================================

    private void OnOpened(object? sender, EventArgs e)
    {
        // Never open larger than the current screen's work area (e.g. first run on a 1366x768 laptop).
        try
        {
            var screen = Screens.Primary;
            if (screen is not null)
            {
                double sw = screen.WorkingArea.Width / screen.Scaling;
                double sh = screen.WorkingArea.Height / screen.Scaling;
                double maxW = Math.Max(MinWidth, sw * 0.96);
                double maxH = Math.Max(MinHeight, sh * 0.94);
                if (Width > maxW) Width = maxW;
                if (Height > maxH) Height = maxH;
                if (Position.X + Width > sw + 1 || Position.Y + Height > sh + 1)
                {
                    Position = new PixelPoint(
                        Math.Max(0, (int)((sw - Width) / 2)),
                        Math.Max(0, (int)((sh - Height) / 2)));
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

        var start = Program.StartupArgs.FirstOrDefault(a => !a.StartsWith("--") && File.Exists(a));
        if (start is not null)
        {
            _ = LoadFileAsync(Path.GetFullPath(start));
        }
    }

    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        StopAnimation();
        ResetTiled();
        if (WindowState == WindowState.Normal)
        {
            _settings.WindowWidth = Bounds.Width;
            _settings.WindowHeight = Bounds.Height;
        }
        _settings.Maximized = WindowState == WindowState.Maximized;
        _settings.ShowInfoPanel = _infoVisible;
        _settings.AlwaysOnTop = Topmost;
        _settingsStore.Save(_settings);
    }

    public void OpenFromExternal(string path)
    {
        if (!File.Exists(path)) return;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        _ = LoadFileAsync(path);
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

    private async Task LoadFileAsync(string path, bool addToRecent = true)
    {
        path = Path.GetFullPath(path);
        bool sameFile = string.Equals(path, _currentPath, StringComparison.OrdinalIgnoreCase);
        if (!sameFile)
        {
            _cadLayout = null;
            _cadLayouts = new List<string>();
        }
        int gen = ++_loadGeneration;

        TitleText.Text = Path.GetFileName(path);
        EmptyPanel.IsVisible = false;
        MessagePanel.IsVisible = false;
        LoadingPanel.IsVisible = true;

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
            if (TiledImageSource.IsTiledCandidate(path, out _, out _) && await TryLoadTiledAsync(path, gen, addToRecent))
            {
                return;
            }
            var layout = _cadLayout;
            result = await Task.Run(() => _loader.Load(path, ImageLoader.DefaultMaxDimension, layout));
        }

        if (gen != _loadGeneration) return; // a newer request superseded this one
        LoadingPanel.IsVisible = false;
        _currentPath = path;

        if (result.Status == LoadStatus.Ok && result.Pixels is not null)
        {
            ApplyImage(result.Pixels);
            StartAnimation(result.Animation);
            EnsureNavigator(path);
            UpdateAfterLoad(path, result, addToRecent);
            SchedulePreload();
        }
        else if (result.Status == LoadStatus.NeedsExtensionPack)
        {
            ShowPackNeeded(path, result);
            EnsureNavigator(path);
            UpdateAfterMissing();
        }
        else
        {
            ShowLoadError(path, result.Error);
            EnsureNavigator(path);
            UpdateAfterMissing();
        }
    }

    private void ApplyImage(DecodedPixels px)
    {
        StopAnimation();
        ResetTiled();
        try
        {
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
            _rotation = 0;
            _panX = _panY = 0;
            _fitMode = true;
            _hasImage = true;
            EmptyPanel.IsVisible = false;
            MessagePanel.IsVisible = false;
            InfoPanel.IsVisible = _infoVisible;
            LayoutImage(resetPan: true);
        }
        catch (Exception ex)
        {
            Log.Error("创建位图失败", ex);
            _hasImage = false;
            ShowToast("显示图片失败：" + ex.Message);
        }
    }

    // =====================================================================
    // Tiled loading for very large images
    // =====================================================================

    private async Task<bool> TryLoadTiledAsync(string path, int gen, bool addToRecent)
    {
        var session = await Task.Run(() => TiledImageSource.TryOpen(path, out _));
        if (gen != _loadGeneration)
        {
            session?.Dispose();
            return true;
        }
        if (session is null) return false;

        var overview = await Task.Run(() => session.GetOverview());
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

        LoadingPanel.IsVisible = false;
        _currentPath = path;
        ApplyImage(overview);
        // Coordinate space is the native pixel grid so that 100% means 1:1; the overview bitmap is stretched to it.
        _imgW = session.Width;
        _imgH = session.Height;
        LayoutImage(resetPan: true);

        _tiled = session;
        TileLayer.IsVisible = true;
        _tileLevelIndex = -1;
        ScheduleTiles(0);

        var spec = FormatRegistry.Find(path);
        var res = ImageLoadResult.Ok(overview, spec?.DisplayName ?? "图片");
        EnsureNavigator(path);
        UpdateAfterLoad(path, res, addToRecent);
        SchedulePreload();
        return true;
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
            }
            return;
        }

        if (chosen != _tileLevelIndex)
        {
            _tileLevelIndex = chosen;
            TileLayer.Children.Clear();
            _tileCache.Clear();
            _tileOrder.Clear();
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

                // Reserve a hidden placeholder so the same tile is not requested twice while decoding.
                var placeholder = new Image { Width = tileImg, Height = tileImg, Stretch = Stretch.Fill, IsVisible = false };
                Canvas.SetLeft(placeholder, c * tileImg);
                Canvas.SetTop(placeholder, r * tileImg);
                TileLayer.Children.Add(placeholder);
                _tileCache[key] = placeholder;
                _tileOrder.Enqueue(key);

                int cc = c, rr = r, level = chosen;
                _ = Task.Run(() =>
                {
                    DecodedPixels? tile = null;
                    try { tile = src.GetTile(level, cc, rr); } catch (Exception ex) { Log.Warn("分块解码失败: " + ex.Message); }
                    if (tile is null) return;
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (gen != _tileGen || !_tileCache.TryGetValue(key, out var img)) return;
                        try
                        {
                            img.Source = ToWriteableBitmap(tile);
                            img.Width = tile.Width * scale;
                            img.Height = tile.Height * scale;
                            img.IsVisible = true;
                        }
                        catch (Exception ex)
                        {
                            Log.Warn("分块显示失败: " + ex.Message);
                        }
                    });
                });
            }
        }

        // Bound live tile memory (~1 MB each): drop oldest entries first.
        while (_tileOrder.Count > 96)
        {
            long old = _tileOrder.Dequeue();
            if (_tileCache.TryGetValue(old, out var oldImg))
            {
                if (oldImg.Parent is Canvas parent) parent.Children.Remove(oldImg);
                oldImg.Source = null;
                _tileCache.Remove(old);
            }
        }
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
        InfoPanel.IsVisible = false;
        InfoContent.Children.Clear();
        UpdateToolbarState();
    }

    // =====================================================================
    // Empty / message states
    // =====================================================================

    private void ShowEmptyState()
    {
        StopAnimation();
        ResetTiled();
        _loadGeneration++;
        _hasImage = false;
        _currentPath = null;
        _imgW = _imgH = 0;
        MainImage.Source = null;
        MainImage.IsVisible = false;
        LoadingPanel.IsVisible = false;
        MessagePanel.IsVisible = false;
        EmptyPanel.IsVisible = true;
        InfoPanel.IsVisible = false;
        InfoContent.Children.Clear();
        TitleText.Text = AppInfo.Tagline;
        StatusNav.Text = "未打开图片";
        StatusCenter.Text = "";
        StatusRight.Text = "";
        UpdateToolbarState();
        RefreshEmptyPanel();
    }

    private void RefreshEmptyPanel()
    {
        RecentPanel.Children.Clear();
        _settings.PruneRecent();
        var recent = _settings.RecentFiles.Where(File.Exists).Take(6).ToList();
        RecentHeader.IsVisible = recent.Count > 0;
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
            RecentPanel.Children.Add(btn);
        }

        bool raster = _paths.IsPackInstalled(Packs.Raster);
        bool cad = _paths.IsPackInstalled(Packs.Cad);
        PacksStatusText.Text = $"扩展包状态：专业格式 {(raster ? "已安装" : "未安装")}  ·  CAD 图纸 {(cad ? "已安装" : "未安装")}（可在「设置 ▾」中管理）";
    }

    private void ShowPackNeeded(string path, ImageLoadResult result)
    {
        _hasImage = false;
        MainImage.Source = null;
        MainImage.IsVisible = false;
        EmptyPanel.IsVisible = false;
        LoadingPanel.IsVisible = false;

        string pack = result.RequiredPack ?? Packs.Cad;
        string packName = Packs.DisplayName(pack);
        string formatName = result.FormatName ?? FormatRegistry.Find(path)?.DisplayName ?? "该格式";
        string packDir = Path.Combine(_paths.ExtensionsDir, pack);

        MessageTitle.Text = $"需要安装「{packName}」";
        MessageBody.Text =
            $"{Path.GetFileName(path)} 是 {formatName}。\n\n" +
            $"LookView 内核保持轻量，这类格式由离线扩展包提供解码。\n" +
            $"请下载「{packName}」并解压到下面的目录（保持 LookView.Ext.{pack}.exe 直接位于该目录内），然后重新打开此文件：\n\n" +
            packDir + "\n\n" +
            "扩展包完全离线、免费、不联网；安装后核心格式依旧秒开，不会拖慢启动速度。";

        _messageAction = () => OpenFolder(packDir, create: true);
        _messageSecondaryAction = () => _ = OpenFileDialogAsync();
        MessageAction.Content = "打开扩展包目录";
        MessageAction.IsVisible = true;
        MessageSecondary.Content = "打开其他图片";
        MessageSecondary.IsVisible = true;
        MessagePanel.IsVisible = true;

        TitleText.Text = Path.GetFileName(path);
        StatusNav.Text = "需要扩展包";
        StatusCenter.Text = "";
        StatusRight.Text = "";
    }

    private void ShowLoadError(string path, string? error)
    {
        _hasImage = false;
        MainImage.Source = null;
        MainImage.IsVisible = false;
        EmptyPanel.IsVisible = false;
        LoadingPanel.IsVisible = false;

        MessageTitle.Text = "无法打开这张图片";
        MessageBody.Text = $"{Path.GetFileName(path)}\n\n{error ?? "未知错误"}";
        _messageAction = () => _ = OpenFileDialogAsync();
        _messageSecondaryAction = null;
        MessageAction.Content = "打开其他图片";
        MessageAction.IsVisible = true;
        MessageSecondary.IsVisible = false;
        MessagePanel.IsVisible = true;

        TitleText.Text = Path.GetFileName(path);
        StatusNav.Text = "打开失败";
        StatusCenter.Text = "";
        StatusRight.Text = "";
    }

    private void ShowToast(string text)
    {
        ToastText.Text = text;
        ToastBorder.IsVisible = true;
        _toastTimer.Stop();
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
        AddInfoSection("文件");
        AddInfoRow("文件名", fi.Name);
        AddInfoRow("格式", $"{result.FormatName}（{Path.GetExtension(_currentPath).TrimStart('.').ToUpperInvariant()}）");
        AddInfoRow("大小", FormatSize(fi.Length));
        AddInfoRow("修改时间", fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm:ss"));
        AddInfoRow("路径", fi.DirectoryName ?? "");

        AddInfoSection("图像");
        AddInfoRow("尺寸", $"{_imgW} × {_imgH}");
        AddInfoRow("像素", $"{_imgW * (long)_imgH / 1_000_000.0:0.0} MP");
        AddInfoRow("解码", result.Decoder ?? "Skia");

        try
        {
            var exif = ExifReader.Read(_currentPath);
            if (exif.Count > 0)
            {
                AddInfoSection("拍摄信息 (EXIF)");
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
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("72,*"), Margin = new Thickness(0, 1) };
        var l = new TextBlock { Text = label, FontSize = 11.5, Foreground = new SolidColorBrush(Color.Parse("#7C8594")), TextWrapping = TextWrapping.Wrap };
        var v = new TextBlock { Text = value, FontSize = 12, Foreground = new SolidColorBrush(Color.Parse("#C9D0DC")), TextWrapping = TextWrapping.Wrap };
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

    private void ApplyTransform()
    {
        if (!_hasImage) return;
        double vw = ViewportHost.Bounds.Width;
        double vh = ViewportHost.Bounds.Height;
        if (vw <= 1 || vh <= 1) return;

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
        ZoomLabel.Content = $"{Math.Round(_zoom * 100)}%";
        UpdateStatusRight();

        if (Environment.GetEnvironmentVariable("LOOKVIEW_DEBUG_LAYOUT") == "1")
        {
            var imgBounds = MainImage.Bounds;
            Log.Info($"TRANSFORM vw={vw:F1} vh={vh:F1} zoom={_zoom:F3} rot={_rotation} pan=({_panX:F1},{_panY:F1}) M=({m11:F3},{m12:F3},{m21:F3},{m22:F3},{tx:F1},{ty:F1}) imgBounds={imgBounds}");
            Dispatcher.UIThread.Post(() =>
            {
                try
                {
                    var origin = MainImage.TranslatePoint(new Point(0, 0), ViewportHost);
                    var corner = MainImage.TranslatePoint(new Point(_imgW, _imgH), ViewportHost);
                    Log.Info($"TRANSFORM-LATE imgBounds={MainImage.Bounds} origin={origin} corner={corner} canvasBounds={ImageCanvas.Bounds} viewportBounds={ViewportHost.Bounds}");
                }
                catch (Exception ex) { Log.Warn("layout debug failed: " + ex.Message); }
            }, DispatcherPriority.Background);
        }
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

        if (_rotation % 360 == 0)
        {
            // Keep the image point under the cursor stationary: p = center + pan + u * zoom.
            _panX = pointer.X - vw / 2.0 - (pointer.X - vw / 2.0 - _panX) * (target / old);
            _panY = pointer.Y - vh / 2.0 - (pointer.Y - vh / 2.0 - _panY) * (target / old);
        }
        else
        {
            // For rotated views zoom around the image centre to stay predictable.
            double dx = pointer.X - (vw / 2.0 + _panX);
            double dy = pointer.Y - (vh / 2.0 + _panY);
            double ratio = target / old;
            _panX += dx * (1 - ratio);
            _panY += dy * (1 - ratio);
        }
        _zoom = target;
        ApplyTransform();
    }

    private void ZoomStep(double factor)
    {
        ZoomAt(new Point(ViewportHost.Bounds.Width / 2.0, ViewportHost.Bounds.Height / 2.0), factor);
    }

    private void FitToWindow()
    {
        if (!_hasImage) return;
        _fitMode = true;
        _panX = _panY = 0;
        LayoutImage(resetPan: true);
        ShowToast("适应窗口");
    }

    private void ActualSize()
    {
        if (!_hasImage) return;
        _fitMode = false;
        _zoom = 1.0;
        _panX = _panY = 0;
        ApplyTransform();
        ShowToast("100%");
    }

    private void RotateView()
    {
        if (!_hasImage) return;
        _rotation = (_rotation + 90) % 360;
        _fitMode = true;
        _panX = _panY = 0;
        LayoutImage(resetPan: true);
        ShowToast($"顺时针旋转 90°（当前 {_rotation}°）");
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
        if (!_panning) return;
        _panning = false;
        e.Pointer.Capture(null);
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

    private AnimationData? _animation;
    private WriteableBitmap? _animBitmap;
    private DispatcherTimer? _animTimer;
    private int _animFrame;
    private int _animLoopsDone;
    private bool _animPlaying;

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
        _animTimer = new DispatcherTimer();
        _animTimer.Tick += OnAnimTick;
        ScheduleAnimTick();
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
        if (!_animPlaying || _animation is null || _animBitmap is null) return;
        var frames = _animation.Frames;
        if (frames.Count <= 1) return;

        int next = _animFrame + 1;
        if (next >= frames.Count)
        {
            if (_animation.LoopCount > 0 && _animLoopsDone + 1 >= _animation.LoopCount)
            {
                _animPlaying = false; // finite loop count reached: rest on the last frame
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
            return;
        }
        ScheduleAnimTick();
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
    }

    // =====================================================================
    // Navigation / preload
    // =====================================================================

    private void GoRelative(int delta)
    {
        if (_navigator is null || _navigator.Count == 0)
        {
            ShowToast("当前文件夹里没有可浏览的图片");
            return;
        }
        int from = _currentPath is null ? -1 : _navigator.IndexOf(_currentPath);
        int idx = _navigator.NeighbourIndex(from, delta, _settings.LoopNavigation);
        if (idx < 0)
        {
            ShowToast(delta > 0 ? "已经是最后一张" : "已经是第一张");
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
                // Only preload lightweight core formats; extension-pack files (CAD, RAW...) are decoded on demand.
                if (p is not null && FormatRegistry.Find(p)?.Pack == Packs.Core && !targets.Contains(p, StringComparer.OrdinalIgnoreCase))
                    targets.Add(p);
            }
        }

        // Drop cached neighbours that are no longer adjacent.
        var keepKeys = targets.Select(CacheKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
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
                try { r = _loader.Load(target, ImageLoader.DefaultMaxDimension); }
                catch { r = ImageLoadResult.Fail("preload failed"); }
                lock (_cacheGate)
                {
                    _inflight.Remove(key);
                    if (r.Status == LoadStatus.Ok)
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
        if (_currentPath is null || !_hasImage) return;
        var spec = FormatRegistry.Find(_currentPath);
        if (spec is null || spec.Pack != Packs.Cad)
        {
            ShowToast("只有 CAD 图纸支持切换布局");
            return;
        }
        var path = _currentPath;
        if (_cadLayouts.Count == 0)
        {
            try { _cadLayouts = await Task.Run(() => _loader.ListCadLayouts(path)); }
            catch { _cadLayouts = new List<string>(); }
            if (!string.Equals(path, _currentPath, StringComparison.OrdinalIgnoreCase)) return;
        }

        string? next;
        if (_cadLayout is null)
        {
            if (_cadLayouts.Count == 0)
            {
                ShowToast("这张图纸没有其他布局（仅模型空间）");
                return;
            }
            next = _cadLayouts[0];
        }
        else
        {
            int idx = _cadLayouts.FindIndex(x => string.Equals(x, _cadLayout, StringComparison.OrdinalIgnoreCase));
            next = (idx < 0 || idx + 1 >= _cadLayouts.Count) ? null : _cadLayouts[idx + 1];
        }
        _cadLayout = next;
        var total = _cadLayouts.Count + 1;
        var pos = next is null ? 1 : _cadLayouts.FindIndex(x => string.Equals(x, next, StringComparison.OrdinalIgnoreCase)) + 2;
        ShowToast(next is null ? $"模型空间（{pos}/{total}）" : $"布局：{next}（{pos}/{total}）");
        await LoadFileAsync(path, addToRecent: false);
    }

    // =====================================================================
    // File operations
    // =====================================================================

    private async Task OpenFileDialogAsync()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider is null) return;

        var filters = new List<FilePickerFileType>
        {
            new("支持的图片与图纸")
            {
                Patterns = FormatRegistry.AllExtensions.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).Select(x => "*" + x).ToArray(),
            },
            FilePickerFileTypes.All,
        };

        var start = _settings.LastFolder;
        if (start is not null && !Directory.Exists(start)) start = null;
        var options = new FilePickerOpenOptions
        {
            Title = "打开图片或图纸",
            AllowMultiple = false,
            FileTypeFilter = filters,
            SuggestedStartLocation = start is not null ? await top.StorageProvider.TryGetFolderFromPathAsync(start) : null,
        };

        var files = await top.StorageProvider.OpenFilePickerAsync(options);
        var path = files.Count > 0 ? files[0].TryGetLocalPath() : null;
        if (!string.IsNullOrEmpty(path)) await LoadFileAsync(path);
    }

    private async Task OpenFolderDialogAsync()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top?.StorageProvider is null) return;
        var start = _settings.LastFolder;
        if (start is not null && !Directory.Exists(start)) start = null;
        var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "选择文件夹（浏览其中的图片）",
            AllowMultiple = false,
            SuggestedStartLocation = start is not null ? await top.StorageProvider.TryGetFolderFromPathAsync(start) : null,
        });
        var dir = folders.Count > 0 ? folders[0].TryGetLocalPath() : null;
        if (string.IsNullOrEmpty(dir)) return;

        var nav = FileNavigator.Load(dir, _settings.SortMode);
        if (nav.Count == 0)
        {
            ShowToast("这个文件夹里没有支持的图片或图纸");
            return;
        }
        _navigator = nav;
        var first = nav.FileAt(0);
        if (first is not null) await LoadFileAsync(first);
    }

    private void DeleteCurrent()
    {
        if (_currentPath is null || !_hasImage) return;
        var path = _currentPath;
        var name = Path.GetFileName(path);
        try
        {
            FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
            Log.Info("已移到回收站: " + path);
        }
        catch (Exception ex)
        {
            Log.Warn("删除失败: " + ex.Message);
            ShowToast("移到回收站失败：" + ex.Message);
            return;
        }

        _settings.RecentFiles.RemoveAll(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase));
        _settingsStore.Save(_settings);
        ShowToast($"已移到回收站：{name}");

        if (_navigator is not null)
        {
            int oldIdx = _navigator.IndexOf(path);
            _navigator.Remove(path);
            if (_navigator.Count == 0)
            {
                _navigator = null;
                ShowEmptyState();
                return;
            }
            int nextIdx = Math.Clamp(oldIdx, 0, _navigator.Count - 1);
            var next = _navigator.FileAt(nextIdx)!;
            _currentPath = null;
            _ = LoadFileAsync(next);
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
        var newName = await Dialogs.PromptAsync(this, "重命名", "输入新的文件名：", oldName, "只写名称即可；不写扩展名时自动保留 " + Path.GetExtension(oldPath));
        if (string.IsNullOrWhiteSpace(newName)) return;

        newName = newName.Trim();
        if (newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            ShowToast("文件名包含非法字符");
            return;
        }
        if (!Path.HasExtension(newName)) newName += Path.GetExtension(oldPath);

        var dir = Path.GetDirectoryName(oldPath)!;
        var dest = Path.Combine(dir, newName);
        if (string.Equals(dest, oldPath, StringComparison.OrdinalIgnoreCase)) return;
        if (File.Exists(dest))
        {
            ShowToast("目标文件已存在");
            return;
        }

        try
        {
            File.Move(oldPath, dest);
        }
        catch (Exception ex)
        {
            ShowToast("重命名失败：" + ex.Message);
            return;
        }

        _settings.RecentFiles.RemoveAll(p => string.Equals(p, oldPath, StringComparison.OrdinalIgnoreCase));
        ShowToast("已重命名：" + newName);
        _currentPath = null;
        _navigator = null;
        _loadGeneration++;
        MainImage.Source = null;
        MainImage.IsVisible = false;
        _hasImage = false;
        await LoadFileAsync(dest);
    }

    private void CopyPath()
    {
        if (_currentPath is null)
        {
            ShowToast("还没有打开图片");
            return;
        }
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null) return;
        _ = clipboard.SetTextAsync(_currentPath);
        ShowToast("已复制文件路径");
    }

    private static void OpenFolder(string dir, bool create = false)
    {
        try
        {
            if (create) Directory.CreateDirectory(dir);
            if (!Directory.Exists(dir)) return;
            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn("打开目录失败: " + ex.Message);
        }
    }

    // =====================================================================
    // UI state helpers
    // =====================================================================

    private void UpdateToolbarState()
    {
        bool has = _hasImage;
        PrevButton.IsEnabled = has;
        NextButton.IsEnabled = has;
        ZoomInButton.IsEnabled = has;
        ZoomOutButton.IsEnabled = has;
        ZoomLabel.IsEnabled = has;
        FitButton.IsEnabled = has;
        ActualButton.IsEnabled = has;
        RotateButton.IsEnabled = has;
        LayoutButton.IsEnabled = has && _currentPath is not null && FormatRegistry.Find(_currentPath)?.Pack == Packs.Cad;
        DeleteButton.IsEnabled = has && _currentPath is not null;
        InfoButton.IsEnabled = has;
        FullscreenButton.IsEnabled = has;
    }

    private void UpdateStatus()
    {
        if (!_hasImage)
        {
            StatusRight.Text = "";
            return;
        }
        if (_navigator is not null && _navigatorIndex >= 0)
            StatusNav.Text = $"{_navigatorIndex + 1} / {_navigator.Count}";
        else
            StatusNav.Text = "1 / 1";

        StatusCenter.Text = _currentPath is not null ? Path.GetFileName(_currentPath) : "";
        StatusRight.Text = $"{_imgW} × {_imgH}  ·  {FormatSize(_currentFileSize)}  ·  {Math.Round(_zoom * 100)}%";
    }

    private void UpdateStatusRight()
    {
        if (!_hasImage) return;
        var fi = _currentPath is not null ? Path.GetFileName(_currentPath) : "";
        StatusRight.Text = $"{_imgW} × {_imgH}  ·  {FormatSize(_currentFileSize)}  ·  {Math.Round(_zoom * 100)}%";
        StatusCenter.Text = fi;
    }

    private void UpdatePinVisual()
    {
        PinButton.Foreground = Topmost
            ? new SolidColorBrush(Color.Parse("#7BAEFF"))
            : new SolidColorBrush(Color.Parse("#C9CED8"));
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

    private void ChangeSortMode(SortMode mode)
    {
        if (_settings.SortMode == mode) return;
        _settings.SortMode = mode;
        SaveSettings();
        var dir = _currentPath is not null ? Path.GetDirectoryName(_currentPath) : null;
        if (dir is not null && _navigator is not null && string.Equals(_navigator.Directory, dir, StringComparison.OrdinalIgnoreCase))
        {
            var current = _currentPath;
            _navigator = FileNavigator.Load(dir, mode);
            _navigatorIndex = current is not null ? _navigator.IndexOf(current) : -1;
            UpdateStatus();
        }
        string name = mode switch { SortMode.Modified => "修改时间", SortMode.Size => "文件大小", _ => "名称（自然排序）" };
        ShowToast("排序方式：" + name);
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
            ShowToast("全屏浏览中：滚轮缩放，F11 或 Esc 退出");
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

    private void Pin_Click(object? sender, RoutedEventArgs e)
    {
        Topmost = !Topmost;
        _settings.AlwaysOnTop = Topmost;
        UpdatePinVisual();
        SaveSettings();
        ShowToast(Topmost ? "窗口已置顶" : "已取消置顶");
    }

    private void Min_Click(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Max_Click(object? sender, RoutedEventArgs e) => ToggleMaximize();

    private void Close_Click(object? sender, RoutedEventArgs e) => Close();

    private void Open_Click(object? sender, RoutedEventArgs e) => _ = OpenFileDialogAsync();

    private void OpenFolder_Click(object? sender, RoutedEventArgs e) => _ = OpenFolderDialogAsync();

    private void Prev_Click(object? sender, RoutedEventArgs e) => GoRelative(-1);

    private void Next_Click(object? sender, RoutedEventArgs e) => GoRelative(1);

    private void ZoomOut_Click(object? sender, RoutedEventArgs e) => ZoomStep(1.0 / 1.25);

    private void ZoomIn_Click(object? sender, RoutedEventArgs e) => ZoomStep(1.25);

    private void ZoomLabel_Click(object? sender, RoutedEventArgs e) => ActualSize();

    private void Fit_Click(object? sender, RoutedEventArgs e) => FitToWindow();

    private void Actual_Click(object? sender, RoutedEventArgs e) => ActualSize();

    private void Rotate_Click(object? sender, RoutedEventArgs e) => RotateView();

    private void Delete_Click(object? sender, RoutedEventArgs e) => DeleteCurrent();

    private void Info_Click(object? sender, RoutedEventArgs e) => ToggleInfo();

    private void Fullscreen_Click(object? sender, RoutedEventArgs e) => SetFullscreen(!_isFullscreen);

    private void ToggleInfo()
    {
        _infoVisible = !_infoVisible;
        _settings.ShowInfoPanel = _infoVisible;
        InfoPanel.IsVisible = _hasImage && _infoVisible;
        SaveSettings();
    }

    private void MessageAction_Click(object? sender, RoutedEventArgs e) => _messageAction?.Invoke();

    private void MessageSecondary_Click(object? sender, RoutedEventArgs e) => _messageSecondaryAction?.Invoke();

    private void Settings_Click(object? sender, RoutedEventArgs e)
    {
        var menu = new MenuFlyout();

        void Header(string text) => menu.Items.Add(new MenuItem { Header = text, IsEnabled = false });
        void Choice(string text, bool selected, Action action)
        {
            var mi = new MenuItem { Header = (selected ? "●  " : "○  ") + text };
            mi.Click += (_, _) => action();
            menu.Items.Add(mi);
        }
        void Toggle(string text, bool on, Action action)
        {
            var mi = new MenuItem { Header = (on ? "☑  " : "☐  ") + text };
            mi.Click += (_, _) => action();
            menu.Items.Add(mi);
        }

        Header("排序方式");
        Choice("名称（自然排序）", _settings.SortMode == SortMode.Name, () => ChangeSortMode(SortMode.Name));
        Choice("修改时间", _settings.SortMode == SortMode.Modified, () => ChangeSortMode(SortMode.Modified));
        Choice("文件大小", _settings.SortMode == SortMode.Size, () => ChangeSortMode(SortMode.Size));
        menu.Items.Add(new Separator());

        Header("浏览");
        Toggle("循环翻页", _settings.LoopNavigation, () =>
        {
            _settings.LoopNavigation = !_settings.LoopNavigation;
            SaveSettings();
            ShowToast("循环翻页：" + (_settings.LoopNavigation ? "开" : "关"));
        });
        Toggle("显示信息面板 (I)", _infoVisible, ToggleInfo);
        Toggle("窗口置顶 (P)", Topmost, () =>
        {
            Topmost = !Topmost;
            _settings.AlwaysOnTop = Topmost;
            UpdatePinVisual();
            SaveSettings();
        });
        menu.Items.Add(new Separator());

        Header("画布背景");
        Choice("棋盘格（透明底）", _settings.BackgroundMode == "checker", () => SetBackgroundMode("checker"));
        Choice("深灰", _settings.BackgroundMode == "dark", () => SetBackgroundMode("dark"));
        Choice("纯黑", _settings.BackgroundMode == "black", () => SetBackgroundMode("black"));
        Choice("浅灰", _settings.BackgroundMode == "light", () => SetBackgroundMode("light"));
        menu.Items.Add(new Separator());

        Header("离线扩展包");
        menu.Items.Add(new MenuItem
        {
            Header = $"专业格式（TIFF / PSD / HEIC / RAW…）：{(_paths.IsPackInstalled(Packs.Raster) ? "已安装" : "未安装")}",
            IsEnabled = false,
        });
        menu.Items.Add(new MenuItem
        {
            Header = $"CAD 图纸（DWG / DXF）：{(_paths.IsPackInstalled(Packs.Cad) ? "已安装" : "未安装")}",
            IsEnabled = false,
        });
        if (ShellIntegration.IsSupported)
        {
            var integ = new MenuItem { Header = "文件关联与右键菜单…" };
            integ.Click += async (_, _) => await IntegrationDialog.ShowAsync(this, _paths);
            menu.Items.Add(integ);
        }
        var openExt = new MenuItem { Header = "打开扩展包目录…" };
        openExt.Click += (_, _) => OpenFolder(_paths.ExtensionsDir, create: true);
        menu.Items.Add(openExt);
        var openData = new MenuItem { Header = "打开配置目录…" };
        openData.Click += (_, _) => OpenFolder(_paths.DataDir);
        menu.Items.Add(openData);
        menu.Items.Add(new Separator());

        var about = new MenuItem { Header = $"关于 LookView {AppInfo.Version} 与快捷键…" };
        about.Click += async (_, _) => await ShowAboutAsync();
        menu.Items.Add(about);
        var exit = new MenuItem { Header = "退出" };
        exit.Click += (_, _) => Close();
        menu.Items.Add(exit);

        menu.ShowAt(SettingsButton);
    }

    private async Task ShowAboutAsync()
    {
        string text =
            "LookView 是一款完全免费、开源、无广告、无会员的本地看图软件。\n" +
            "核心只保留最常用的轻量解码（JPEG / PNG / GIF / WebP / BMP / ICO / SVG），\n" +
            "专业格式（TIFF / PSD / HEIC / AVIF / JXL / EXR / RAW）与 CAD 图纸（DWG / DXF）\n" +
            "通过可选的离线扩展包提供，不联网、不驻留后台、不拖慢启动。\n\n" +
            "【键盘快捷键】\n" +
            "← / →        上一张 / 下一张\n" +
            "Home / End   第一张 / 最后一张\n" +
            "空格         切换 适应窗口 / 100%\n" +
            "+ / −       放大 / 缩小\n" +
            "0            适应窗口\n" +
            "1            原始大小 100%\n" +
            "R            顺时针旋转 90°\n" +
            "L            CAD 图纸：切换 模型空间 / 图纸布局\n" +
            "I            显示 / 隐藏信息面板\n" +
            "P            窗口置顶\n" +
            "F11          全屏（Esc 退出）\n" +
            "Delete       移到回收站\n" +
            "F2           重命名\n" +
            "Ctrl + O     打开文件\n" +
            "Ctrl + Shift + C   复制文件路径\n\n" +
            "【鼠标】\n" +
            "滚轮：以光标为中心缩放\n" +
            "左键拖动：平移（放大后）\n" +
            "双击：切换 适应窗口 / 100%\n\n" +
            "【便携模式】\n" +
            "在 LookView.exe 同目录放置一个名为 portable.flag 的空文件，\n" +
            "设置与缓存将保存在程序目录下的 Data 文件夹，不再写入用户目录。\n\n" +
            "【扩展包目录】\n" + _paths.ExtensionsDir + "\n\n" +
            $"版本 {AppInfo.Version}  ·  配置目录：{_paths.DataDir}";
        await Dialogs.ShowMessageAsync(this, "关于 LookView", "LookView " + AppInfo.Version, text, 560, 560);
    }

    // =====================================================================
    // Input: keyboard / drag-drop
    // =====================================================================

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Source is TextBox) return;

        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        switch (e.Key)
        {
            case Key.Left: GoRelative(-1); e.Handled = true; break;
            case Key.Right: GoRelative(1); e.Handled = true; break;
            case Key.Home: GoEdge(true); e.Handled = true; break;
            case Key.End: GoEdge(false); e.Handled = true; break;
            case Key.O when ctrl: _ = OpenFileDialogAsync(); e.Handled = true; break;
            case Key.C when ctrl && shift: CopyPath(); e.Handled = true; break;
            case Key.OemPlus or Key.Add: ZoomStep(1.25); e.Handled = true; break;
            case Key.OemMinus or Key.Subtract: ZoomStep(1.0 / 1.25); e.Handled = true; break;
            case Key.D0 or Key.NumPad0: FitToWindow(); e.Handled = true; break;
            case Key.D1 or Key.NumPad1: ActualSize(); e.Handled = true; break;
            case Key.R: RotateView(); e.Handled = true; break;
            case Key.L: _ = CycleCadLayoutAsync(); e.Handled = true; break;
            case Key.I: ToggleInfo(); e.Handled = true; break;
            case Key.P: Pin_Click(null, new RoutedEventArgs()); e.Handled = true; break;
            case Key.F11: SetFullscreen(!_isFullscreen); e.Handled = true; break;
            case Key.Escape when _isFullscreen: SetFullscreen(false); e.Handled = true; break;
            case Key.Delete: DeleteCurrent(); e.Handled = true; break;
            case Key.F2: _ = RenameCurrentAsync(); e.Handled = true; break;
            case Key.Space:
                if (_hasImage)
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
        e.DragEffects = e.Data.Contains(DataFormats.Files) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        var items = e.Data.GetFiles();
        if (items is null) return;

        string? file = null;
        string? dir = null;
        foreach (var item in items)
        {
            var p = item.TryGetLocalPath();
            if (string.IsNullOrEmpty(p)) continue;
            if (Directory.Exists(p)) { dir ??= p; }
            else if (File.Exists(p)) { file ??= p; }
        }

        if (file is not null)
        {
            _ = LoadFileAsync(file);
        }
        else if (dir is not null)
        {
            var nav = FileNavigator.Load(dir, _settings.SortMode);
            var first = nav.FileAt(0);
            if (first is not null)
            {
                _navigator = nav;
                _ = LoadFileAsync(first);
            }
            else
            {
                ShowToast("这个文件夹里没有支持的图片或图纸");
            }
        }
        e.Handled = true;
    }
}
