using System.Diagnostics;
using System.Numerics;
using LixfnetWinUI.Services;
using LixfnetWinUI.Views;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Media.Streaming.Adaptive;
using Windows.UI;
using WinRT.Interop;

namespace LixfnetWinUI;

public sealed partial class MainWindow : Window
{
    private HomeCatalogResponse? _catalog;
    private MovieCard? _heroMovie;
    private AuthUser? _currentUser;
    private List<WatchProgressRecord> _watchProgress = new();
    private List<MovieCard> _myList = new();
    private List<DownloadRecord> _downloads = new();
    private string _activeTab = "home";
    private string _myListFilter = "all";

    // Web-Parity Category / Language Tab States
    private record FilterOption(string Value, string FilterType, string Label);
    private record CountryOption(string Slug, string Name, string Language);

    private static readonly FilterOption[] SeriesFilterOptions =
    {
        new("all", "all", "Tất cả thể loại"),
        new("han-quoc", "country", "Series Hàn Quốc"),
        new("au-my", "country", "Series Âu Mỹ"),
        new("nhat-ban", "country", "Phim & Anime Nhật Bản"),
        new("thai-lan", "country", "Series Thái Lan"),
        new("hoat-hinh", "category", "Hoạt hình & Anime"),
        new("hanh-dong", "genre", "Hành động"),
        new("tam-ly", "genre", "Tâm lý xã hội"),
        new("tinh-cam", "genre", "Tình cảm & Lãng mạn"),
        new("kinh-di", "genre", "Kinh dị & Giật gân"),
        new("phim-hai", "genre", "Hài hước"),
        new("khoa-hoc-vien-tuong", "genre", "Khoa học viễn tưởng"),
        new("hinh-su", "genre", "Hình sự & Tội phạm"),
        new("co-trang", "genre", "Cổ trang"),
    };

    private static readonly FilterOption[] MoviesFilterOptions =
    {
        new("all", "all", "Tất cả thể loại"),
        new("au-my", "country", "Điện ảnh Hollywood & Âu Mỹ"),
        new("han-quoc", "country", "Điện ảnh Hàn Quốc"),
        new("viet-nam", "country", "Điện ảnh Việt Nam"),
        new("nhat-ban", "country", "Điện ảnh Nhật Bản"),
        new("thai-lan", "country", "Điện ảnh Thái Lan"),
        new("hanh-dong", "genre", "Hành động & Phiêu lưu"),
        new("kinh-di", "genre", "Kinh dị & Giật gân"),
        new("tinh-cam", "genre", "Tình cảm & Lãng mạn"),
        new("phim-hai", "genre", "Hài hước"),
        new("hoat-hinh", "category", "Hoạt hình"),
        new("khoa-hoc-vien-tuong", "genre", "Khoa học viễn tưởng"),
        new("hinh-su", "genre", "Hình sự & Trinh thám"),
        new("chinh-kich", "genre", "Chính kịch"),
    };

    private static readonly CountryOption[] ApiCountries =
    {
        new("han-quoc", "Hàn Quốc", "Tiếng Hàn"),
        new("au-my", "Mỹ (Hollywood)", "Tiếng Anh (Mỹ)"),
        new("nhat-ban", "Nhật Bản", "Tiếng Nhật"),
        new("trung-quoc", "Trung Quốc", "Tiếng Quan Thoại (Trung Quốc)"),
        new("viet-nam", "Việt Nam", "Tiếng Việt"),
        new("thai-lan", "Thái Lan", "Tiếng Thái"),
        new("anh", "Anh", "Tiếng Anh (Anh)"),
        new("hong-kong", "Hồng Kông", "Tiếng Quảng Đông (Hồng Kông)"),
        new("dai-loan", "Đài Loan", "Tiếng Đài Loan"),
        new("phap", "Pháp", "Tiếng Pháp"),
        new("duc", "Đức", "Tiếng Đức"),
        new("tay-ban-nha", "Tây Ban Nha", "Tiếng Tây Ban Nha"),
        new("y", "Ý (Italy)", "Tiếng Ý"),
        new("an-do", "Ấn Độ", "Tiếng Hindi (Ấn Độ)"),
        new("canada", "Ca-na-đa (Canada)", "Tiếng Anh (Canada)"),
        new("uc", "Úc", "Tiếng Anh (Úc)"),
        new("philippines", "Philippines", "Tiếng Philippines"),
        new("nga", "Nga", "Tiếng Nga"),
        new("bi", "Bỉ", "Tiếng Flemish / Pháp (Bỉ)"),
        new("brazil", "Bra-xin (Brazil)", "Tiếng Bồ Đào Nha (Brazil)"),
    };

    private bool _suppressFilterEvents;
    private FilterOption? _activeCategoryFilter;
    private int _categoryFilterPage = 1;
    private int _categoryFilterTotalPages = 1;
    private List<MovieCard> _categoryFilterItems = new();
    private List<MovieCard>? _latestPage3Cache;

    private bool _languagesInitialized;
    private CountryOption _selectedLanguageCountry = ApiCountries[0];
    private string _selectedLanguageSort = "suggested";
    private int _langPage = 1;
    private int _langTotalPages = 1;
    private int _langTotalItems;
    private List<MovieCard> _langMovies = new();
    private readonly Dictionary<string, BrowsePageResponse> _langCountryCache = new(StringComparer.OrdinalIgnoreCase);

    private static readonly SolidColorBrush CwNormalBorder = new(Color.FromArgb(30, 255, 255, 255));
    private static readonly SolidColorBrush CwHoverBorder = new(Color.FromArgb(165, 255, 255, 255));

    private readonly DispatcherTimer _downloadPollTimer;
    private readonly DispatcherTimer _toastTimer;
    private readonly DispatcherTimer _autoCloudSyncTimer;
    private DateTime _lastCloudSyncUtc = DateTime.MinValue;
    private bool _isCloudSyncRunning;
    private AppWindow? _appWindow;
    private bool _bootstrapped;

    // Native GPU Hero & Card Hover Live Preview Players (0% WebView, single reused instance each!)
    private const double HeroTargetVolume = 0.65;
    private readonly Random _rng = new();
    private MediaPlayer? _heroPlayer;
    private readonly DispatcherTimer _heroCooldownTimer;
    private readonly DispatcherTimer _heroClipDurationTimer;
    private readonly DispatcherTimer _heroResizeTimer;
    private Size _pendingHostSize;
    private int _heroPreviewSeq;
    private int _heroAudioFadeSeq;
    private int _rowRenderSeq;
    private bool _heroStreamLoaded;
    private bool _heroNeedsRandomJump;
    private bool _heroInCooldown;
    private MovieDetail? _heroDetail;
    private string? _heroPlayUrl;

    private MediaPlayer? _hoverPlayer;
    private readonly DispatcherTimer _cardHoverDwellTimer;
    private readonly DispatcherTimer _cardHoverCloseTimer;
    private readonly DispatcherTimer _hoverClipDurationTimer;
    private readonly Vector3Transition _hoverGlideTransition = new() { Duration = TimeSpan.FromMilliseconds(240) };
    private bool _hoverNeedsRandomJump;
    private bool _isHoverPopupOpen;
    private MovieCard? _pendingHoverMovie;
    private FrameworkElement? _pendingHoverAnchor;
    private WatchProgressRecord? _pendingHoverCw;
    private MovieCard? _activeHoverMovie;
    private WatchProgressRecord? _activeHoverCw;
    private MovieDetail? _activeHoverDetail;
    private string? _activeHoverPlayUrl;
    private bool _isPointerInHoverPopup;
    private int _hoverPreviewSeq;
    private int _hoverAudioFadeSeq;
    private int _hoverHideSeq;
    private readonly Dictionary<string, MovieDetail> _detailPreviewCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Task<MovieDetail?>> _inflightDetailTasks = new(StringComparer.OrdinalIgnoreCase);

    public MainWindow()
    {
        InitializeComponent();
        ConfigureWindowChrome();

        // Apply globally persisted Trailer Mute/Unmute state across ALL surfaces on launch!
        SyncMuteIconsAndPlayers(AppPreferences.IsTrailerMuted);
        AppPreferences.TrailerMutedChanged += OnGlobalTrailerMutedChanged;

        // Debounced resize handler (110ms): eliminates maximize/restore DXGI stutter & prevents video surface loss!
        _heroResizeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(110) };
        _heroResizeTimer.Tick += (_, _) =>
        {
            _heroResizeTimer.Stop();
            ApplyHeroResizeAndRecoverVideoSurface();
        };

        DetailOverlay.PlayRequested += DetailOverlay_PlayRequested;
        DetailOverlay.DownloadRequested += DetailOverlay_DownloadRequested;
        DetailOverlay.Opened += () =>
        {
            HideCardHoverPopup(immediate: true);
            PauseHeroPreview();
            UpdateFloatingDownloadPill();
        };
        DetailOverlay.Closed += () =>
        {
            UpdateFloatingDownloadPill();
            ResumeHeroPreviewIfEligible();
        };
        DetailOverlay.PauseDownloadRequested += async id =>
        {
            await RustCoreBridge.PauseDownloadAsync(id);
            await RefreshDownloadsAsync(renderIfVisible: _activeTab == "downloads");
            EnsureDownloadPollingIfActive();
        };
        DetailOverlay.ResumeDownloadRequested += async id =>
        {
            await RustCoreBridge.ResumeDownloadAsync(id);
            await RefreshDownloadsAsync(renderIfVisible: _activeTab == "downloads");
            EnsureDownloadPollingIfActive();
        };
        VideoPlayerOverlay.FullscreenRequested += VideoPlayerOverlay_FullscreenRequested;
        VideoPlayerOverlay.Closed += async () =>
        {
            UpdateFloatingDownloadPill();
            await RefreshWatchProgressAsync(rerenderHome: true);
            ResumeHeroPreviewIfEligible();
        };

        // Responsive Netflix hover dwell timer (420ms from idle, 180ms silky glide when moving card-to-card!)
        _cardHoverDwellTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(420) };
        _cardHoverDwellTimer.Tick += (_, _) =>
        {
            _cardHoverDwellTimer.Stop();
            if (_pendingHoverMovie != null && _pendingHoverAnchor != null &&
                !DetailOverlay.IsOpen && !VideoPlayerOverlay.IsOpen)
            {
                ShowCardHoverPopup(_pendingHoverMovie, _pendingHoverAnchor, _pendingHoverCw);
            }
        };

        // 180ms grace timer when moving cursor from card onto expanded hover popout or adjacent card
        _cardHoverCloseTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        _cardHoverCloseTimer.Tick += (_, _) =>
        {
            _cardHoverCloseTimer.Stop();
            if (!_isPointerInHoverPopup && _pendingHoverMovie == null)
            {
                HideCardHoverPopup(immediate: false);
            }
        };

        // Netflix Hero Trailer Cycle: play random 2-minute mid-movie clip -> slow 2.2s visual + audio fade -> rest 15s -> replay!
        _heroCooldownTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _heroCooldownTimer.Tick += (_, _) =>
        {
            _heroCooldownTimer.Stop();
            _heroInCooldown = false;
            if (_heroPlayer != null && _heroStreamLoaded && IsHeroPreviewEligible())
            {
                TriggerNextRandomHeroClip();
            }
        };

        _heroClipDurationTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(120) };
        _heroClipDurationTimer.Tick += async (_, _) =>
        {
            _heroClipDurationTimer.Stop();
            _heroInCooldown = true;
            int seqSnap = _heroPreviewSeq;
            HeroVideoHost.Opacity = 0; // Cinema-slow 2.2s visual dissolve back to Hero backdrop + Logo!
            double startVol = _heroPlayer?.Volume ?? HeroTargetVolume;
            await FadeHeroVolumeAsync(startVol, 0.0, 2200, seqSnap);
            if (seqSnap != _heroPreviewSeq) return;
            _heroPlayer?.Pause();
            _heroCooldownTimer.Stop();
            _heroCooldownTimer.Start();
        };

        // Silent automatic cloud watch-history sync every 3 minutes (zero manual button needed!)
        _autoCloudSyncTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(3) };
        _autoCloudSyncTimer.Tick += async (_, _) => await SilentAutoCloudSyncAsync();

        // Cap Card Hover preview at 90 seconds then fade smoothly back to card artwork + audio fade-out
        _hoverClipDurationTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(90) };
        _hoverClipDurationTimer.Tick += async (_, _) =>
        {
            _hoverClipDurationTimer.Stop();
            int seqSnap = _hoverPreviewSeq;
            HoverVideoHost.Opacity = 0;
            double startVol = _hoverPlayer?.Volume ?? HeroTargetVolume;
            await FadeHoverVolumeAsync(startVol, 0.0, 950, seqSnap);
            if (seqSnap != _hoverPreviewSeq) return;
            _hoverPlayer?.Pause();
        };

        // Smart polling: ONLY ticks (600ms) while a download is actively running -> crisp live progress bars!
        _downloadPollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _downloadPollTimer.Tick += async (_, _) =>
        {
            await RefreshDownloadsAsync(renderIfVisible: _activeTab == "downloads");
            if (!_downloads.Any(d => d.Status == "downloading" || d.Status == "queued"))
            {
                _downloadPollTimer.Stop();
            }
        };

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.2) };
        _toastTimer.Tick += (_, _) =>
        {
            ToastBanner.Visibility = Visibility.Collapsed;
            _toastTimer.Stop();
        };

        Activated += MainWindow_Activated;

        // Kick off instant boot immediately in constructor (doesn't wait for Activated event!)
        _bootstrapped = true;
        UpdateNavHighlight();
        _ = InitializeAndLoadAsync(forceFreshNetwork: false, useStartupPreload: true);
        Closed += (_, _) =>
        {
            AppPreferences.TrailerMutedChanged -= OnGlobalTrailerMutedChanged;
            _autoCloudSyncTimer.Stop();
            _heroResizeTimer.Stop();
            _downloadPollTimer.Stop();
            _heroClipDurationTimer.Stop();
            _heroCooldownTimer.Stop();
            _cardHoverDwellTimer.Stop();
            _cardHoverCloseTimer.Stop();
            _hoverClipDurationTimer.Stop();

            // Persist current window state (Maximized vs Restored size) synchronously before hiding!
            if (_appWindow?.Presenter is OverlappedPresenter closingOp)
            {
                bool isMax = closingOp.State == OverlappedPresenterState.Maximized;
                if (isMax)
                {
                    AppPreferences.UpdateWindowState(maximized: true, sync: true);
                }
                else if (closingOp.State == OverlappedPresenterState.Restored)
                {
                    AppPreferences.UpdateWindowState(
                        maximized: false,
                        normalWidth: _appWindow.Size.Width,
                        normalHeight: _appWindow.Size.Height,
                        sync: true);
                }
            }

            // Persist watch progress synchronously ONLY if full player is open (~2ms local write)
            VideoPlayerOverlay.SaveProgressSyncOnExit();

            // Hide window IMMEDIATELY (< 5ms visual close!) and tear down Media Foundation off the UI thread!
            try { _appWindow?.Hide(); } catch { }

            var hp = _heroPlayer;
            var hvp = _hoverPlayer;
            _heroPlayer = null;
            _hoverPlayer = null;
            DetailOverlay.DisposePlayer();

            var cleanupTask = Task.Run(() =>
            {
                try { hp?.Pause(); hp?.Dispose(); } catch { }
                try { hvp?.Pause(); hvp?.Dispose(); } catch { }
            });
            cleanupTask.Wait(150);
            Environment.Exit(0);
        };
    }

    private void MainWindow_Activated(object sender, WindowActivatedEventArgs args)
    {
        if (!_bootstrapped)
        {
            _bootstrapped = true;
            UpdateNavHighlight();
            _ = InitializeAndLoadAsync(forceFreshNetwork: false, useStartupPreload: true);
            return;
        }

        // Automatically sync latest watch history silently whenever user returns to the window (60s cooldown)
        if (args.WindowActivationState != WindowActivationState.Deactivated)
        {
            _ = SilentAutoCloudSyncAsync();
        }
    }

    private string _headerLayoutMode = "";

    private void TopNavBar_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        double w = e.NewSize.Width;
        string mode = w >= 1340 ? "wide" : (w >= 1060 ? "medium" : "narrow");
        if (mode == _headerLayoutMode) return;
        _headerLayoutMode = mode;

        if (mode == "wide")
        {
            TopNavBar.Padding = new Thickness(28, 0, 148, 0);
            NavLeftStack.Spacing = 20;
            NavRightStack.Spacing = 8;
            BrandTitleText.Visibility = Visibility.Visible;
            NavTabsPanel.Visibility = Visibility.Visible;
            NavCompactMenuBtn.Visibility = Visibility.Collapsed;
            NavLatestBtn.Content = "Mới & Phổ biến";
            NavMyListBtn.Content = "LIXFNET của tôi";
            NavLanguagesBtn.Content = "Duyệt tìm theo ngôn ngữ";
            var widePad = new Thickness(12, 6, 12, 6);
            NavHomeBtn.Padding = widePad;
            NavSeriesBtn.Padding = widePad;
            NavMoviesBtn.Padding = widePad;
            NavLatestBtn.Padding = widePad;
            NavMyListBtn.Padding = widePad;
            NavLanguagesBtn.Padding = widePad;
            SearchBox.Width = 220;
            SearchBox.PlaceholderText = "Tìm phim, diễn viên, anime...";
            NavRefreshBtn.Visibility = Visibility.Visible;
        }
        else if (mode == "medium")
        {
            TopNavBar.Padding = new Thickness(20, 0, 142, 0);
            NavLeftStack.Spacing = 12;
            NavRightStack.Spacing = 6;
            BrandTitleText.Visibility = Visibility.Visible;
            NavTabsPanel.Visibility = Visibility.Visible;
            NavCompactMenuBtn.Visibility = Visibility.Collapsed;
            NavLatestBtn.Content = "Mới & Hot";
            NavMyListBtn.Content = "Của tôi";
            NavLanguagesBtn.Content = "Ngôn ngữ";
            var medPad = new Thickness(9, 5, 9, 5);
            NavHomeBtn.Padding = medPad;
            NavSeriesBtn.Padding = medPad;
            NavMoviesBtn.Padding = medPad;
            NavLatestBtn.Padding = medPad;
            NavMyListBtn.Padding = medPad;
            NavLanguagesBtn.Padding = medPad;
            SearchBox.Width = 175;
            SearchBox.PlaceholderText = "Tìm phim...";
            NavRefreshBtn.Visibility = Visibility.Visible;
        }
        else
        {
            // Narrow / Split-screen (< 1060px): Netflix-style compact "Trang chủ ⌄" menu -> ZERO overflow under _ □ X!
            TopNavBar.Padding = new Thickness(14, 0, 140, 0);
            NavLeftStack.Spacing = 10;
            NavRightStack.Spacing = 6;
            BrandTitleText.Visibility = w >= 720 ? Visibility.Visible : Visibility.Collapsed;
            NavTabsPanel.Visibility = Visibility.Collapsed;
            NavCompactMenuBtn.Visibility = Visibility.Visible;
            SearchBox.Width = w >= 860 ? 180 : 135;
            SearchBox.PlaceholderText = "Tìm phim...";
            NavRefreshBtn.Visibility = w >= 780 ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void ConfigureWindowChrome()
    {
        var hwnd = WindowNative.GetWindowHandle(this);
        var windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
        _appWindow = AppWindow.GetFromWindowId(windowId);

        if (_appWindow != null)
        {
            var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
            if (File.Exists(iconPath))
            {
                _appWindow.SetIcon(iconPath);
            }
            _appWindow.Resize(new Windows.Graphics.SizeInt32(AppPreferences.WindowWidth, AppPreferences.WindowHeight));
            if (AppPreferences.WindowMaximized && _appWindow.Presenter is OverlappedPresenter startOp)
            {
                startOp.Maximize();
            }
            _appWindow.Changed += AppWindow_Changed;

            if (AppWindowTitleBar.IsCustomizationSupported())
            {
                ExtendsContentIntoTitleBar = true;
                // Bind drag region ONLY to empty middle strip so SearchBox supports full drag-select text!
                SetTitleBar(TitleBarDragRegion);
                var tb = _appWindow.TitleBar;
                tb.ButtonBackgroundColor = Colors.Transparent;
                tb.ButtonInactiveBackgroundColor = Colors.Transparent;
                tb.ButtonForegroundColor = Colors.White;
                tb.ButtonHoverBackgroundColor = Color.FromArgb(40, 255, 255, 255);
                tb.ButtonHoverForegroundColor = Colors.White;
            }
        }
    }

    private void AppWindow_Changed(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (VideoPlayerOverlay.IsOpen) return;
        if (!args.DidPresenterChange && !args.DidSizeChange) return;

        if (sender.Presenter is OverlappedPresenter op)
        {
            if (op.State == OverlappedPresenterState.Maximized)
            {
                AppPreferences.UpdateWindowState(maximized: true);
            }
            else if (op.State == OverlappedPresenterState.Restored)
            {
                AppPreferences.UpdateWindowState(
                    maximized: false,
                    normalWidth: sender.Size.Width,
                    normalHeight: sender.Size.Height);
            }
        }
    }

    private async Task InitializeAndLoadAsync(bool forceFreshNetwork = false, bool useStartupPreload = false)
    {
        ApiEnvelope<InitInfo> initRes;
        ApiEnvelope<AuthUser?> localAuthRes;
        ApiEnvelope<HomeCatalogResponse?> cachedCatRes;

        if (useStartupPreload && !forceFreshNetwork)
        {
            // Consume preload bundle already running in parallel since App() constructor (< 15ms!)
            var bundle = await RustCoreBridge.BeginStartupPreload();
            initRes = bundle.Init;
            if (!initRes.Ok)
            {
                GlobalLoadingOverlay.Visibility = Visibility.Collapsed;
                ShowToast($"Lỗi khởi động Rust Core: {initRes.Error}");
                return;
            }
            DownloadsPathText.Text = $"Thư mục lưu phim Offline: {initRes.Data?.DownloadsDir}";
            if (bundle.Downloads is { Ok: true, Data: not null })
            {
                _downloads = bundle.Downloads.Data;
                int cnt = _downloads.Count;
                DownloadBadge.Visibility = cnt > 0 ? Visibility.Visible : Visibility.Collapsed;
                DownloadBadgeText.Text = cnt.ToString();
                DetailOverlay.UpdateDownloads(_downloads);
                UpdateFloatingDownloadPill();
            }
            if (bundle.WatchProgress is { Ok: true, Data: not null })
            {
                _watchProgress = bundle.WatchProgress.Data;
                DetailOverlay.UpdateWatchProgress(_watchProgress);
            }
            if (bundle.MyList is { Ok: true, Data: not null })
            {
                _myList = bundle.MyList.Data;
            }
            localAuthRes = bundle.LocalAuth ?? new ApiEnvelope<AuthUser?> { Ok = false };
            cachedCatRes = bundle.CachedCatalog ?? new ApiEnvelope<HomeCatalogResponse?> { Ok = false };
        }
        else
        {
            initRes = await RustCoreBridge.InitAsync();
            if (!initRes.Ok)
            {
                GlobalLoadingOverlay.Visibility = Visibility.Collapsed;
                ShowToast($"Lỗi khởi động Rust Core: {initRes.Error}");
                return;
            }

            DownloadsPathText.Text = $"Thư mục lưu phim Offline: {initRes.Data?.DownloadsDir}";

            var dlTask = RefreshDownloadsAsync(renderIfVisible: false);
            var localAuthTask = RustCoreBridge.AuthMeLocalAsync();
            var localWpTask = RefreshWatchProgressAsync(rerenderHome: false);
            var localMlTask = RefreshMyListAsync(rerenderIfVisible: false);
            var cachedCatTask = forceFreshNetwork
                ? Task.FromResult<ApiEnvelope<HomeCatalogResponse?>>(new ApiEnvelope<HomeCatalogResponse?> { Ok = false })
                : RustCoreBridge.GetCachedHomeCatalogAsync();

            await Task.WhenAll(dlTask, localAuthTask, localWpTask, localMlTask, cachedCatTask);
            localAuthRes = localAuthTask.Result;
            cachedCatRes = cachedCatTask.Result;
        }

        EnsureDownloadPollingIfActive();

        _currentUser = localAuthRes.Ok ? localAuthRes.Data : null;
        UpdateAuthHeaderUi();

        if (_currentUser == null)
        {
            _autoCloudSyncTimer.Stop();
            GlobalLoadingOverlay.Visibility = Visibility.Collapsed;
            ShowLoginGate(requireAuth: true);
            return;
        }

        if (!_autoCloudSyncTimer.IsEnabled) _autoCloudSyncTimer.Start();

        if (!forceFreshNetwork && cachedCatRes.Ok && cachedCatRes.Data != null &&
            (cachedCatRes.Data.Rows.Count > 0 || cachedCatRes.Data.NewlyUpdated.Count > 0))
        {
            // STALE-WHILE-REVALIDATE: Render full Home UI IMMEDIATELY (ZERO spinner flash!)
            _catalog = cachedCatRes.Data;
            GlobalLoadingOverlay.Visibility = Visibility.Collapsed;
            RenderCurrentTab();
            _ = BackgroundRevalidateStartupAsync();
            return;
        }

        // First-ever cold launch (no disk cache yet) or explicit Refresh click:
        await LoadCatalogAndHomeAsync();
    }

    private async Task BackgroundRevalidateStartupAsync()
    {
        try
        {
            // Sync Firebase cloud watch history + fetch fresh catalog silently in parallel!
            _lastCloudSyncUtc = DateTime.UtcNow;
            var prevWpSig = string.Join("|", _watchProgress.Select(w => $"{w.MovieSlug}:{w.EpisodeName}:{(int)w.CurrentTimeSec}"));

            var authTask = RustCoreBridge.AuthMeAsync();
            var freshCatTask = RustCoreBridge.GetHomeCatalogAsync();
            await authTask;

            if (authTask.Result.Ok && authTask.Result.Data != null)
            {
                _currentUser = authTask.Result.Data;
                UpdateAuthHeaderUi();
                await RefreshMyListAsync(rerenderIfVisible: _activeTab == "mylist");
                var wpRes = await RustCoreBridge.ListWatchProgressAsync();
                if (wpRes.Ok && wpRes.Data != null)
                {
                    var nextWpSig = string.Join("|", wpRes.Data.Select(w => $"{w.MovieSlug}:{w.EpisodeName}:{(int)w.CurrentTimeSec}"));
                    _watchProgress = wpRes.Data;
                    DetailOverlay.UpdateWatchProgress(_watchProgress);
                    if (prevWpSig != nextWpSig && _activeTab == "home" && _catalog != null &&
                        !DetailOverlay.IsOpen && !VideoPlayerOverlay.IsOpen && !_isHoverPopupOpen)
                    {
                        double savedScroll = HomeScrollViewer.VerticalOffset;
                        RenderCurrentTab();
                        if (savedScroll > 10) HomeScrollViewer.ChangeView(null, savedScroll, null, disableAnimation: true);
                    }
                }
            }

            var freshCat = await freshCatTask;
            if (freshCat.Ok && freshCat.Data != null &&
                (freshCat.Data.Rows.Count > 0 || freshCat.Data.NewlyUpdated.Count > 0))
            {
                _catalog = freshCat.Data;
                // Only swap live UI if user hasn't scrolled/opened modal/started watching; disk cache is ALREADY updated for instant next boot!
                if (_activeTab == "home" && HomeScrollViewer.VerticalOffset < 20 &&
                    !DetailOverlay.IsOpen && !VideoPlayerOverlay.IsOpen && !_isHoverPopupOpen && !_heroStreamLoaded)
                {
                    RenderCurrentTab();
                }
            }
        }
        catch { }
    }

    private async Task LoadCatalogAndHomeAsync()
    {
        GlobalLoadingOverlay.Visibility = Visibility.Visible;

        await RefreshWatchProgressAsync(rerenderHome: false);

        var catRes = await RustCoreBridge.GetHomeCatalogAsync();
        GlobalLoadingOverlay.Visibility = Visibility.Collapsed;

        if (catRes.Ok && catRes.Data != null &&
            (catRes.Data.Rows.Count > 0 || catRes.Data.NewlyUpdated.Count > 0 || catRes.Data.Series.Count > 0 || catRes.Data.SingleMovies.Count > 0))
        {
            _catalog = catRes.Data;
            RenderCurrentTab();
        }
        else
        {
            ShowToast("Không có kết nối mạng — đã tự động mở mục Phim Đã Tải (Offline)!");
            _activeTab = "downloads";
            UpdateNavHighlight();
            SwitchMainView("downloads");
            RenderDownloadsList();
        }
    }

    private void ShowLoginGate(bool requireAuth)
    {
        HideCardHoverPopup();
        StopHeroPreview();
        LoginErrorBanner.Visibility = Visibility.Collapsed;
        LoginPasswordBox.Password = "";
        CloseLoginBtn.Visibility = requireAuth ? Visibility.Collapsed : Visibility.Visible;
        bool hasOffline = _downloads.Any(d => d.Status == "completed");
        OfflineOnlyBtn.Visibility = requireAuth && hasOffline ? Visibility.Visible : Visibility.Collapsed;
        LoginOverlay.Visibility = Visibility.Visible;
        LoginUsernameBox.Focus(FocusState.Programmatic);
    }

    private void EnsureDownloadPollingIfActive()
    {
        if (_downloads.Any(d => d.Status == "downloading" || d.Status == "queued"))
        {
            if (!_downloadPollTimer.IsEnabled) _downloadPollTimer.Start();
        }
        else if (_downloadPollTimer.IsEnabled)
        {
            _downloadPollTimer.Stop();
        }
    }

    private async Task RefreshWatchProgressAsync(bool rerenderHome)
    {
        var wpRes = await RustCoreBridge.ListWatchProgressAsync();
        if (wpRes.Ok && wpRes.Data != null)
        {
            _watchProgress = wpRes.Data;
            DetailOverlay.UpdateWatchProgress(_watchProgress);
            if (rerenderHome && _activeTab == "home" && _catalog != null)
            {
                RenderCurrentTab();
            }
            else if (_activeTab == "mylist")
            {
                RenderMyListTab();
            }
            else if (_activeTab == "downloads")
            {
                RenderDownloadsList();
            }
        }
    }

    private async Task RefreshMyListAsync(bool rerenderIfVisible)
    {
        var mlRes = await RustCoreBridge.ListMyListAsync();
        if (mlRes.Ok && mlRes.Data != null)
        {
            _myList = mlRes.Data;
            if (rerenderIfVisible && _activeTab == "mylist")
            {
                RenderMyListTab();
            }
        }
    }

    private bool IsInMyList(string slug) =>
        !string.IsNullOrWhiteSpace(slug) &&
        _myList.Any(m => string.Equals(m.Slug, slug, StringComparison.OrdinalIgnoreCase));

    private double GetSavedResumeSeconds(string movieSlug, string episodeName)
    {
        var wp = _watchProgress.FirstOrDefault(w =>
            string.Equals(w.MovieSlug, movieSlug, StringComparison.OrdinalIgnoreCase) &&
            (string.Equals(w.EpisodeName, episodeName, StringComparison.OrdinalIgnoreCase) ||
             episodeName.Equals("Full", StringComparison.OrdinalIgnoreCase)));
        if (wp != null && wp.CurrentTimeSec >= 5 && wp.ProgressPercent < 97)
        {
            return wp.CurrentTimeSec;
        }
        return 0;
    }

    private async Task RefreshDownloadsAsync(bool renderIfVisible)
    {
        var prevActiveIds = _downloads
            .Where(d => d.Status == "downloading" || d.Status == "queued")
            .Select(d => d.Id)
            .ToHashSet();

        var res = await RustCoreBridge.ListDownloadsAsync();
        if (!res.Ok || res.Data == null) return;
        _downloads = res.Data;

        // Notify user immediately when any active download finishes!
        foreach (var dl in _downloads)
        {
            if (dl.Status == "completed" && prevActiveIds.Contains(dl.Id))
            {
                ShowToast($"✓ Đã tải xong \"{dl.MovieTitle} ({dl.EpisodeName})\" — sẵn sàng xem Offline!");
            }
        }

        int activeOrCompleted = _downloads.Count;
        DownloadBadge.Visibility = activeOrCompleted > 0 ? Visibility.Visible : Visibility.Collapsed;
        DownloadBadgeText.Text = activeOrCompleted.ToString();

        // Update live progress inside MovieDetailOverlay if currently open!
        DetailOverlay.UpdateDownloads(_downloads);

        // Update bottom-right Floating Download Pill (ONLY shown when browsing outside modal/player/downloads!)
        UpdateFloatingDownloadPill();

        if (renderIfVisible)
        {
            RenderDownloadsList();
        }
    }

    private void UpdateFloatingDownloadPill()
    {
        var activeDl = _downloads.FirstOrDefault(d => d.Status == "downloading" || d.Status == "queued");
        if (activeDl != null && !DetailOverlay.IsOpen && !VideoPlayerOverlay.IsOpen && _activeTab != "downloads")
        {
            FloatingDownloadPill.Visibility = Visibility.Visible;
            FloatingDlTitleText.Text = $"{activeDl.MovieTitle} • {activeDl.EpisodeName}";
            FloatingDlPctText.Text = activeDl.TotalSegments == 0 ? "..." : $"{activeDl.ProgressPercent:F0}%";
            FloatingDlBar.IsIndeterminate = activeDl.TotalSegments == 0;
            FloatingDlBar.Value = activeDl.ProgressPercent;
            FloatingDlMetaText.Text = activeDl.TotalSegments == 0
                ? "Đang chuẩn bị tải..."
                : $"{activeDl.SizeFormatted}" + (activeDl.SpeedBytesPerSec > 0 ? $" • {activeDl.SpeedFormatted}" : "");
        }
        else
        {
            FloatingDownloadPill.Visibility = Visibility.Collapsed;
        }
    }

    private void SwitchMainView(string view)
    {
        HideCardHoverPopup(immediate: true);
        HomeScrollViewer.Visibility = view == "home" ? Visibility.Visible : Visibility.Collapsed;
        MyListScrollViewer.Visibility = view == "mylist" ? Visibility.Visible : Visibility.Collapsed;
        LanguagesScrollViewer.Visibility = view == "languages" ? Visibility.Visible : Visibility.Collapsed;
        SearchScrollViewer.Visibility = view == "search" ? Visibility.Visible : Visibility.Collapsed;
        DownloadsScrollViewer.Visibility = view == "downloads" ? Visibility.Visible : Visibility.Collapsed;
        if (view != "home")
        {
            PauseHeroPreview();
        }
        else
        {
            ResumeHeroPreviewIfEligible();
        }
        UpdateFloatingDownloadPill();
    }

    private void UpdateNavHighlight()
    {
        SetNavStyle(NavHomeBtn, _activeTab == "home");
        SetNavStyle(NavSeriesBtn, _activeTab == "series");
        SetNavStyle(NavMoviesBtn, _activeTab == "movies");
        SetNavStyle(NavLatestBtn, _activeTab == "latest");
        SetNavStyle(NavMyListBtn, _activeTab == "mylist");
        SetNavStyle(NavLanguagesBtn, _activeTab == "languages");

        NavCompactLabel.Text = _activeTab switch
        {
            "series" => "Series",
            "movies" => "Phim",
            "latest" => "Mới & Phổ biến",
            "mylist" => "LIXFNET của tôi",
            "languages" => "Ngôn ngữ",
            "downloads" => "Đã tải Offline",
            _ => "Trang chủ",
        };

        // Highlight compact Offline Downloads icon button when viewing downloads
        NavDownloadsBtn.Background = new SolidColorBrush(_activeTab == "downloads"
            ? Color.FromArgb(255, 229, 9, 20)
            : Color.FromArgb(31, 255, 255, 255));
    }

    private static void SetNavStyle(Button btn, bool active)
    {
        btn.Background = new SolidColorBrush(active ? Color.FromArgb(255, 43, 43, 50) : Colors.Transparent);
        btn.Foreground = new SolidColorBrush(active ? Colors.White : Color.FromArgb(255, 195, 195, 205));
        btn.BorderBrush = new SolidColorBrush(active ? Color.FromArgb(45, 255, 255, 255) : Colors.Transparent);
        btn.BorderThickness = new Thickness(1);
    }

    private void RenderCurrentTab()
    {
        if (_activeTab == "downloads")
        {
            SwitchMainView("downloads");
            RenderDownloadsList();
            return;
        }
        if (_activeTab == "mylist")
        {
            SwitchMainView("mylist");
            RenderMyListTab();
            return;
        }
        if (_activeTab == "languages")
        {
            SwitchMainView("languages");
            RenderLanguagesTab();
            return;
        }

        SwitchMainView("home");
        HomeScrollViewer.ChangeView(null, 0, null, disableAnimation: true);
        int renderSeq = ++_rowRenderSeq;
        HomeRowsContainer.Children.Clear();
        CategoryFilteredPanel.Visibility = Visibility.Collapsed;
        HomeRowsContainer.Visibility = Visibility.Visible;

        if (_catalog == null) return;

        // Show Hero Banner ONLY on Trang chủ (exact match to Web: Series / Phim / Mới & Phổ biến have clean Category Header!)
        if (_activeTab == "home")
        {
            CategoryHeaderPanel.Visibility = Visibility.Collapsed;
            _heroMovie = _catalog.Hero ?? _catalog.NewlyUpdated.FirstOrDefault();
            _heroDetail = null;
            StopHeroPreview();
            if (_heroMovie != null)
            {
                HeroContainer.Visibility = Visibility.Visible;
                SetDecodedImage(HeroBackdropImg, _heroMovie.ImageUrl, 1280);
                HeroCategoryBadgeText.Text = string.IsNullOrWhiteSpace(_catalog.HeroBadge)
                    ? "MỚI CẬP NHẬT HÔM NAY"
                    : _catalog.HeroBadge.ToUpperInvariant();

                if (!string.IsNullOrWhiteSpace(_heroMovie.LogoUrl))
                {
                    SetDecodedImage(HeroLogoImg, _heroMovie.LogoUrl, 440);
                    HeroLogoImg.Visibility = Visibility.Visible;
                    HeroTitleText.Visibility = Visibility.Collapsed;
                }
                else
                {
                    HeroLogoImg.Visibility = Visibility.Collapsed;
                    HeroTitleText.Visibility = Visibility.Visible;
                    HeroTitleText.Text = _heroMovie.TitleUpper;
                }

                HeroSubTitleText.Text = _heroMovie.SubTitle.ToUpperInvariant();
                HeroSubTitleText.Visibility = string.IsNullOrWhiteSpace(_heroMovie.SubTitle)
                    ? Visibility.Collapsed
                    : Visibility.Visible;

                var typeLabel = _heroMovie.MovieType == "series" ? "Series" : "Phim lẻ";
                var matchPct = _heroMovie.Rating > 0
                    ? Math.Min(99, Math.Max(75, (int)Math.Round(_heroMovie.Rating * 10 + 5)))
                    : 95;
                HeroMetaText.Text = $"{typeLabel}  •  {(_heroMovie.Year > 0 ? _heroMovie.Year.ToString() : "Mới")}  •  {_heroMovie.Quality}  •  {matchPct}% Phù hợp";
                HeroEpisodePill.Text = string.IsNullOrWhiteSpace(_heroMovie.EpisodeCurrent) ? "Full" : _heroMovie.EpisodeCurrent;
                HeroQualityPill.Text = $"Đã có bản {_heroMovie.Quality}";

                _ = StartHeroLivePreviewAsync(_heroMovie, ++_heroPreviewSeq);
            }
            else
            {
                HeroContainer.Visibility = Visibility.Collapsed;
            }

            // Only display genuinely in-progress movies (< 95%) in Continue Watching (matches web!)
            var inProgressList = _watchProgress
                .Where(w => w.ProgressPercent < 95.0)
                .ToList();
            if (inProgressList.Count > 0)
            {
                HomeRowsContainer.Children.Add(BuildContinueWatchingRow(inProgressList));
            }

            if (_catalog.Rows.Count > 0)
            {
                var nonEmptyRows = _catalog.Rows.Where(r => r.Movies.Count > 0).ToList();
                int immediateCount = Math.Min(3, nonEmptyRows.Count);
                for (int i = 0; i < immediateCount; i++)
                {
                    AppendCatalogRow(nonEmptyRows[i]);
                }
                if (nonEmptyRows.Count > immediateCount)
                {
                    _ = AppendRemainingRowsStaggeredAsync(nonEmptyRows, immediateCount, renderSeq);
                }
            }
            else
            {
                AddMovieRow("Phim mới cập nhật hôm nay", _catalog.NewlyUpdated);
                AddMovieRow("Phim bộ nổi bật", _catalog.Series);
                AddMovieRow("Phim lẻ chọn lọc", _catalog.SingleMovies);
                AddMovieRow("Hoạt hình & Anime", _catalog.Anime);
            }
            return;
        }

        // Hide Hero & pause Hero trailer on Series / Phim / Mới & Phổ biến (Matches Web!)
        StopHeroPreview();
        HeroContainer.Visibility = Visibility.Collapsed;
        CategoryHeaderPanel.Visibility = Visibility.Visible;

        if (_activeTab == "series")
        {
            CategoryHeadingText.Text = "Chương trình truyền hình & Series";
            SetupCategoryFilterCombo(SeriesFilterOptions);
            RenderSeriesDefaultRows();
        }
        else if (_activeTab == "movies")
        {
            CategoryHeadingText.Text = "Phim điện ảnh & Phim lẻ";
            SetupCategoryFilterCombo(MoviesFilterOptions);
            RenderMoviesDefaultRows();
        }
        else if (_activeTab == "latest")
        {
            CategoryHeadingText.Text = "Mới & Phổ biến";
            CategoryFilterCombo.Visibility = Visibility.Collapsed;
            CategoryFilterSpinner.Visibility = Visibility.Collapsed;
            RenderLatestRows();
        }
    }

    private List<MovieCard> FindCatalogRowMovies(string rowId) =>
        _catalog?.Rows.FirstOrDefault(r => string.Equals(r.Id, rowId, StringComparison.OrdinalIgnoreCase))?.Movies
        ?? new List<MovieCard>();

    private void SetupCategoryFilterCombo(FilterOption[] options)
    {
        _suppressFilterEvents = true;
        CategoryFilterCombo.Visibility = Visibility.Visible;
        CategoryFilterCombo.ItemsSource = options.Select(o => o.Label).ToList();
        CategoryFilterCombo.Tag = options;
        CategoryFilterCombo.SelectedIndex = 0;
        _activeCategoryFilter = options[0];
        _suppressFilterEvents = false;
    }

    private void RenderSeriesDefaultRows()
    {
        if (_catalog == null) return;
        HomeRowsContainer.Children.Clear();
        HomeRowsContainer.Visibility = Visibility.Visible;
        CategoryFilteredPanel.Visibility = Visibility.Collapsed;

        // Exact 5 Web Series rows (from lixfnet/app/series/page.tsx)
        AddMovieRow("TV Shows mới nhất", FindCatalogRowMovies("shows"));
        AddMovieRow("Phim bộ truyền hình đặc sắc", _catalog.Series);
        AddMovieRow("Series Hàn Quốc nổi bật", FindCatalogRowMovies("korea"));
        AddMovieRow("Series truyền hình Mỹ", FindCatalogRowMovies("us"));
        AddMovieRow("Anime & Phim hoạt hình dài tập", _catalog.Anime);
    }

    private void RenderMoviesDefaultRows()
    {
        if (_catalog == null) return;
        HomeRowsContainer.Children.Clear();
        HomeRowsContainer.Visibility = Visibility.Visible;
        CategoryFilteredPanel.Visibility = Visibility.Collapsed;

        // Exact 7 Web Movies rows (from lixfnet/app/movies/page.tsx)
        AddMovieRow("Phim lẻ mới cập nhật", _catalog.SingleMovies);
        AddMovieRow("Phim điện ảnh Hollywood & Âu Mỹ", FindCatalogRowMovies("us"));
        AddMovieRow("Phim điện ảnh Hàn Quốc", FindCatalogRowMovies("korea"));
        AddMovieRow("Phim điện ảnh Việt Nam mới nhất", FindCatalogRowMovies("vietnam"));
        AddMovieRow("Phim hành động kịch tính", FindCatalogRowMovies("action"));
        AddMovieRow("Kinh dị rùng rợn", FindCatalogRowMovies("horror"));
        AddMovieRow("Tình cảm lãng mạn", FindCatalogRowMovies("romance"));
    }

    private async void RenderLatestRows()
    {
        if (_catalog == null) return;
        HomeRowsContainer.Children.Clear();
        HomeRowsContainer.Visibility = Visibility.Visible;
        CategoryFilteredPanel.Visibility = Visibility.Collapsed;

        // Exact Web Mới & Phổ biến rows (from lixfnet/app/latest/page.tsx + Top 10!)
        AddTop10Row("Top 10 series tại Việt Nam tuần này", FindCatalogRowMovies("netflix-series-top10"));
        AddTop10Row("Top 10 phim lẻ tại Việt Nam tuần này", FindCatalogRowMovies("netflix-films-top10"));
        AddMovieRow("Vừa mới cập nhật hôm nay", _catalog.NewlyUpdated);
        AddMovieRow("Danh sách mới cập nhật tiếp theo", FindCatalogRowMovies("new-updated-2"));
        AddMovieRow("TV Shows mới lên sóng", FindCatalogRowMovies("shows"));
        AddMovieRow("Phim lẻ mới phát hành", _catalog.SingleMovies);

        if (_latestPage3Cache != null && _latestPage3Cache.Count > 0)
        {
            AddMovieRow("Phim thịnh hành vừa cập nhật", _latestPage3Cache);
        }
        else
        {
            int seq = _rowRenderSeq;
            var res = await RustCoreBridge.BrowseMoviesAsync("latest", "latest", 3);
            if (seq == _rowRenderSeq && _activeTab == "latest" && res.Ok && res.Data != null && res.Data.Items.Count > 0)
            {
                _latestPage3Cache = res.Data.Items;
                AddMovieRow("Phim thịnh hành vừa cập nhật", _latestPage3Cache);
            }
        }
    }

    private async void CategoryFilterCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressFilterEvents || CategoryFilterCombo.Tag is not FilterOption[] options) return;
        int idx = CategoryFilterCombo.SelectedIndex;
        if (idx < 0 || idx >= options.Length) return;

        var opt = options[idx];
        _activeCategoryFilter = opt;

        if (opt.Value == "all")
        {
            if (_activeTab == "series") RenderSeriesDefaultRows();
            else if (_activeTab == "movies") RenderMoviesDefaultRows();
            return;
        }

        HomeRowsContainer.Visibility = Visibility.Collapsed;
        CategoryFilteredPanel.Visibility = Visibility.Visible;
        CategoryFilterSummaryText.Text = $"Kết quả lọc: {opt.Label}";
        CategoryFilterCountText.Text = "Năm ra mắt: Mới nhất → Cũ nhất";
        CategoryFilteredRepeater.ItemsSource = null;
        CategoryLoadMoreBtn.Visibility = Visibility.Collapsed;
        CategoryFilterSpinner.Visibility = Visibility.Visible;
        CategoryFilterSpinner.IsActive = true;

        _categoryFilterPage = 1;
        _categoryFilterItems = new List<MovieCard>();

        var res = await RustCoreBridge.BrowseMoviesAsync(opt.FilterType, opt.Value, 1);
        CategoryFilterSpinner.IsActive = false;
        CategoryFilterSpinner.Visibility = Visibility.Collapsed;

        if (_activeCategoryFilter?.Value != opt.Value) return;
        if (res.Ok && res.Data != null)
        {
            _categoryFilterTotalPages = res.Data.TotalPages;
            _categoryFilterItems = res.Data.Items.OrderByDescending(m => m.Year).ToList();
            CategoryFilteredRepeater.ItemsSource = _categoryFilterItems;
            CategoryFilterCountText.Text = res.Data.TotalItems > 0
                ? $"Đã tải {_categoryFilterItems.Count} / {res.Data.TotalItems:N0} phim • Mới nhất → Cũ nhất"
                : $"{_categoryFilterItems.Count} phim";
            CategoryLoadMoreBtn.Visibility = _categoryFilterPage < _categoryFilterTotalPages
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
    }

    private async void CategoryLoadMoreBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_activeCategoryFilter == null || _activeCategoryFilter.Value == "all") return;
        if (_categoryFilterPage >= _categoryFilterTotalPages) return;

        CategoryLoadMoreBtn.IsEnabled = false;
        CategoryLoadMoreBtn.Content = "Đang tải thêm...";
        int nextPage = _categoryFilterPage + 1;

        var res = await RustCoreBridge.BrowseMoviesAsync(_activeCategoryFilter.FilterType, _activeCategoryFilter.Value, nextPage);
        CategoryLoadMoreBtn.IsEnabled = true;
        CategoryLoadMoreBtn.Content = "Tải thêm phim";

        if (res.Ok && res.Data != null && res.Data.Items.Count > 0)
        {
            _categoryFilterPage = nextPage;
            var seen = _categoryFilterItems.Select(m => m.Slug).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var m in res.Data.Items)
            {
                if (seen.Add(m.Slug)) _categoryFilterItems.Add(m);
            }
            _categoryFilterItems = _categoryFilterItems.OrderByDescending(m => m.Year).ToList();
            CategoryFilteredRepeater.ItemsSource = _categoryFilterItems;
            CategoryFilterCountText.Text = $"Đã tải {_categoryFilterItems.Count} phim • Mới nhất → Cũ nhất";
            CategoryLoadMoreBtn.Visibility = _categoryFilterPage < _categoryFilterTotalPages
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
        else
        {
            CategoryLoadMoreBtn.Visibility = Visibility.Collapsed;
        }
    }

    // ================= LIXFNET CỦA TÔI TAB (Exact Web Parity + Offline!) =================

    private void MyListFilterBtn_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tag)
        {
            _myListFilter = tag;
            RenderMyListTab();
        }
    }

    private void RenderMyListTab()
    {
        var watching = _watchProgress.Where(w => w.ProgressPercent < 95.0).ToList();
        var watched = _watchProgress.Where(w => w.ProgressPercent >= 95.0).ToList();
        var saved = _myList;
        var offline = _downloads.Where(d => d.Status == "completed").ToList();

        MyListFilterAllBtn.Content = $"Tất cả ({watching.Count + saved.Count + watched.Count})";
        MyListFilterWatchingBtn.Content = $"Đang xem dở ({watching.Count})";
        MyListFilterSavedBtn.Content = $"Đã lưu xem sau ({saved.Count})";
        MyListFilterWatchedBtn.Content = $"Đã xem ({watched.Count})";
        MyListFilterOfflineBtn.Content = $"Đã tải Offline ({offline.Count})";

        SetNavStyle(MyListFilterAllBtn, _myListFilter == "all");
        SetNavStyle(MyListFilterWatchingBtn, _myListFilter == "watching");
        SetNavStyle(MyListFilterSavedBtn, _myListFilter == "saved");
        SetNavStyle(MyListFilterWatchedBtn, _myListFilter == "watched");
        SetNavStyle(MyListFilterOfflineBtn, _myListFilter == "offline");

        MyListContentPanel.Children.Clear();

        if (_myListFilter == "offline")
        {
            SwitchMainView("downloads");
            _activeTab = "downloads";
            UpdateNavHighlight();
            RenderDownloadsList();
            return;
        }

        bool showWatching = (_myListFilter == "all" || _myListFilter == "watching") && watching.Count > 0;
        bool showSaved = (_myListFilter == "all" || _myListFilter == "saved") && saved.Count > 0;
        bool showWatched = (_myListFilter == "all" || _myListFilter == "watched") && watched.Count > 0;

        if (!showWatching && !showSaved && !showWatched)
        {
            MyListContentPanel.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(255, 24, 24, 30)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(255, 42, 42, 52)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(32),
                HorizontalAlignment = HorizontalAlignment.Center,
                MaxWidth = 540,
                Child = new StackPanel
                {
                    Spacing = 10,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = _myListFilter switch
                            {
                                "watching" => "Không có phim nào đang xem dở",
                                "saved" => "Danh sách xem sau đang trống",
                                "watched" => "Bạn chưa xem xong bộ phim nào",
                                _ => "Danh sách của bạn đang trống",
                            },
                            FontSize = 19,
                            FontWeight = FontWeights.Bold,
                            Foreground = new SolidColorBrush(Colors.White),
                            HorizontalAlignment = HorizontalAlignment.Center,
                        },
                        new TextBlock
                        {
                            Text = "Rê chuột vào bất kỳ phim nào rồi nhấn dấu cộng (+) để lưu vào danh sách xem sau, hoặc bắt đầu xem phim để đồng bộ tiến trình trên mọi thiết bị.",
                            FontSize = 13,
                            Foreground = new SolidColorBrush(Color.FromArgb(255, 161, 161, 170)),
                            TextWrapping = TextWrapping.Wrap,
                            TextAlignment = TextAlignment.Center,
                        },
                    },
                },
            });
            return;
        }

        if (showWatching)
        {
            var sec = BuildMyListSectionHeader("Tiếp tục xem", watching.Count, Color.FromArgb(255, 229, 9, 20));
            var gridPanel = new VariableSizedWrapGrid
            {
                Orientation = Orientation.Horizontal,
                ItemWidth = 268,
                ItemHeight = 156,
            };
            foreach (var wp in watching)
            {
                gridPanel.Children.Add(BuildContinueWatchingCardElement(wp, 256, 144));
            }
            sec.Children.Add(gridPanel);
            MyListContentPanel.Children.Add(sec);
        }

        if (showSaved)
        {
            var sec = BuildMyListSectionHeader("Phim đã lưu xem sau", saved.Count, Color.FromArgb(255, 59, 130, 246));
            var gridPanel = new VariableSizedWrapGrid
            {
                Orientation = Orientation.Horizontal,
                ItemWidth = 268,
                ItemHeight = 156,
            };
            foreach (var m in saved)
            {
                var card = new NetflixMovieCard { Width = 256, Height = 144, Movie = m };
                card.CardClicked += movie => OpenMovieDetailWithHandoff(movie, fromHover: false);
                card.CardHoverEntered += AnyMovieCard_HoverEntered;
                card.CardHoverExited += AnyMovieCard_HoverExited;
                gridPanel.Children.Add(card);
            }
            sec.Children.Add(gridPanel);
            MyListContentPanel.Children.Add(sec);
        }

        if (showWatched)
        {
            var sec = BuildMyListSectionHeader("Phim đã xem", watched.Count, Color.FromArgb(255, 16, 185, 129));
            var gridPanel = new VariableSizedWrapGrid
            {
                Orientation = Orientation.Horizontal,
                ItemWidth = 268,
                ItemHeight = 156,
            };
            foreach (var wp in watched)
            {
                var m = WatchProgressToMovieCard(wp);
                var card = new NetflixMovieCard { Width = 256, Height = 144, Movie = m };
                card.CardClicked += movie => OpenMovieDetailWithHandoff(movie, fromHover: false);
                card.CardHoverEntered += AnyMovieCard_HoverEntered;
                card.CardHoverExited += AnyMovieCard_HoverExited;
                gridPanel.Children.Add(card);
            }
            sec.Children.Add(gridPanel);
            MyListContentPanel.Children.Add(sec);
        }
    }

    private static StackPanel BuildMyListSectionHeader(string title, int count, Color accent)
    {
        var section = new StackPanel { Spacing = 14 };
        var hdr = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        hdr.Children.Add(new Border
        {
            Width = 5,
            Height = 22,
            CornerRadius = new CornerRadius(2),
            Background = new SolidColorBrush(accent),
        });
        hdr.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = 20,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Colors.White),
            VerticalAlignment = VerticalAlignment.Center,
        });
        hdr.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(255, 38, 38, 46)),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(9, 2, 9, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = count.ToString(),
                FontSize = 11.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 180, 180, 190)),
            },
        });
        section.Children.Add(hdr);
        return section;
    }

    // ================= DUYỆT TÌM THEO NGÔN NGỮ TAB (Exact Web Parity!) =================

    private void RenderLanguagesTab()
    {
        if (!_languagesInitialized)
        {
            _languagesInitialized = true;
            _suppressFilterEvents = true;
            LangCountryCombo.ItemsSource = ApiCountries.Select(c => $"{c.Language} ({c.Name})").ToList();
            LangCountryCombo.SelectedIndex = 0;

            LangSortCombo.ItemsSource = new List<string>
            {
                "Sắp xếp: Đề xuất cho bạn",
                "Năm phát hành (Mới nhất)",
                "Năm phát hành (Cũ nhất)",
                "Tên phim (A-Z)",
            };
            LangSortCombo.SelectedIndex = 0;
            _suppressFilterEvents = false;
            BuildLangQuickPills();
        }
        else
        {
            BuildLangQuickPills();
        }

        if (_langMovies.Count == 0)
        {
            _ = LoadLanguageCountryAsync(_selectedLanguageCountry, page: 1, append: false);
        }
    }

    private void BuildLangQuickPills()
    {
        LangQuickPillsPanel.Children.Clear();
        foreach (var c in ApiCountries.Take(10))
        {
            var country = c;
            bool active = string.Equals(_selectedLanguageCountry.Slug, country.Slug, StringComparison.OrdinalIgnoreCase);
            var pill = new Button
            {
                Content = country.Name,
                CornerRadius = new CornerRadius(16),
                Padding = new Thickness(14, 6, 14, 6),
                FontSize = 12,
                FontWeight = active ? FontWeights.Bold : FontWeights.SemiBold,
                Background = new SolidColorBrush(active ? Colors.White : Color.FromArgb(255, 28, 28, 36)),
                Foreground = new SolidColorBrush(active ? Colors.Black : Color.FromArgb(255, 212, 212, 216)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(25, 255, 255, 255)),
                BorderThickness = new Thickness(1),
            };
            pill.Click += (_, _) => SelectLanguageCountry(country);
            LangQuickPillsPanel.Children.Add(pill);
        }
    }

    private void SelectLanguageCountry(CountryOption country)
    {
        _selectedLanguageCountry = country;
        int idx = Array.FindIndex(ApiCountries, c => c.Slug == country.Slug);
        if (idx >= 0)
        {
            _suppressFilterEvents = true;
            LangCountryCombo.SelectedIndex = idx;
            _suppressFilterEvents = false;
        }
        BuildLangQuickPills();
        _ = LoadLanguageCountryAsync(country, page: 1, append: false);
    }

    private void LangCountryCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressFilterEvents) return;
        int idx = LangCountryCombo.SelectedIndex;
        if (idx >= 0 && idx < ApiCountries.Length)
        {
            _selectedLanguageCountry = ApiCountries[idx];
            BuildLangQuickPills();
            _ = LoadLanguageCountryAsync(_selectedLanguageCountry, page: 1, append: false);
        }
    }

    private void LangSortCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressFilterEvents) return;
        _selectedLanguageSort = LangSortCombo.SelectedIndex switch
        {
            1 => "year-desc",
            2 => "year-asc",
            3 => "title-asc",
            _ => "suggested",
        };
        ApplyLanguageSortAndBind();
    }

    private async Task LoadLanguageCountryAsync(CountryOption country, int page, bool append)
    {
        if (!append && page == 1 && _langCountryCache.TryGetValue(country.Slug, out var cached))
        {
            _langMovies = new List<MovieCard>(cached.Items);
            _langPage = 1;
            _langTotalPages = cached.TotalPages;
            _langTotalItems = cached.TotalItems;
            ApplyLanguageSortAndBind();
            return;
        }

        if (!append)
        {
            LangLoadingRing.Visibility = Visibility.Visible;
            LangLoadingRing.IsActive = true;
            LangResultsRepeater.ItemsSource = null;
            LangLoadMoreBtn.Visibility = Visibility.Collapsed;
            LangMetaText.Text = $"Quốc gia: {country.Name} • Đang tải...";
        }

        var res = await RustCoreBridge.BrowseMoviesAsync("country", country.Slug, page);
        LangLoadingRing.IsActive = false;
        LangLoadingRing.Visibility = Visibility.Collapsed;

        if (_selectedLanguageCountry.Slug != country.Slug) return;

        if (res.Ok && res.Data != null)
        {
            if (append)
            {
                var seen = _langMovies.Select(m => m.Slug).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var m in res.Data.Items)
                {
                    if (seen.Add(m.Slug)) _langMovies.Add(m);
                }
            }
            else
            {
                _langMovies = new List<MovieCard>(res.Data.Items);
                if (page == 1 && res.Data.Items.Count > 0)
                {
                    _langCountryCache[country.Slug] = res.Data;
                }
            }
            _langPage = page;
            _langTotalPages = res.Data.TotalPages;
            _langTotalItems = res.Data.TotalItems;
            ApplyLanguageSortAndBind();
        }
    }

    private void ApplyLanguageSortAndBind()
    {
        IEnumerable<MovieCard> list = _langMovies;
        list = _selectedLanguageSort switch
        {
            "year-desc" => list.OrderByDescending(m => m.Year),
            "year-asc" => list.OrderBy(m => m.Year),
            "title-asc" => list.OrderBy(m => m.Title, StringComparer.CurrentCultureIgnoreCase),
            _ => list,
        };
        var bound = list.ToList();
        LangResultsRepeater.ItemsSource = bound;
        LangMetaText.Text = _langTotalItems > 0
            ? $"Quốc gia: {_selectedLanguageCountry.Name}  •  {_langTotalItems:N0} phim"
            : $"Quốc gia: {_selectedLanguageCountry.Name}  •  {bound.Count} phim";
        LangLoadMoreBtn.Content = $"Tải thêm phim (Trang {_langPage + 1} / {_langTotalPages})";
        LangLoadMoreBtn.Visibility = _langPage < _langTotalPages ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void LangLoadMoreBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_langPage >= _langTotalPages) return;
        LangLoadMoreBtn.IsEnabled = false;
        LangLoadMoreBtn.Content = "Đang tải thêm...";
        await LoadLanguageCountryAsync(_selectedLanguageCountry, _langPage + 1, append: true);
        LangLoadMoreBtn.IsEnabled = true;
    }

    private void AppendCatalogRow(HomeRowData row)
    {
        if (row.RowType == "top10")
        {
            AddTop10Row(row.Title, row.Movies);
        }
        else
        {
            AddMovieRow(row.Title, row.Movies);
        }
    }

    private async Task AppendRemainingRowsStaggeredAsync(List<HomeRowData> rows, int startIdx, int renderSeq)
    {
        for (int i = startIdx; i < rows.Count; i += 2)
        {
            await Task.Delay(24);
            if (renderSeq != _rowRenderSeq || _activeTab != "home") return;
            AppendCatalogRow(rows[i]);
            if (i + 1 < rows.Count) AppendCatalogRow(rows[i + 1]);
        }
    }

    private void AddTop10Row(string heading, List<MovieCard> movies)
    {
        if (movies == null || movies.Count == 0) return;
        var rowControl = new Top10RowControl();
        rowControl.SetData(heading, movies);
        rowControl.MovieSelected += movie =>
        {
            OpenMovieDetailWithHandoff(movie, fromHover: false);
        };
        rowControl.MovieHoverEntered += AnyMovieCard_HoverEntered;
        rowControl.MovieHoverExited += AnyMovieCard_HoverExited;
        HomeRowsContainer.Children.Add(rowControl);
    }

    private void AddMovieRow(string heading, List<MovieCard> movies)
    {
        if (movies == null || movies.Count == 0) return;
        var rowControl = new MovieRowControl();
        rowControl.SetData(heading, movies);
        rowControl.MovieSelected += movie =>
        {
            OpenMovieDetailWithHandoff(movie, fromHover: false);
        };
        rowControl.MovieHoverEntered += AnyMovieCard_HoverEntered;
        rowControl.MovieHoverExited += AnyMovieCard_HoverExited;
        HomeRowsContainer.Children.Add(rowControl);
    }

    private UIElement BuildContinueWatchingRow(List<WatchProgressRecord> items)
    {
        var section = new StackPanel { Spacing = 10 };
        section.Children.Add(new TextBlock
        {
            Text = "Tiếp tục xem cho bạn",
            FontSize = 19,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Colors.White),
            Margin = new Thickness(4, 0, 0, 0),
        });

        // Zero-ScrollViewer clipped arrow carousel (mouse wheel ALWAYS scrolls page vertically!)
        const double cardW = 256;
        const double cardGap = 12;
        double offset = 0;
        bool hovered = false;

        var clipGeom = new RectangleGeometry();
        var viewport = new Grid { Height = 160, Clip = clipGeom };
        var stripCanvas = new Canvas { Height = 160 };
        var row = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = cardGap,
            TranslationTransition = new Vector3Transition
            {
                Duration = TimeSpan.FromMilliseconds(340),
                Components = Vector3TransitionComponents.X,
            },
        };
        Canvas.SetTop(row, 8);
        stripCanvas.Children.Add(row);
        viewport.Children.Add(stripCanvas);

        foreach (var wp in items)
        {
            row.Children.Add(BuildContinueWatchingCardElement(wp, cardW, 144));
        }

        var leftBtn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Stretch,
            Width = 46,
            Margin = new Thickness(0, 8, 0, 8),
            CornerRadius = new CornerRadius(8, 0, 0, 8),
            Background = new SolidColorBrush(Color.FromArgb(200, 16, 16, 18)),
            BorderThickness = new Thickness(0),
            Foreground = new SolidColorBrush(Colors.White),
            Opacity = 0,
            IsHitTestVisible = false,
            Content = new FontIcon { Glyph = "\uE76B", FontSize = 22 },
        };
        var rightBtn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Stretch,
            Width = 46,
            Margin = new Thickness(0, 8, 0, 8),
            CornerRadius = new CornerRadius(0, 8, 8, 0),
            Background = new SolidColorBrush(Color.FromArgb(200, 16, 16, 18)),
            BorderThickness = new Thickness(0),
            Foreground = new SolidColorBrush(Colors.White),
            Opacity = 0,
            IsHitTestVisible = false,
            Content = new FontIcon { Glyph = "\uE76C", FontSize = 22 },
        };
        viewport.Children.Add(leftBtn);
        viewport.Children.Add(rightBtn);

        double totalW = items.Count <= 0 ? 0 : (items.Count * cardW) + ((items.Count - 1) * cardGap);
        void SyncCwArrows()
        {
            double maxOff = Math.Max(0, totalW - viewport.ActualWidth);
            bool canLeft = offset > 4;
            bool canRight = maxOff > 4 && offset < maxOff - 4;
            leftBtn.Opacity = canLeft ? (hovered ? 1.0 : 0.72) : 0.0;
            leftBtn.IsHitTestVisible = canLeft;
            rightBtn.Opacity = canRight ? (hovered ? 1.0 : 0.78) : 0.0;
            rightBtn.IsHitTestVisible = canRight;
        }

        viewport.SizeChanged += (_, e) =>
        {
            clipGeom.Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height);
            double maxOff = Math.Max(0, totalW - e.NewSize.Width);
            if (offset > maxOff)
            {
                offset = maxOff;
                row.Translation = new Vector3((float)-offset, 0, 0);
            }
            SyncCwArrows();
        };
        viewport.PointerEntered += (_, _) => { hovered = true; SyncCwArrows(); };
        viewport.PointerExited += (_, _) => { hovered = false; SyncCwArrows(); };

        leftBtn.Click += (_, _) =>
        {
            double step = Math.Max(cardW + cardGap, Math.Floor(viewport.ActualWidth / (cardW + cardGap)) * (cardW + cardGap));
            offset = Math.Max(0, offset - step);
            row.Translation = new Vector3((float)-offset, 0, 0);
            SyncCwArrows();
        };
        rightBtn.Click += (_, _) =>
        {
            double maxOff = Math.Max(0, totalW - viewport.ActualWidth);
            double step = Math.Max(cardW + cardGap, Math.Floor(viewport.ActualWidth / (cardW + cardGap)) * (cardW + cardGap));
            offset = Math.Min(maxOff, offset + step);
            row.Translation = new Vector3((float)-offset, 0, 0);
            SyncCwArrows();
        };

        section.Children.Add(viewport);
        return section;
    }

    private static MovieCard WatchProgressToMovieCard(WatchProgressRecord wp)
    {
        string lookupSlug = string.IsNullOrWhiteSpace(wp.SubTitle)
            ? wp.MovieSlug
            : $"{wp.MovieSlug}||{wp.SubTitle}";
        return new MovieCard
        {
            Id = wp.MovieSlug,
            Slug = lookupSlug,
            Title = wp.MovieTitle,
            SubTitle = wp.SubTitle,
            MovieType = wp.EpisodeName.Contains("Tập", StringComparison.OrdinalIgnoreCase) ? "series" : "movie",
            Quality = "FHD",
            Lang = wp.ServerName,
            EpisodeCurrent = wp.EpisodeName,
            PosterUrl = wp.PosterUrl,
            BackdropUrl = !string.IsNullOrWhiteSpace(wp.BackdropUrl) ? wp.BackdropUrl : wp.PosterUrl,
        };
    }

    private Border BuildContinueWatchingCardElement(WatchProgressRecord wp, double cardW, double cardH)
    {
        var cardBorder = new Border
        {
            Width = cardW,
            Height = cardH,
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Color.FromArgb(255, 28, 28, 35)),
            BorderBrush = CwNormalBorder,
            BorderThickness = new Thickness(1),
            CenterPoint = new Vector3((float)(cardW / 2.0), (float)(cardH / 2.0), 0f),
            ScaleTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(180) },
        };

        var tileGrid = new Grid();
        var img = new Image { Stretch = Stretch.UniformToFill };
        SetDecodedImage(img, !string.IsNullOrWhiteSpace(wp.BackdropUrl) ? wp.BackdropUrl : wp.PosterUrl, 340);
        tileGrid.Children.Add(img);

        var scrim = new Border
        {
            IsHitTestVisible = false,
            Background = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1),
                GradientStops =
                {
                    new GradientStop { Color = Color.FromArgb(0, 0, 0, 0), Offset = 0.0 },
                    new GradientStop { Color = Color.FromArgb(180, 0, 0, 0), Offset = 0.72 },
                    new GradientStop { Color = Color.FromArgb(242, 0, 0, 0), Offset = 1.0 },
                },
            },
        };
        tileGrid.Children.Add(scrim);

        if (wp.IsOffline)
        {
            tileGrid.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(225, 20, 83, 45)),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 2, 6, 2),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(8),
                IsHitTestVisible = false,
                Child = new TextBlock
                {
                    Text = "OFFLINE",
                    FontSize = 9.5,
                    FontWeight = FontWeights.ExtraBold,
                    Foreground = new SolidColorBrush(Color.FromArgb(255, 134, 239, 172)),
                },
            });
        }

        var textStack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(10, 0, 10, 10),
            Spacing = 1,
            IsHitTestVisible = false,
        };
        textStack.Children.Add(new TextBlock
        {
            Text = wp.MovieTitle.ToUpperInvariant(),
            FontSize = 12.5,
            FontWeight = FontWeights.ExtraBold,
            Foreground = new SolidColorBrush(Colors.White),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
        });
        textStack.Children.Add(new TextBlock
        {
            Text = $"{wp.EpisodeName}  •  {(int)wp.ProgressPercent}%",
            FontSize = 10.5,
            Foreground = new SolidColorBrush(Color.FromArgb(255, 200, 200, 210)),
        });
        tileGrid.Children.Add(textStack);

        var progBg = new Grid
        {
            Height = 3.5,
            VerticalAlignment = VerticalAlignment.Bottom,
            Background = new SolidColorBrush(Color.FromArgb(140, 255, 255, 255)),
            IsHitTestVisible = false,
        };
        progBg.Children.Add(new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(255, 229, 9, 20)),
            HorizontalAlignment = HorizontalAlignment.Left,
            Width = Math.Clamp(wp.ProgressPercent, 4, 100) * (cardW / 100.0),
        });
        tileGrid.Children.Add(progBg);

        cardBorder.Child = tileGrid;

        var syntheticMovie = WatchProgressToMovieCard(wp);
        cardBorder.PointerEntered += (_, _) =>
        {
            cardBorder.Scale = new Vector3(1.04f, 1.04f, 1f);
            cardBorder.BorderBrush = CwHoverBorder;
            Canvas.SetZIndex(cardBorder, 10);
            AnyContinueWatchingCard_HoverEntered(wp, syntheticMovie, cardBorder);
        };
        cardBorder.PointerExited += (_, _) =>
        {
            cardBorder.Scale = Vector3.One;
            cardBorder.BorderBrush = CwNormalBorder;
            Canvas.SetZIndex(cardBorder, 0);
            AnyMovieCard_HoverExited(syntheticMovie);
        };
        cardBorder.Tapped += async (_, _) => await PlayFromContinueWatchingAsync(wp);
        return cardBorder;
    }

    private void RenderDownloadsList()
    {
        DownloadsListPanel.Children.Clear();

        if (_downloads.Count == 0)
        {
            DownloadsListPanel.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(255, 26, 26, 33)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(255, 44, 44, 54)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(28),
                Child = new StackPanel
                {
                    Spacing = 8,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = "Chưa có phim nào được tải về máy",
                            FontSize = 16,
                            FontWeight = FontWeights.Bold,
                            Foreground = new SolidColorBrush(Colors.White),
                        },
                        new TextBlock
                        {
                            Text = "Mở chi tiết bất kỳ bộ phim nào trên Trang chủ rồi bấm '⬇ Tải Offline'. Rust Core sẽ lọc bỏ quảng cáo và tải song song 12 luồng về ổ cứng để bạn xem mượt khi không có mạng!",
                            FontSize = 13,
                            Foreground = new SolidColorBrush(Color.FromArgb(255, 161, 161, 170)),
                            TextWrapping = TextWrapping.Wrap,
                        },
                    },
                },
            });
            return;
        }

        foreach (var dl in _downloads)
        {
            var card = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(255, 26, 26, 34)),
                BorderBrush = new SolidColorBrush(dl.Status == "completed"
                    ? Color.FromArgb(255, 34, 139, 76)
                    : Color.FromArgb(255, 48, 48, 60)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(14),
            };

            var grid = new Grid { ColumnSpacing = 16 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var posterBorder = new Border { Width = 90, Height = 122, CornerRadius = new CornerRadius(8), Background = new SolidColorBrush(Color.FromArgb(255, 18, 18, 22)) };
            var posterImg = new Image { Stretch = Stretch.UniformToFill };
            if (!string.IsNullOrWhiteSpace(dl.PosterLocalPath) && File.Exists(dl.PosterLocalPath))
            {
                posterImg.Source = new BitmapImage(new Uri(dl.PosterLocalPath)) { DecodePixelWidth = 180 };
            }
            else
            {
                SetDecodedImage(posterImg, dl.PosterUrl, 180);
            }
            posterBorder.Child = posterImg;
            Grid.SetColumn(posterBorder, 0);
            grid.Children.Add(posterBorder);

            var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 6 };
            mid.Children.Add(new TextBlock
            {
                Text = dl.MovieTitle,
                FontSize = 16,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Colors.White),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            mid.Children.Add(new TextBlock
            {
                Text = $"{dl.EpisodeName}  •  {dl.ServerName}",
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 200, 200, 210)),
            });
            mid.Children.Add(new ProgressBar
            {
                Minimum = 0,
                Maximum = 100,
                Value = dl.ProgressPercent,
                Foreground = new SolidColorBrush(dl.Status == "completed"
                    ? Color.FromArgb(255, 74, 222, 128)
                    : Color.FromArgb(255, 229, 9, 20)),
                Height = 6,
            });
            mid.Children.Add(new TextBlock
            {
                Text = dl.StatusText,
                FontSize = 12,
                Foreground = new SolidColorBrush(dl.Status == "completed"
                    ? Color.FromArgb(255, 134, 239, 172)
                    : Color.FromArgb(255, 161, 161, 170)),
            });
            Grid.SetColumn(mid, 1);
            grid.Children.Add(mid);

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };

            if (dl.Status == "completed")
            {
                double savedResume = GetSavedResumeSeconds(dl.MovieSlug, dl.EpisodeName);
                string playBtnLabel = savedResume >= 5
                    ? $"▶ Tiếp tục ({FormatResumeTime(savedResume)})"
                    : "▶ Xem Offline";
                var playOfflineBtn = new Button
                {
                    Content = playBtnLabel,
                    Background = new SolidColorBrush(Color.FromArgb(255, 22, 163, 74)),
                    Foreground = new SolidColorBrush(Colors.White),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(16, 9, 16, 9),
                    FontWeight = FontWeights.Bold,
                    FontSize = 13,
                };
                playOfflineBtn.Click += async (_, _) =>
                {
                    double resumeAt = GetSavedResumeSeconds(dl.MovieSlug, dl.EpisodeName);
                    var localUrl = RustCoreBridge.GetOfflinePlayUrl(dl.Id);
                    FloatingDownloadPill.Visibility = Visibility.Collapsed;
                    await VideoPlayerOverlay.PlayStreamAsync(
                        dl.MovieTitle, dl.SubTitle, dl.MovieSlug,
                        !string.IsNullOrEmpty(dl.PosterLocalPath) ? dl.PosterLocalPath : dl.PosterUrl,
                        dl.PosterUrl, dl.EpisodeName, dl.ServerName, localUrl,
                        isOffline: true, offlineDownloadId: dl.Id, resumeSeconds: resumeAt);
                };
                actions.Children.Add(playOfflineBtn);
            }
            else if (dl.Status == "downloading")
            {
                var pauseBtn = new Button
                {
                    Content = "Tạm dừng",
                    Background = new SolidColorBrush(Color.FromArgb(255, 55, 55, 68)),
                    Foreground = new SolidColorBrush(Colors.White),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(14, 8, 14, 8),
                    FontSize = 12,
                };
                pauseBtn.Click += async (_, _) =>
                {
                    await RustCoreBridge.PauseDownloadAsync(dl.Id);
                    await RefreshDownloadsAsync(renderIfVisible: true);
                    EnsureDownloadPollingIfActive();
                };
                actions.Children.Add(pauseBtn);
            }
            else
            {
                var resumeBtn = new Button
                {
                    Content = "Tiếp tục tải",
                    Background = new SolidColorBrush(Color.FromArgb(255, 229, 9, 20)),
                    Foreground = new SolidColorBrush(Colors.White),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(14, 8, 14, 8),
                    FontSize = 12,
                    FontWeight = FontWeights.SemiBold,
                };
                resumeBtn.Click += async (_, _) =>
                {
                    await RustCoreBridge.ResumeDownloadAsync(dl.Id);
                    await RefreshDownloadsAsync(renderIfVisible: true);
                    EnsureDownloadPollingIfActive();
                };
                actions.Children.Add(resumeBtn);
            }

            var delBtn = new Button
            {
                Content = "Xóa",
                Background = new SolidColorBrush(Color.FromArgb(255, 45, 25, 28)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(255, 127, 29, 29)),
                BorderThickness = new Thickness(1),
                Foreground = new SolidColorBrush(Color.FromArgb(255, 252, 165, 165)),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 8, 12, 8),
                FontSize = 12,
            };
            delBtn.Click += async (_, _) =>
            {
                await RustCoreBridge.DeleteDownloadAsync(dl.Id);
                await RefreshDownloadsAsync(renderIfVisible: true);
                EnsureDownloadPollingIfActive();
                ShowToast($"Đã xóa \"{dl.MovieTitle} - {dl.EpisodeName}\" khỏi ổ đĩa.");
            };
            actions.Children.Add(delBtn);

            Grid.SetColumn(actions, 2);
            grid.Children.Add(actions);

            card.Child = grid;
            DownloadsListPanel.Children.Add(card);
        }
    }

    private async void DetailOverlay_PlayRequested(MovieDetail detail, EpisodeServer server, EpisodeItem ep)
    {
        if (string.IsNullOrWhiteSpace(ep.M3u8Url))
        {
            ShowToast("Tập phim này chưa có luồng HLS trực tiếp (.m3u8).");
            return;
        }

        DetailOverlay.Close();
        FloatingDownloadPill.Visibility = Visibility.Collapsed;

        double resumeAt = GetSavedResumeSeconds(detail.Slug, ep.DisplayName);

        var offlineMatch = _downloads.FirstOrDefault(d =>
            d.Status == "completed" &&
            d.MovieSlug == detail.Slug &&
            d.EpisodeName == ep.DisplayName &&
            d.ServerName == server.ServerName);

        if (offlineMatch != null)
        {
            var localUrl = RustCoreBridge.GetOfflinePlayUrl(offlineMatch.Id);
            ShowToast(resumeAt >= 5
                ? $"Tiếp tục xem Offline từ {FormatResumeTime(resumeAt)}!"
                : "Đang phát trực tiếp bản Offline đã lưu trên máy!");
            await VideoPlayerOverlay.PlayStreamAsync(
                detail.Title, detail.SubTitle, detail.Slug, detail.PosterUrl, detail.BackdropUrl,
                ep.DisplayName, server.ServerName, localUrl,
                isOffline: true, offlineDownloadId: offlineMatch.Id, resumeSeconds: resumeAt);
            return;
        }

        var cleanOnlineUrl = RustCoreBridge.GetOnlinePlayUrl(ep.M3u8Url);
        await VideoPlayerOverlay.PlayStreamAsync(
            detail.Title, detail.SubTitle, detail.Slug, detail.PosterUrl, detail.BackdropUrl,
            ep.DisplayName, server.ServerName, cleanOnlineUrl,
            isOffline: false, resumeSeconds: resumeAt);
    }

    private async void DetailOverlay_DownloadRequested(StartDownloadRequest req)
    {
        var res = await RustCoreBridge.StartDownloadAsync(req);
        if (res.Ok)
        {
            ShowToast($"Đang tải Offline \"{req.MovieTitle} ({req.EpisodeName})\" bằng 12 luồng Rust!");
            await RefreshDownloadsAsync(renderIfVisible: _activeTab == "downloads");
            EnsureDownloadPollingIfActive();
        }
        else
        {
            ShowToast($"Lỗi tải phim: {res.Error}");
        }
    }

    private void VideoPlayerOverlay_FullscreenRequested(bool fullscreen)
    {
        if (_appWindow == null) return;
        _appWindow.SetPresenter(fullscreen
            ? AppWindowPresenterKind.FullScreen
            : AppWindowPresenterKind.Overlapped);
    }

    private void NavHomeBtn_Click(object sender, RoutedEventArgs e)
    {
        _activeTab = "home";
        UpdateNavHighlight();
        RenderCurrentTab();
    }

    private void NavSeriesBtn_Click(object sender, RoutedEventArgs e)
    {
        _activeTab = "series";
        UpdateNavHighlight();
        RenderCurrentTab();
    }

    private void NavMoviesBtn_Click(object sender, RoutedEventArgs e)
    {
        _activeTab = "movies";
        UpdateNavHighlight();
        RenderCurrentTab();
    }

    private void NavLatestBtn_Click(object sender, RoutedEventArgs e)
    {
        _activeTab = "latest";
        UpdateNavHighlight();
        RenderCurrentTab();
    }

    private async void NavMyListBtn_Click(object sender, RoutedEventArgs e)
    {
        _activeTab = "mylist";
        UpdateNavHighlight();
        RenderCurrentTab();
        await RefreshMyListAsync(rerenderIfVisible: true);
    }

    private void NavLanguagesBtn_Click(object sender, RoutedEventArgs e)
    {
        _activeTab = "languages";
        UpdateNavHighlight();
        RenderCurrentTab();
    }

    private async void NavDownloadsBtn_Click(object sender, RoutedEventArgs e)
    {
        _activeTab = "downloads";
        UpdateNavHighlight();
        SwitchMainView("downloads");
        await RefreshDownloadsAsync(renderIfVisible: true);
        EnsureDownloadPollingIfActive();
    }

    private async void SearchBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        var q = (args.QueryText ?? "").Trim();
        if (string.IsNullOrEmpty(q)) return;

        SwitchMainView("search");
        SearchScrollViewer.ChangeView(null, 0, null, disableAnimation: true);
        SearchHeadingText.Text = $"Đang tìm kiếm \"{q}\"...";
        SearchResultsRepeater.ItemsSource = null;

        var res = await RustCoreBridge.SearchMoviesAsync(q, 1);
        var items = res.Ok && res.Data != null ? res.Data : new List<MovieCard>();
        SearchHeadingText.Text = $"Kết quả tìm kiếm \"{q}\" ({items.Count} phim)";
        SearchResultsRepeater.ItemsSource = items;
    }

    private void SearchMovieCard_CardClicked(MovieCard movie)
    {
        OpenMovieDetailWithHandoff(movie, fromHover: false);
    }

    private void ClearSearchBtn_Click(object sender, RoutedEventArgs e)
    {
        SearchBox.Text = "";
        RenderCurrentTab();
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        GlobalLoadingOverlay.Visibility = Visibility.Visible;
        await InitializeAndLoadAsync(forceFreshNetwork: true);
    }

    private void HeroPlayButton_Click(object sender, RoutedEventArgs e)
    {
        if (_heroDetail != null && _heroDetail.Servers.Count > 0)
        {
            var srv = _heroDetail.Servers[0];
            var ep = srv.Items.FirstOrDefault();
            if (ep != null && !string.IsNullOrWhiteSpace(ep.M3u8Url))
            {
                PauseHeroPreview();
                DetailOverlay_PlayRequested(_heroDetail, srv, ep);
                return;
            }
        }
        if (_heroMovie != null) DetailOverlay.ShowMovie(_heroMovie, _downloads, _watchProgress);
    }

    private void HeroDetailButton_Click(object sender, RoutedEventArgs e)
    {
        if (_heroMovie == null) return;
        PreviewHandoffState? handoff = null;
        if (_heroDetail != null || !string.IsNullOrWhiteSpace(_heroPlayUrl))
        {
            bool playing = _heroPlayer != null && _heroStreamLoaded && !_heroInCooldown && HeroVideoHost.Opacity > 0.2;
            var pos = playing ? _heroPlayer!.PlaybackSession.Position : TimeSpan.Zero;
            handoff = new PreviewHandoffState
            {
                MovieSlug = _heroMovie.Slug,
                Detail = _heroDetail,
                PlaybackUrl = _heroPlayUrl,
                Position = pos,
                IsMuted = AppPreferences.IsTrailerMuted,
                HasVideoPlaying = playing && pos.TotalSeconds > 1.0,
            };
        }
        DetailOverlay.ShowMovie(_heroMovie, _downloads, _watchProgress, handoff);
    }

    private void OpenMovieDetailWithHandoff(MovieCard movie, bool fromHover)
    {
        PreviewHandoffState? handoff = null;
        if (fromHover && _activeHoverMovie != null &&
            string.Equals(_activeHoverMovie.Slug, movie.Slug, StringComparison.OrdinalIgnoreCase))
        {
            bool playing = _hoverPlayer != null && HoverVideoHost.Opacity > 0.15 &&
                           !string.IsNullOrWhiteSpace(_activeHoverPlayUrl);
            var pos = playing ? _hoverPlayer!.PlaybackSession.Position : TimeSpan.Zero;
            handoff = new PreviewHandoffState
            {
                MovieSlug = movie.Slug,
                Detail = _activeHoverDetail ?? (_detailPreviewCache.TryGetValue(movie.Slug, out var cd) ? cd : null),
                PlaybackUrl = _activeHoverPlayUrl,
                Position = pos,
                IsMuted = AppPreferences.IsTrailerMuted,
                HasVideoPlaying = playing && pos.TotalSeconds > 1.0,
            };
        }
        else if (_detailPreviewCache.TryGetValue(movie.Slug, out var cachedDetail))
        {
            handoff = new PreviewHandoffState
            {
                MovieSlug = movie.Slug,
                Detail = cachedDetail,
                IsMuted = AppPreferences.IsTrailerMuted,
                HasVideoPlaying = false,
            };
        }

        HideCardHoverPopup(immediate: true);
        DetailOverlay.ShowMovie(movie, _downloads, _watchProgress, handoff);
    }

    // ================= RESPONSIVE HERO SIZING & NATIVE GPU HERO LIVE PREVIEW =================

    private void MainContentHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        _pendingHostSize = e.NewSize;
        // Debounce maximize/restore/drag so DXGI video surface NEVER thrashes or drops frames mid-resize!
        _heroResizeTimer.Stop();
        _heroResizeTimer.Start();
    }

    private void ApplyHeroResizeAndRecoverVideoSurface()
    {
        if (_pendingHostSize.Width < 200 || _pendingHostSize.Height < 200) return;

        double availW = Math.Max(640.0, _pendingHostSize.Width - 72.0);
        double ideal16x9 = availW * 9.0 / 16.0;
        double viewportCap = Math.Max(560.0, _pendingHostSize.Height * 0.84);
        double targetH = Math.Clamp(Math.Min(ideal16x9, viewportCap), 520.0, 920.0);
        if (Math.Abs(HeroContainer.Height - targetH) > 4)
        {
            HeroContainer.Height = targetH;
        }

        // Rock-solid WinUI 3 DXGI video surface recovery after rapid maximize/restore:
        // Re-binds the composition visual cleanly (< 2ms, zero rebuffer) so video NEVER vanishes while audio keeps playing!
        if (_heroPlayer != null && _heroStreamLoaded && !_heroInCooldown && IsHeroPreviewEligible())
        {
            HeroVideoHost.Visibility = Visibility.Visible;
            HeroVideoHost.Opacity = 1.0;
            HeroVideoPlayer.SetMediaPlayer(null);
            HeroVideoPlayer.SetMediaPlayer(_heroPlayer);
            if (_heroPlayer.PlaybackSession.PlaybackState != MediaPlaybackState.Playing)
            {
                _heroPlayer.Play();
            }
        }
    }

    private void HomeScrollViewer_ViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
    {
        HideCardHoverPopup(immediate: true);
        if (HomeScrollViewer.VerticalOffset > 300)
        {
            PauseHeroPreview();
        }
        else
        {
            ResumeHeroPreviewIfEligible();
        }
    }

    private void SearchScrollViewer_ViewChanged(object sender, ScrollViewerViewChangedEventArgs e)
    {
        HideCardHoverPopup(immediate: true);
    }

    private void EnsureHeroPlayer()
    {
        if (_heroPlayer != null) return;
        _heroPlayer = new MediaPlayer
        {
            AutoPlay = true,
            IsMuted = AppPreferences.IsTrailerMuted,
            IsLoopingEnabled = true,
            Volume = 0.0,
        };
        _heroPlayer.MediaOpened += (sender, _) =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_heroPlayer == null || !IsHeroPreviewEligible() || _heroInCooldown) return;
                HeroVideoHost.Visibility = Visibility.Visible;
                var dur = sender.PlaybackSession.NaturalDuration.TotalSeconds;
                if (_heroNeedsRandomJump && dur > 180 && sender.PlaybackSession.CanSeek)
                {
                    // Pick a random 2-minute window between 12% and 45% (skipping studio intro logos!)
                    double minStart = Math.Max(95.0, dur * 0.12);
                    double maxStart = Math.Max(minStart + 10.0, Math.Min(dur * 0.45, dur - 150.0));
                    double randomStart = minStart + _rng.NextDouble() * Math.Max(1.0, maxStart - minStart);
                    _heroNeedsRandomJump = false;
                    sender.PlaybackSession.Position = TimeSpan.FromSeconds(randomStart);
                    _heroPlayer.Play();
                }
                else
                {
                    _heroNeedsRandomJump = false;
                    RevealHeroVideoAndStartClipTimer();
                }
            });
        };
        _heroPlayer.PlaybackSession.SeekCompleted += (session, _) =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_heroPlayer == null || !IsHeroPreviewEligible() || _heroInCooldown) return;
                RevealHeroVideoAndStartClipTimer();
            });
        };
        _heroPlayer.PlaybackSession.PlaybackStateChanged += (session, _) =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_heroPlayer == null || _heroNeedsRandomJump || _heroInCooldown) return;
                if (session.PlaybackState == MediaPlaybackState.Playing && IsHeroPreviewEligible())
                {
                    if (HeroVideoHost.Opacity < 0.5)
                    {
                        RevealHeroVideoAndStartClipTimer();
                    }
                }
            });
        };
        HeroVideoPlayer.SetMediaPlayer(_heroPlayer);
    }

    private async Task FadeHeroVolumeAsync(double fromVol, double toVol, int durationMs, int previewSeqSnap)
    {
        int fadeSeq = ++_heroAudioFadeSeq;
        if (_heroPlayer == null) return;

        int steps = Math.Max(1, durationMs / 70);
        int delayMs = Math.Max(20, durationMs / steps);
        for (int i = 1; i <= steps; i++)
        {
            await Task.Delay(delayMs);
            if (fadeSeq != _heroAudioFadeSeq || previewSeqSnap != _heroPreviewSeq || _heroPlayer == null)
            {
                return;
            }
            double t = (double)i / steps;
            // Smoothstep curve for gentle cinema-style volume ramp
            double eased = t * t * (3.0 - 2.0 * t);
            _heroPlayer.Volume = Math.Clamp(fromVol + (toVol - fromVol) * eased, 0.0, 1.0);
        }
    }

    private void RevealHeroVideoAndStartClipTimer()
    {
        if (_heroPlayer == null || !IsHeroPreviewEligible() || _heroInCooldown) return;
        HeroVideoHost.Visibility = Visibility.Visible;
        _heroPlayer.Volume = 0.0;
        HeroVideoHost.Opacity = 1.0;
        _heroPlayer.Play();
        _ = FadeHeroVolumeAsync(0.0, HeroTargetVolume, 1500, _heroPreviewSeq);
        _heroCooldownTimer.Stop();
        _heroClipDurationTimer.Stop();
        _heroClipDurationTimer.Start(); // Play 2 minutes -> slow 2.2s fade to backdrop -> wait 15s -> replay!
    }

    private void TriggerNextRandomHeroClip()
    {
        if (_heroPlayer == null || !_heroStreamLoaded || !IsHeroPreviewEligible()) return;
        var session = _heroPlayer.PlaybackSession;
        var dur = session.NaturalDuration.TotalSeconds;
        HeroVideoHost.Visibility = Visibility.Visible;
        HeroVideoHost.Opacity = 0;
        if (dur > 180 && session.CanSeek)
        {
            double minStart = Math.Max(95.0, dur * 0.12);
            double maxStart = Math.Max(minStart + 10.0, Math.Min(dur * 0.45, dur - 150.0));
            double randomStart = minStart + _rng.NextDouble() * Math.Max(1.0, maxStart - minStart);
            session.Position = TimeSpan.FromSeconds(randomStart);
            _heroPlayer.Play();
        }
        else
        {
            RevealHeroVideoAndStartClipTimer();
        }
    }

    private bool IsHeroPreviewEligible() =>
        HomeScrollViewer.Visibility == Visibility.Visible &&
        !DetailOverlay.IsOpen &&
        !VideoPlayerOverlay.IsOpen &&
        LoginOverlay.Visibility != Visibility.Visible &&
        ChangePasswordOverlay.Visibility != Visibility.Visible &&
        !_isHoverPopupOpen &&
        CardHoverPopup.Visibility != Visibility.Visible &&
        HomeScrollViewer.VerticalOffset <= 300;

    private string? ResolvePreviewPlaybackUrl(string movieSlug, MovieDetail? detail)
    {
        // Prefer local offline downloaded M3U8 if available (0ms instant preview even with VPN/no internet!)
        var offlineHit = _downloads.FirstOrDefault(d =>
            d.Status == "completed" &&
            string.Equals(d.MovieSlug, movieSlug, StringComparison.OrdinalIgnoreCase));
        if (offlineHit != null)
        {
            var localUrl = RustCoreBridge.GetOfflinePlayUrl(offlineHit.Id);
            if (!string.IsNullOrWhiteSpace(localUrl)) return localUrl;
        }

        var m3u8 = detail?.Servers.FirstOrDefault()?.Items.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x.M3u8Url))?.M3u8Url;
        if (string.IsNullOrWhiteSpace(m3u8)) return null;
        return RustCoreBridge.GetOnlinePlayUrl(m3u8);
    }

    private async Task StartHeroLivePreviewAsync(MovieCard heroCard, int seq)
    {
        try
        {
            await Task.Delay(500);
            if (seq != _heroPreviewSeq || !IsHeroPreviewEligible()) return;

            var detail = await GetOrFetchPreviewDetailAsync(heroCard.Slug);
            if (seq != _heroPreviewSeq) return;
            _heroDetail = detail;

            // If Hero card didn't have a logo yet, upgrade it cleanly from fetched MovieDetail!
            if (detail != null && !string.IsNullOrWhiteSpace(detail.LogoUrl) && HeroLogoImg.Visibility != Visibility.Visible)
            {
                SetDecodedImage(HeroLogoImg, detail.LogoUrl, 460);
                HeroLogoImg.Visibility = Visibility.Visible;
                HeroTitleText.Visibility = Visibility.Collapsed;
            }

            var playUrl = ResolvePreviewPlaybackUrl(detail?.Slug ?? heroCard.Slug, detail);
            if (string.IsNullOrWhiteSpace(playUrl) || seq != _heroPreviewSeq) return;
            _heroPlayUrl = playUrl;

            var uri = new Uri(playUrl);
            var amsRes = await AdaptiveMediaSource.CreateFromUriAsync(uri);
            if (seq != _heroPreviewSeq || !IsHeroPreviewEligible()) return;

            EnsureHeroPlayer();
            HeroVideoHost.Visibility = Visibility.Visible;
            HeroVideoHost.Opacity = 0;
            _heroNeedsRandomJump = true;
            _heroInCooldown = false;
            _heroClipDurationTimer.Stop();
            _heroCooldownTimer.Stop();
            _heroPlayer!.IsMuted = AppPreferences.IsTrailerMuted;
            _heroPlayer.Volume = 0.0;
            if (amsRes.Status == AdaptiveMediaSourceCreationStatus.Success && amsRes.MediaSource != null)
            {
                amsRes.MediaSource.InboundBitsPerSecondWindow = TimeSpan.FromSeconds(2);
                _heroPlayer.Source = MediaSource.CreateFromAdaptiveMediaSource(amsRes.MediaSource);
            }
            else
            {
                _heroPlayer.Source = MediaSource.CreateFromUri(uri);
            }
            _heroStreamLoaded = true;
            _heroPlayer.Play();
        }
        catch { }
    }

    private void PauseHeroPreview()
    {
        _heroAudioFadeSeq++;
        _heroClipDurationTimer.Stop();
        _heroCooldownTimer.Stop();
        if (_heroPlayer != null && _heroStreamLoaded)
        {
            _heroPlayer.Pause();
        }
    }

    private void ResumeHeroPreviewIfEligible()
    {
        if (_heroPlayer != null && _heroStreamLoaded && IsHeroPreviewEligible() && !_heroInCooldown)
        {
            HeroVideoHost.Visibility = Visibility.Visible;
            _heroPlayer.IsMuted = AppPreferences.IsTrailerMuted;
            _heroPlayer.Volume = 0.0;
            _heroPlayer.Play();
            HeroVideoHost.Opacity = 1.0;
            _ = FadeHeroVolumeAsync(0.0, HeroTargetVolume, 900, _heroPreviewSeq);
            if (!_heroClipDurationTimer.IsEnabled) _heroClipDurationTimer.Start();
        }
    }

    private void StopHeroPreview()
    {
        _heroPreviewSeq++;
        _heroAudioFadeSeq++;
        _heroStreamLoaded = false;
        _heroNeedsRandomJump = false;
        _heroInCooldown = false;
        _heroPlayUrl = null;
        _heroClipDurationTimer.Stop();
        _heroCooldownTimer.Stop();
        HeroVideoHost.Opacity = 0;
        HeroVideoHost.Visibility = Visibility.Collapsed;
        if (_heroPlayer != null)
        {
            _heroPlayer.Pause();
            _heroPlayer.Source = null;
        }
    }

    private void OnGlobalTrailerMutedChanged(bool muted)
    {
        DispatcherQueue.TryEnqueue(() => SyncMuteIconsAndPlayers(muted));
    }

    private void SyncMuteIconsAndPlayers(bool muted)
    {
        string glyph = AppPreferences.MuteIconGlyph;
        HeroMuteIcon.Glyph = glyph;
        HoverMuteIcon.Glyph = glyph;

        if (_heroPlayer != null)
        {
            _heroPlayer.IsMuted = muted;
            if (!muted && !_heroInCooldown && _heroStreamLoaded && _heroPlayer.Volume < 0.05)
            {
                _ = FadeHeroVolumeAsync(_heroPlayer.Volume, HeroTargetVolume, 500, _heroPreviewSeq);
            }
        }
        if (_hoverPlayer != null)
        {
            _hoverPlayer.IsMuted = muted;
            if (!muted && _isHoverPopupOpen && _hoverPlayer.Volume < 0.05)
            {
                _ = FadeHoverVolumeAsync(_hoverPlayer.Volume, HeroTargetVolume, 450, _hoverPreviewSeq);
            }
        }
    }

    private void HeroMuteBtn_Click(object sender, RoutedEventArgs e)
    {
        AppPreferences.ToggleTrailerMuted();
    }

    // ================= NETFLIX FLOATING CARD HOVER PREVIEW POPOUT (120fps GPU Glide + 0.5s Smooth Trailer!) =================

    private void AnyContinueWatchingCard_HoverEntered(WatchProgressRecord wp, MovieCard movie, FrameworkElement anchor)
    {
        if (DetailOverlay.IsOpen || VideoPlayerOverlay.IsOpen) return;
        _cardHoverCloseTimer.Stop();
        _hoverHideSeq++;

        if (_isHoverPopupOpen && _activeHoverMovie != null &&
            string.Equals(_activeHoverMovie.Slug, movie.Slug, StringComparison.OrdinalIgnoreCase) &&
            _activeHoverCw != null)
        {
            return;
        }

        _pendingHoverMovie = movie;
        _pendingHoverAnchor = anchor;
        _pendingHoverCw = wp;

        _ = GetOrFetchPreviewDetailAsync(movie.Slug);

        _cardHoverDwellTimer.Stop();
        _cardHoverDwellTimer.Interval = TimeSpan.FromMilliseconds(_isHoverPopupOpen ? 180 : 420);
        _cardHoverDwellTimer.Start();
    }

    private void AnyMovieCard_HoverEntered(MovieCard movie, FrameworkElement anchor)
    {
        if (DetailOverlay.IsOpen || VideoPlayerOverlay.IsOpen) return;
        _cardHoverCloseTimer.Stop();
        _hoverHideSeq++; // Cancel any pending collapse fade

        // Already displaying this exact card? Keep it alive!
        if (_isHoverPopupOpen && _activeHoverMovie != null &&
            string.Equals(_activeHoverMovie.Slug, movie.Slug, StringComparison.OrdinalIgnoreCase) &&
            _activeHoverCw == null)
        {
            return;
        }

        _pendingHoverMovie = movie;
        _pendingHoverAnchor = anchor;
        _pendingHoverCw = null;

        // Instant 0ms background detail prefetch -> trailer is ALREADY warm by the time popup opens at ~420ms!
        _ = GetOrFetchPreviewDetailAsync(movie.Slug);

        // Faster 180ms glide when moving card-to-card; 420ms dwell from idle so casual mouse passes don't trigger popups
        _cardHoverDwellTimer.Stop();
        _cardHoverDwellTimer.Interval = TimeSpan.FromMilliseconds(_isHoverPopupOpen ? 180 : 420);
        _cardHoverDwellTimer.Start();
    }

    private void AnyMovieCard_HoverExited(MovieCard movie)
    {
        if (_pendingHoverMovie?.Slug == movie.Slug)
        {
            _cardHoverDwellTimer.Stop();
            _pendingHoverMovie = null;
            _pendingHoverAnchor = null;
            _pendingHoverCw = null;
        }
        if (_isHoverPopupOpen && !_isPointerInHoverPopup)
        {
            _cardHoverCloseTimer.Stop();
            _cardHoverCloseTimer.Start();
        }
    }

    private async Task FadeHoverVolumeAsync(double fromVol, double toVol, int durationMs, int previewSeqSnap)
    {
        int fadeSeq = ++_hoverAudioFadeSeq;
        if (_hoverPlayer == null) return;
        int steps = Math.Max(1, durationMs / 65);
        int delayMs = Math.Max(20, durationMs / steps);
        for (int i = 1; i <= steps; i++)
        {
            await Task.Delay(delayMs);
            if (fadeSeq != _hoverAudioFadeSeq || previewSeqSnap != _hoverPreviewSeq || _hoverPlayer == null) return;
            double t = (double)i / steps;
            double eased = t * t * (3.0 - 2.0 * t);
            _hoverPlayer.Volume = Math.Clamp(fromVol + (toVol - fromVol) * eased, 0.0, 1.0);
        }
    }

    private void RevealHoverVideoSmoothly()
    {
        if (_hoverPlayer == null || !_isHoverPopupOpen) return;
        HoverVideoHost.Visibility = Visibility.Visible;
        _hoverPlayer.Volume = 0.0;
        HoverVideoHost.Opacity = 1.0; // Silky 0.95s visual crossfade from crisp poster into video!
        _hoverPlayer.Play();
        _ = FadeHoverVolumeAsync(0.0, HeroTargetVolume, 900, _hoverPreviewSeq);
        _hoverClipDurationTimer.Stop();
        _hoverClipDurationTimer.Start();
    }

    private void EnsureHoverPlayer()
    {
        if (_hoverPlayer != null) return;
        _hoverPlayer = new MediaPlayer
        {
            AutoPlay = true,
            IsMuted = AppPreferences.IsTrailerMuted,
            IsLoopingEnabled = true,
            Volume = 0.0,
        };
        _hoverPlayer.MediaOpened += (sender, _) =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_hoverPlayer == null || !_isHoverPopupOpen) return;
                HoverVideoHost.Visibility = Visibility.Visible;
                var dur = sender.PlaybackSession.NaturalDuration.TotalSeconds;
                if (_hoverNeedsRandomJump && dur > 150 && sender.PlaybackSession.CanSeek)
                {
                    double minStart = Math.Max(70.0, dur * 0.12);
                    double maxStart = Math.Max(minStart + 10.0, Math.Min(dur * 0.38, dur - 120.0));
                    double randomStart = minStart + _rng.NextDouble() * Math.Max(1.0, maxStart - minStart);
                    _hoverNeedsRandomJump = false;
                    sender.PlaybackSession.Position = TimeSpan.FromSeconds(randomStart);
                    _hoverPlayer.Play();
                }
                else
                {
                    _hoverNeedsRandomJump = false;
                    RevealHoverVideoSmoothly();
                }
            });
        };
        _hoverPlayer.PlaybackSession.SeekCompleted += (_, _) =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_hoverPlayer == null || !_isHoverPopupOpen) return;
                RevealHoverVideoSmoothly();
            });
        };
        _hoverPlayer.PlaybackSession.PlaybackStateChanged += (session, _) =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_hoverPlayer == null || !_isHoverPopupOpen || _hoverNeedsRandomJump) return;
                if (session.PlaybackState == MediaPlaybackState.Playing && HoverVideoHost.Opacity < 0.5)
                {
                    RevealHoverVideoSmoothly();
                }
            });
        };
        HoverCardVideoPlayer.SetMediaPlayer(_hoverPlayer);
    }

    private void ShowCardHoverPopup(MovieCard movie, FrameworkElement anchor, WatchProgressRecord? cwRecord = null)
    {
        double canvasW = HoverOverlayCanvas.ActualWidth;
        double canvasH = HoverOverlayCanvas.ActualHeight;
        if (canvasW < 400 || canvasH < 300) return;

        Point anchorPos;
        try
        {
            anchorPos = anchor.TransformToVisual(HoverOverlayCanvas).TransformPoint(new Point(0, 0));
        }
        catch
        {
            return;
        }

        const double popW = 338.0;
        double popH = cwRecord != null ? 336.0 : 310.0;
        double centerX = anchorPos.X + (anchor.ActualWidth / 2.0);
        double centerY = anchorPos.Y + (anchor.ActualHeight / 2.0);

        double left = Math.Clamp(centerX - popW / 2.0, 18, Math.Max(18, canvasW - popW - 18));
        double top = Math.Clamp(centerY - popH / 2.0, 72, Math.Max(72, canvasH - popH - 18));

        bool wasAlreadyOpen = _isHoverPopupOpen && CardHoverPopup.Visibility == Visibility.Visible;
        _hoverHideSeq++;
        _hoverAudioFadeSeq++;
        _hoverClipDurationTimer.Stop();
        _isHoverPopupOpen = true;
        _activeHoverMovie = movie;
        _activeHoverCw = cwRecord;
        _activeHoverDetail = _detailPreviewCache.TryGetValue(movie.Slug, out var cached) ? cached : null;
        _activeHoverPlayUrl = null;
        PauseHeroPreview();

        // Pause old hover video cleanly WITHOUT synchronous Source = null teardown stall!
        _hoverPlayer?.Pause();
        HoverVideoHost.Opacity = 0;
        HoverVideoHost.Visibility = Visibility.Collapsed;

        // Populate instant metadata & artwork (0ms)
        SetDecodedImage(HoverCardBackdropImg, movie.ImageUrl, 480);

        var logoUrl = !string.IsNullOrWhiteSpace(movie.LogoUrl) ? movie.LogoUrl : _activeHoverDetail?.LogoUrl;
        if (!string.IsNullOrWhiteSpace(logoUrl))
        {
            SetDecodedImage(HoverCardLogoImg, logoUrl, 240);
            HoverCardLogoImg.Visibility = Visibility.Visible;
        }
        else
        {
            HoverCardLogoImg.Source = null;
            HoverCardLogoImg.Visibility = Visibility.Collapsed;
        }

        // Update My List (+ / ✓) & Continue Watching Remove (✕) + Progress Strip (Exact Web Parity!)
        string cleanSlug = cwRecord?.MovieSlug ?? movie.Slug;
        bool saved = IsInMyList(cleanSlug);
        HoverMyListIcon.Glyph = saved ? "\uE73E" : "\uE710";
        ToolTipService.SetToolTip(HoverMyListBtn, saved ? "Xóa khỏi Danh sách của tôi" : "Thêm vào Danh sách của tôi");

        if (cwRecord != null)
        {
            HoverRemoveCwBtn.Visibility = Visibility.Visible;
            HoverCwProgressPanel.Visibility = Visibility.Visible;
            HoverCardMetaRow.Visibility = Visibility.Collapsed;
            HoverCwEpisodeText.Text = string.IsNullOrWhiteSpace(cwRecord.EpisodeName) ? "Full" : cwRecord.EpisodeName;
            if (cwRecord.DurationSec > 60)
            {
                int curMin = Math.Max(1, (int)Math.Round(cwRecord.CurrentTimeSec / 60.0));
                int totMin = Math.Max(curMin, (int)Math.Round(cwRecord.DurationSec / 60.0));
                HoverCwTimeText.Text = $"{curMin}/{totMin}ph";
            }
            else
            {
                HoverCwTimeText.Text = $"{(int)Math.Round(cwRecord.ProgressPercent)}%";
            }
            HoverCwProgressBar.Value = Math.Clamp(cwRecord.ProgressPercent, 3, 100);
        }
        else
        {
            HoverRemoveCwBtn.Visibility = Visibility.Collapsed;
            HoverCwProgressPanel.Visibility = Visibility.Collapsed;
            HoverCardMetaRow.Visibility = Visibility.Visible;
        }

        HoverCardTitleText.Text = movie.Title;
        var matchPct = movie.Rating > 0 ? Math.Min(99, Math.Max(75, (int)Math.Round(movie.Rating * 10 + 4))) : 95;
        HoverCardMatchText.Text = $"{matchPct}% Phù hợp";
        HoverCardQualityText.Text = string.IsNullOrWhiteSpace(movie.Quality) ? "HD" : movie.Quality;
        HoverCardMetaText.Text = $"{(movie.Year > 0 ? movie.Year.ToString() : "Mới")} • {movie.EpisodeCurrent}";
        HoverCardGenresText.Text = movie.Genres.Count > 0
            ? string.Join(" • ", movie.Genres.Take(3))
            : (_activeHoverDetail?.Genres.Count > 0 ? string.Join(" • ", _activeHoverDetail.Genres.Take(3)) : movie.SubTitle);
        HoverMuteIcon.Glyph = AppPreferences.MuteIconGlyph;

        var targetPos = new Vector3((float)left, (float)top, 0f);
        CardHoverPopup.CenterPoint = new Vector3((float)(popW / 2.0), (float)(popH / 2.0), 0f);

        if (wasAlreadyOpen)
        {
            // Smooth 120fps GPU glide directly from previous card to new card (zero blink / zero jolt!)
            CardHoverPopup.TranslationTransition = _hoverGlideTransition;
            CardHoverPopup.Translation = targetPos;
            CardHoverPopup.Opacity = 1.0;
            CardHoverPopup.Scale = Vector3.One;
        }
        else
        {
            // Snap invisibly to card position first, then smoothly pop-scale + fade in on next frame!
            CardHoverPopup.TranslationTransition = null;
            CardHoverPopup.Translation = targetPos;
            CardHoverPopup.Scale = new Vector3(0.90f, 0.90f, 1f);
            CardHoverPopup.Opacity = 0;
            CardHoverPopup.Visibility = Visibility.Visible;

            int openSeq = _hoverHideSeq;
            DispatcherQueue.TryEnqueue(() =>
            {
                if (openSeq != _hoverHideSeq || !_isHoverPopupOpen) return;
                CardHoverPopup.TranslationTransition = _hoverGlideTransition;
                CardHoverPopup.Opacity = 1.0;
                CardHoverPopup.Scale = Vector3.One;
            });
        }

        // Kick off live native GPU preview playback right away (detail was already prefetched on PointerEntered!)
        int seq = ++_hoverPreviewSeq;
        _ = StartHoverCardLivePreviewAsync(movie, seq);
    }

    private async Task StartHoverCardLivePreviewAsync(MovieCard movie, int seq)
    {
        try
        {
            var detail = _activeHoverDetail ?? await GetOrFetchPreviewDetailAsync(movie.Slug);
            if (seq != _hoverPreviewSeq || !_isHoverPopupOpen) return;
            _activeHoverDetail = detail;

            if (detail != null)
            {
                if (!string.IsNullOrWhiteSpace(detail.LogoUrl) && HoverCardLogoImg.Visibility != Visibility.Visible)
                {
                    SetDecodedImage(HoverCardLogoImg, detail.LogoUrl, 240);
                    HoverCardLogoImg.Visibility = Visibility.Visible;
                }
                if (detail.Genres.Count > 0 && string.IsNullOrWhiteSpace(HoverCardGenresText.Text))
                {
                    HoverCardGenresText.Text = string.Join(" • ", detail.Genres.Take(3));
                }
            }

            var playUrl = ResolvePreviewPlaybackUrl(detail?.Slug ?? movie.Slug, detail);
            if (string.IsNullOrWhiteSpace(playUrl) || seq != _hoverPreviewSeq) return;
            _activeHoverPlayUrl = playUrl;

            var uri = new Uri(playUrl);
            var amsRes = await AdaptiveMediaSource.CreateFromUriAsync(uri);
            if (seq != _hoverPreviewSeq || !_isHoverPopupOpen) return;

            EnsureHoverPlayer();
            HoverVideoHost.Visibility = Visibility.Visible;
            HoverVideoHost.Opacity = 0;
            _hoverNeedsRandomJump = true;
            _hoverClipDurationTimer.Stop();
            _hoverPlayer!.IsMuted = AppPreferences.IsTrailerMuted;
            _hoverPlayer.Volume = 0.0;
            if (amsRes.Status == AdaptiveMediaSourceCreationStatus.Success && amsRes.MediaSource != null)
            {
                amsRes.MediaSource.InboundBitsPerSecondWindow = TimeSpan.FromSeconds(2);
                _hoverPlayer.Source = MediaSource.CreateFromAdaptiveMediaSource(amsRes.MediaSource);
            }
            else
            {
                _hoverPlayer.Source = MediaSource.CreateFromUri(uri);
            }
            _hoverPlayer.Play();
        }
        catch { }
    }

    private async void HideCardHoverPopup(bool immediate = false)
    {
        _cardHoverDwellTimer.Stop();
        _cardHoverCloseTimer.Stop();
        _hoverClipDurationTimer.Stop();
        _hoverNeedsRandomJump = false;
        _pendingHoverMovie = null;
        _pendingHoverAnchor = null;
        _pendingHoverCw = null;
        _isPointerInHoverPopup = false;
        _isHoverPopupOpen = false;
        _hoverPreviewSeq++;
        _hoverAudioFadeSeq++;
        int hideSeq = ++_hoverHideSeq;

        HoverVideoHost.Opacity = 0;
        HoverVideoHost.Visibility = Visibility.Collapsed;
        _hoverPlayer?.Pause(); // Pause only (no synchronous Source = null UI stall!)
        _activeHoverMovie = null;
        _activeHoverCw = null;
        _activeHoverDetail = null;
        _activeHoverPlayUrl = null;

        if (CardHoverPopup.Visibility == Visibility.Visible)
        {
            if (immediate)
            {
                CardHoverPopup.Opacity = 0;
                CardHoverPopup.Visibility = Visibility.Collapsed;
            }
            else
            {
                // Genuine smooth fade + scale-down exit transition!
                CardHoverPopup.Opacity = 0;
                CardHoverPopup.Scale = new Vector3(0.92f, 0.92f, 1f);
                await Task.Delay(210);
                if (hideSeq != _hoverHideSeq || _isHoverPopupOpen) return;
                CardHoverPopup.Visibility = Visibility.Collapsed;
            }
        }
        ResumeHeroPreviewIfEligible();
    }

    private void CardHoverPopup_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _isPointerInHoverPopup = true;
        _cardHoverCloseTimer.Stop();
    }

    private void CardHoverPopup_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        _isPointerInHoverPopup = false;
        _cardHoverCloseTimer.Stop();
        _cardHoverCloseTimer.Start();
    }

    private void CardHoverPopup_Tapped(object sender, TappedRoutedEventArgs e)
    {
        // Ignore taps bubbling from buttons inside CardHoverPopup
        if (e.OriginalSource is DependencyObject src)
        {
            var cur = src;
            while (cur != null && !ReferenceEquals(cur, CardHoverPopup))
            {
                if (cur is Button) return;
                cur = VisualTreeHelper.GetParent(cur);
            }
        }
        var movie = _activeHoverMovie;
        if (movie != null)
        {
            OpenMovieDetailWithHandoff(movie, fromHover: true);
        }
    }

    private void HoverMuteBtn_Click(object sender, RoutedEventArgs e)
    {
        AppPreferences.ToggleTrailerMuted();
    }

    private async void HoverPlayBtn_Click(object sender, RoutedEventArgs e)
    {
        var cw = _activeHoverCw;
        var movie = _activeHoverMovie;
        var detail = _activeHoverDetail;
        HideCardHoverPopup(immediate: true);

        if (cw != null)
        {
            await PlayFromContinueWatchingAsync(cw);
            return;
        }
        if (movie == null) return;

        if (detail == null) detail = await GetOrFetchPreviewDetailAsync(movie.Slug);
        var srv = detail?.Servers.FirstOrDefault();
        var ep = srv?.Items.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x.M3u8Url));
        if (detail != null && srv != null && ep != null)
        {
            PauseHeroPreview();
            DetailOverlay_PlayRequested(detail, srv, ep);
        }
        else
        {
            DetailOverlay.ShowMovie(movie, _downloads, _watchProgress);
        }
    }

    private async void HoverMyListBtn_Click(object sender, RoutedEventArgs e)
    {
        var movie = _activeHoverMovie;
        if (movie == null) return;

        var cleanCard = new MovieCard
        {
            Id = _activeHoverCw?.MovieSlug ?? _activeHoverDetail?.Slug ?? movie.Slug,
            Slug = _activeHoverCw?.MovieSlug ?? _activeHoverDetail?.Slug ?? movie.Slug,
            Title = _activeHoverDetail?.Title ?? movie.Title,
            SubTitle = _activeHoverDetail?.SubTitle ?? movie.SubTitle,
            MovieType = _activeHoverDetail?.MovieType ?? movie.MovieType,
            Year = _activeHoverDetail?.Year ?? movie.Year,
            Quality = _activeHoverDetail?.Quality ?? movie.Quality,
            Lang = _activeHoverDetail?.Lang ?? movie.Lang,
            EpisodeCurrent = _activeHoverDetail?.EpisodeCurrent ?? movie.EpisodeCurrent,
            PosterUrl = _activeHoverDetail?.PosterUrl ?? movie.PosterUrl,
            BackdropUrl = _activeHoverDetail?.BackdropUrl ?? movie.BackdropUrl,
            LogoUrl = _activeHoverDetail?.LogoUrl ?? movie.LogoUrl,
            Genres = _activeHoverDetail?.Genres ?? movie.Genres,
            Country = _activeHoverDetail?.Country ?? movie.Country,
        };

        var res = await RustCoreBridge.ToggleMyListAsync(cleanCard);
        if (res.Ok)
        {
            bool added = res.Data;
            HoverMyListIcon.Glyph = added ? "\uE73E" : "\uE710";
            ToolTipService.SetToolTip(HoverMyListBtn, added ? "Xóa khỏi Danh sách của tôi" : "Thêm vào Danh sách của tôi");
            await RefreshMyListAsync(rerenderIfVisible: _activeTab == "mylist");
            ShowToast(added
                ? $"Đã thêm \"{cleanCard.Title}\" vào LIXFNET của tôi"
                : $"Đã xóa \"{cleanCard.Title}\" khỏi LIXFNET của tôi");
        }
    }

    private async void HoverRemoveCwBtn_Click(object sender, RoutedEventArgs e)
    {
        var cw = _activeHoverCw;
        if (cw == null) return;

        HideCardHoverPopup(immediate: true);
        var res = await RustCoreBridge.RemoveWatchProgressAsync(cw.MovieSlug);
        if (res.Ok)
        {
            _watchProgress.RemoveAll(w => string.Equals(w.MovieSlug, cw.MovieSlug, StringComparison.OrdinalIgnoreCase));
            DetailOverlay.UpdateWatchProgress(_watchProgress);
            if (_activeTab == "home" && _catalog != null)
            {
                double savedScroll = HomeScrollViewer.VerticalOffset;
                RenderCurrentTab();
                if (savedScroll > 10) HomeScrollViewer.ChangeView(null, savedScroll, null, disableAnimation: true);
            }
            else if (_activeTab == "mylist")
            {
                RenderMyListTab();
            }
            ShowToast($"Đã xóa \"{cw.MovieTitle}\" khỏi danh sách Tiếp tục xem");
        }
    }

    private async void HoverDownloadBtn_Click(object sender, RoutedEventArgs e)
    {
        var movie = _activeHoverMovie;
        var detail = _activeHoverDetail;
        HideCardHoverPopup();
        if (movie == null) return;

        if (detail == null) detail = await GetOrFetchPreviewDetailAsync(movie.Slug);
        var srv = detail?.Servers.FirstOrDefault();
        var ep = srv?.Items.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x.M3u8Url));
        if (detail != null && srv != null && ep != null)
        {
            DetailOverlay_DownloadRequested(new StartDownloadRequest
            {
                MovieSlug = detail.Slug,
                MovieTitle = detail.Title,
                SubTitle = detail.SubTitle,
                EpisodeName = ep.DisplayName,
                ServerName = srv.ServerName,
                PosterUrl = !string.IsNullOrWhiteSpace(detail.PosterUrl) ? detail.PosterUrl : detail.BackdropUrl,
                M3u8Url = ep.M3u8Url,
            });
        }
        else
        {
            DetailOverlay.ShowMovie(movie, _downloads, _watchProgress);
        }
    }

    private void HoverDetailBtn_Click(object sender, RoutedEventArgs e)
    {
        var movie = _activeHoverMovie;
        if (movie != null) OpenMovieDetailWithHandoff(movie, fromHover: true);
    }

    private Task<MovieDetail?> GetOrFetchPreviewDetailAsync(string slug)
    {
        if (string.IsNullOrWhiteSpace(slug)) return Task.FromResult<MovieDetail?>(null);
        if (_detailPreviewCache.TryGetValue(slug, out var cached)) return Task.FromResult<MovieDetail?>(cached);
        if (_inflightDetailTasks.TryGetValue(slug, out var inflight)) return inflight;

        var task = FetchAndCachePreviewDetailAsync(slug);
        _inflightDetailTasks[slug] = task;
        return task;
    }

    private async Task<MovieDetail?> FetchAndCachePreviewDetailAsync(string slug)
    {
        try
        {
            var res = await RustCoreBridge.GetMovieDetailAsync(slug);
            if (res.Ok && res.Data != null)
            {
                if (_detailPreviewCache.Count > 80) _detailPreviewCache.Clear();
                _detailPreviewCache[slug] = res.Data;
                return res.Data;
            }
            return null;
        }
        finally
        {
            _inflightDetailTasks.Remove(slug);
        }
    }

    private static string FormatResumeTime(double sec)
    {
        var ts = TimeSpan.FromSeconds(Math.Max(0, sec));
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}"
            : $"{ts.Minutes}:{ts.Seconds:D2}";
    }

    private async void FloatingDownloadPill_Click(object sender, RoutedEventArgs e)
    {
        DetailOverlay.Close();
        FloatingDownloadPill.Visibility = Visibility.Collapsed;
        _activeTab = "downloads";
        UpdateNavHighlight();
        SwitchMainView("downloads");
        await RefreshDownloadsAsync(renderIfVisible: true);
        EnsureDownloadPollingIfActive();
    }

    private void OpenDownloadsFolderBtn_Click(object sender, RoutedEventArgs e)
    {
        var dir = RustCoreBridge.LastInitInfo?.DownloadsDir;
        if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
        {
            Process.Start(new ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true });
        }
    }

    // ================= AUTHENTICATION & FIREBASE CLOUD PROFILE SYNC =================

    private void UpdateAuthHeaderUi()
    {
        if (_currentUser != null)
        {
            HeaderLoginBtn.Visibility = Visibility.Collapsed;
            HeaderProfileBtn.Visibility = Visibility.Visible;
            ProfileInitialsText.Text = _currentUser.Initials;
            ProfileHeaderMenuItem.Text = $"{_currentUser.DisplayName} (@{_currentUser.Username} • {_currentUser.RoleLabel})";
        }
        else
        {
            HeaderLoginBtn.Visibility = Visibility.Visible;
            HeaderProfileBtn.Visibility = Visibility.Collapsed;
        }
    }

    private void HeaderLoginBtn_Click(object sender, RoutedEventArgs e)
    {
        ShowLoginGate(requireAuth: _currentUser == null);
    }

    private void CloseLoginBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_currentUser == null) return;
        LoginOverlay.Visibility = Visibility.Collapsed;
        ResumeHeroPreviewIfEligible();
    }

    private void OfflineOnlyBtn_Click(object sender, RoutedEventArgs e)
    {
        LoginOverlay.Visibility = Visibility.Collapsed;
        _activeTab = "downloads";
        UpdateNavHighlight();
        SwitchMainView("downloads");
        RenderDownloadsList();
    }

    private async Task PlayFromContinueWatchingAsync(WatchProgressRecord wp)
    {
        HideCardHoverPopup();
        PauseHeroPreview();
        FloatingDownloadPill.Visibility = Visibility.Collapsed;

        // 1. Offline downloaded copy takes top priority
        if (wp.IsOffline && !string.IsNullOrWhiteSpace(wp.OfflineDownloadId))
        {
            var localUrl = RustCoreBridge.GetOfflinePlayUrl(wp.OfflineDownloadId);
            if (!string.IsNullOrWhiteSpace(localUrl))
            {
                await VideoPlayerOverlay.PlayStreamAsync(
                    wp.MovieTitle, wp.SubTitle, wp.MovieSlug, wp.PosterUrl, wp.BackdropUrl,
                    wp.EpisodeName, wp.ServerName, localUrl, true, wp.OfflineDownloadId, wp.CurrentTimeSec);
                UpdateFloatingDownloadPill();
                return;
            }
        }

        // 2. Clean direct upstream M3U8 saved from web/app
        if (!string.IsNullOrWhiteSpace(wp.M3u8Url) &&
            (wp.M3u8Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
             wp.M3u8Url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) &&
            !wp.M3u8Url.StartsWith("http://127.0.0.1:", StringComparison.OrdinalIgnoreCase))
        {
            var proxyUrl = RustCoreBridge.GetOnlinePlayUrl(wp.M3u8Url);
            await VideoPlayerOverlay.PlayStreamAsync(
                wp.MovieTitle, wp.SubTitle, wp.MovieSlug, wp.PosterUrl, wp.BackdropUrl,
                wp.EpisodeName, wp.ServerName, proxyUrl, false, null, wp.CurrentTimeSec);
            UpdateFloatingDownloadPill();
            return;
        }

        // 3. Smart fallback for web cloud records missing episodeM3u8: fetch live PhimAPI detail & match exact episode!
        ShowToast($"Đang tìm luồng phát cho \"{wp.MovieTitle}\" ({wp.EpisodeName})...");
        string lookupKey = string.IsNullOrWhiteSpace(wp.SubTitle)
            ? wp.MovieSlug
            : $"{wp.MovieSlug}||{wp.SubTitle}";
        var res = await RustCoreBridge.GetMovieDetailAsync(lookupKey);
        if (!res.Ok || res.Data == null || res.Data.Servers.Count == 0)
        {
            ShowToast($"Không tìm thấy luồng M3U8 trên PhimAPI cho \"{wp.MovieTitle}\".");
            ResumeHeroPreviewIfEligible();
            return;
        }

        var detail = res.Data;
        var srv = detail.Servers.FirstOrDefault(s =>
                      s.ServerName.Equals(wp.ServerName, StringComparison.OrdinalIgnoreCase))
                  ?? detail.Servers[0];

        // Match exact episode number (e.g. "Tập 23" -> "23" or "Tập 23")
        string targetEpDigits = new string((wp.EpisodeName ?? "").Where(char.IsDigit).ToArray()).TrimStart('0');
        EpisodeItem? matchedEp = srv.Items.FirstOrDefault(ep =>
            ep.DisplayName.Equals(wp.EpisodeName, StringComparison.OrdinalIgnoreCase) ||
            ep.Name.Equals(wp.EpisodeName, StringComparison.OrdinalIgnoreCase));
        if (matchedEp == null && !string.IsNullOrEmpty(targetEpDigits))
        {
            matchedEp = srv.Items.FirstOrDefault(ep =>
                new string(ep.Name.Where(char.IsDigit).ToArray()).TrimStart('0') == targetEpDigits);
        }
        matchedEp ??= srv.Items.FirstOrDefault(ep => !string.IsNullOrWhiteSpace(ep.M3u8Url));

        if (matchedEp == null || string.IsNullOrWhiteSpace(matchedEp.M3u8Url))
        {
            ShowToast($"Tập {wp.EpisodeName} của \"{wp.MovieTitle}\" chưa có luồng M3U8.");
            ResumeHeroPreviewIfEligible();
            return;
        }

        var cleanProxyUrl = RustCoreBridge.GetOnlinePlayUrl(matchedEp.M3u8Url);
        await VideoPlayerOverlay.PlayStreamAsync(
            detail.Title, detail.SubTitle, detail.Slug, detail.PosterUrl, detail.BackdropUrl,
            matchedEp.DisplayName, srv.ServerName, cleanProxyUrl, false, null, wp.CurrentTimeSec);
        UpdateFloatingDownloadPill();
    }

    private void LoginInput_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            LoginSubmitBtn_Click(sender, new RoutedEventArgs());
        }
    }

    private async void LoginSubmitBtn_Click(object sender, RoutedEventArgs e)
    {
        var username = (LoginUsernameBox.Text ?? "").Trim();
        var password = LoginPasswordBox.Password ?? "";
        if (string.IsNullOrEmpty(username) || string.IsNullOrEmpty(password))
        {
            LoginErrorText.Text = "Vui lòng nhập đầy đủ tên đăng nhập và mật khẩu.";
            LoginErrorBanner.Visibility = Visibility.Visible;
            return;
        }

        LoginSubmitBtn.IsEnabled = false;
        LoginSubmitBtn.Content = "Đang xác thực...";
        LoginErrorBanner.Visibility = Visibility.Collapsed;

        var res = await RustCoreBridge.AuthLoginAsync(username, password);
        LoginSubmitBtn.IsEnabled = true;
        LoginSubmitBtn.Content = "Đăng nhập";

        if (!res.Ok || res.Data == null)
        {
            LoginErrorText.Text = res.Error ?? "Đăng nhập thất bại.";
            LoginErrorBanner.Visibility = Visibility.Visible;
            return;
        }

        _currentUser = res.Data;
        _lastCloudSyncUtc = DateTime.UtcNow;
        if (!_autoCloudSyncTimer.IsEnabled) _autoCloudSyncTimer.Start();
        UpdateAuthHeaderUi();
        LoginOverlay.Visibility = Visibility.Collapsed;
        _activeTab = "home";
        UpdateNavHighlight();
        await LoadCatalogAndHomeAsync();
    }

    private async Task SilentAutoCloudSyncAsync()
    {
        if (_currentUser == null || _isCloudSyncRunning || VideoPlayerOverlay.IsOpen) return;
        if ((DateTime.UtcNow - _lastCloudSyncUtc).TotalSeconds < 60) return;

        _isCloudSyncRunning = true;
        try
        {
            _lastCloudSyncUtc = DateTime.UtcNow;
            var authRes = await RustCoreBridge.AuthMeAsync();
            if (!authRes.Ok || authRes.Data == null) return;
            _currentUser = authRes.Data;
            UpdateAuthHeaderUi();

            var prevSig = string.Join("|", _watchProgress.Select(w => $"{w.MovieSlug}:{w.EpisodeName}:{(int)w.CurrentTimeSec}"));
            var wpRes = await RustCoreBridge.ListWatchProgressAsync();
            if (!wpRes.Ok || wpRes.Data == null) return;

            var nextSig = string.Join("|", wpRes.Data.Select(w => $"{w.MovieSlug}:{w.EpisodeName}:{(int)w.CurrentTimeSec}"));
            if (prevSig != nextSig)
            {
                _watchProgress = wpRes.Data;
                DetailOverlay.UpdateWatchProgress(_watchProgress);
                // Refresh Home seamlessly only if user is on Home and not mid-hover/modal
                if (_activeTab == "home" && _catalog != null && !DetailOverlay.IsOpen && CardHoverPopup.Visibility != Visibility.Visible)
                {
                    double savedScroll = HomeScrollViewer.VerticalOffset;
                    RenderCurrentTab();
                    if (savedScroll > 10)
                    {
                        HomeScrollViewer.ChangeView(null, savedScroll, null, disableAnimation: true);
                    }
                }
            }
        }
        catch { }
        finally
        {
            _isCloudSyncRunning = false;
        }
    }

    private void ChangePasswordMenuItem_Click(object sender, RoutedEventArgs e)
    {
        HideCardHoverPopup();
        PauseHeroPreview();
        OldPasswordBox.Password = "";
        NewPasswordBox.Password = "";
        ConfirmPasswordBox.Password = "";
        ChangePwErrorBanner.Visibility = Visibility.Collapsed;
        ChangePasswordOverlay.Visibility = Visibility.Visible;
    }

    private void CloseChangePwBtn_Click(object sender, RoutedEventArgs e)
    {
        ChangePasswordOverlay.Visibility = Visibility.Collapsed;
        ResumeHeroPreviewIfEligible();
    }

    private async void ChangePwSubmitBtn_Click(object sender, RoutedEventArgs e)
    {
        var oldPw = OldPasswordBox.Password ?? "";
        var newPw = NewPasswordBox.Password ?? "";
        var confirmPw = ConfirmPasswordBox.Password ?? "";

        if (string.IsNullOrEmpty(oldPw) || string.IsNullOrEmpty(newPw) || string.IsNullOrEmpty(confirmPw))
        {
            ChangePwErrorText.Text = "Vui lòng điền đầy đủ cả 3 ô mật khẩu.";
            ChangePwErrorBanner.Visibility = Visibility.Visible;
            return;
        }
        if (newPw != confirmPw)
        {
            ChangePwErrorText.Text = "Mật khẩu xác nhận không khớp với mật khẩu mới.";
            ChangePwErrorBanner.Visibility = Visibility.Visible;
            return;
        }

        ChangePwSubmitBtn.IsEnabled = false;
        ChangePwSubmitBtn.Content = "Đang cập nhật...";
        ChangePwErrorBanner.Visibility = Visibility.Collapsed;

        var res = await RustCoreBridge.AuthChangePasswordAsync(oldPw, newPw);
        ChangePwSubmitBtn.IsEnabled = true;
        ChangePwSubmitBtn.Content = "Cập nhật mật khẩu";

        if (!res.Ok)
        {
            ChangePwErrorText.Text = res.Error ?? "Không thể đổi mật khẩu.";
            ChangePwErrorBanner.Visibility = Visibility.Visible;
            return;
        }

        ChangePasswordOverlay.Visibility = Visibility.Collapsed;
        ShowToast("Đổi mật khẩu thành công! Mật khẩu mới đã đồng bộ với bản web.");
        ResumeHeroPreviewIfEligible();
    }

    private async void LogoutMenuItem_Click(object sender, RoutedEventArgs e)
    {
        _autoCloudSyncTimer.Stop();
        await RustCoreBridge.AuthLogoutAsync();
        _currentUser = null;
        _catalog = null;
        UpdateAuthHeaderUi();
        HomeRowsContainer.Children.Clear();
        HeroContainer.Visibility = Visibility.Collapsed;
        ShowToast("Đã đăng xuất khỏi tài khoản LIXFNET.");
        ShowLoginGate(requireAuth: true);
    }

    private void ShowToast(string message)
    {
        ToastText.Text = message;
        ToastBanner.Visibility = Visibility.Visible;
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private static void SetDecodedImage(Image target, string? url, int decodeWidth)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            target.Source = null;
            return;
        }
        target.Source = new BitmapImage(uri)
        {
            DecodePixelType = DecodePixelType.Logical,
            DecodePixelWidth = decodeWidth,
        };
    }
}
