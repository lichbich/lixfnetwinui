using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using LixfnetWinUI.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Media.Core;
using Windows.Media.Editing;
using Windows.Media.Playback;
using Windows.Media.Streaming.Adaptive;
using Windows.Storage;
using Windows.Storage.FileProperties;
using Windows.Storage.Streams;
using Windows.System;
using Windows.UI;

namespace LixfnetWinUI.Views;

public sealed partial class PlayerOverlay : UserControl
{
    private sealed class PreviewSegmentItem
    {
        [JsonPropertyName("idx")]
        public int Idx { get; set; }

        [JsonPropertyName("start")]
        public double Start { get; set; }

        [JsonPropertyName("end")]
        public double End { get; set; }

        [JsonPropertyName("path")]
        public string? Path { get; set; }

        [JsonPropertyName("url")]
        public string? Url { get; set; }
    }

    private sealed class PreviewFetchResponse
    {
        [JsonPropertyName("path")]
        public string? Path { get; set; }
    }

    private static readonly HttpClient PreviewHttp = new() { Timeout = TimeSpan.FromSeconds(6) };
    private static readonly JsonSerializerOptions PreviewJsonOpts = new() { PropertyNameCaseInsensitive = true };

    private MediaPlayer? _player;
    private readonly DispatcherTimer _uiTimer;
    private readonly DispatcherTimer _hudHideTimer;
    private readonly DispatcherTimer _seekDebounceTimer;
    private readonly DispatcherTimer _previewDebounceTimer;

    // Hover thumbnail preview state (GPU Media Foundation + LRU RAM cache)
    private readonly SemaphoreSlim _thumbDecodeLock = new(1, 1);
    private readonly Dictionary<int, BitmapImage> _previewFrameCache = new();
    private readonly LinkedList<int> _previewCacheLru = new();
    private List<PreviewSegmentItem> _previewSegments = new();
    private PreviewSegmentItem? _pendingPreviewSegment;
    private bool _isCurrentOffline;
    private bool _isPointerOverSlider;
    private int _previewSessionToken;
    private int _previewDecodeSeq;
    private int _lastPreviewShownSegIdx = -1;

    private bool _isUpdatingSlider;
    private bool _isUserScrubbing;
    private bool _isSeeking;
    private double _seekTargetSec;
    private DateTime _seekStartedUtc = DateTime.MinValue;
    private double? _debouncedSeekSec;
    private bool _wasPlayingBeforeSeek = true;

    private double _pendingResumeSeconds;
    private double _lastValidPosSec;
    private double _lastValidDurSec;

    private bool _isMuted;
    private bool _isFullscreen;
    private WatchProgressRecord? _activeRecord;
    private DateTime _lastProgressSaveUtc = DateTime.MinValue;

    public event Action<bool>? FullscreenRequested;
    public event Action? Closed;

    public PlayerOverlay()
    {
        InitializeComponent();

        // Intercept pointer events on SeekSlider with handledEventsToo=true:
        // 1) Never spam HLS seeks while dragging
        // 2) Show silky 120fps Netflix hover preview card tracking cursor position!
        SeekSlider.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(SeekSlider_PointerPressed), true);
        SeekSlider.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(SeekSlider_PointerReleased), true);
        SeekSlider.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(SeekSlider_PointerMoved), true);
        SeekSlider.PointerExited += SeekSlider_PointerExited;

        _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(350) };
        _uiTimer.Tick += UiTimer_Tick;

        _hudHideTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.2) };
        _hudHideTimer.Tick += (_, _) =>
        {
            if (!_isUserScrubbing && !_isPointerOverSlider &&
                _player?.PlaybackSession.PlaybackState == MediaPlaybackState.Playing)
            {
                HudOverlay.Visibility = Visibility.Collapsed;
                HidePreviewPopup();
            }
            _hudHideTimer.Stop();
        };

        // Coalesces rapid -10s / +10s button clicks or keyboard arrows into a SINGLE smooth HLS seek!
        _seekDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(160) };
        _seekDebounceTimer.Tick += (_, _) =>
        {
            _seekDebounceTimer.Stop();
            if (_debouncedSeekSec.HasValue)
            {
                double target = _debouncedSeekSec.Value;
                _debouncedSeekSec = null;
                CommitSeek(target);
            }
        };

        // Debounces GPU thumbnail decoding on rapid mouse sweeps (35ms offline, 140ms online)
        _previewDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        _previewDebounceTimer.Tick += (_, _) =>
        {
            _previewDebounceTimer.Stop();
            var seg = _pendingPreviewSegment;
            if (seg != null && PreviewPopupCard.Visibility == Visibility.Visible)
            {
                int seq = ++_previewDecodeSeq;
                _ = DecodeAndShowPreviewAsync(seg, seq, _previewSessionToken);
            }
        };
    }

    public bool IsOpen => RootGrid.Visibility == Visibility.Visible;

    public async Task PlayStreamAsync(
        string title,
        string subTitle,
        string slug,
        string posterUrl,
        string backdropUrl,
        string episodeName,
        string serverName,
        string playbackUrl,
        bool isOffline,
        string? offlineDownloadId = null,
        double resumeSeconds = 0)
    {
        // Reset per-playback & preview state cleanly before loading new media
        _isUserScrubbing = false;
        _isPointerOverSlider = false;
        _isSeeking = false;
        _debouncedSeekSec = null;
        _seekDebounceTimer.Stop();
        _previewDebounceTimer.Stop();
        _pendingPreviewSegment = null;
        _isCurrentOffline = isOffline;
        int sessionToken = ++_previewSessionToken;
        _previewDecodeSeq++;
        _lastPreviewShownSegIdx = -1;
        _previewSegments = new List<PreviewSegmentItem>();
        _previewFrameCache.Clear();
        _previewCacheLru.Clear();
        PreviewThumbImage.Source = null;
        HidePreviewPopup();

        _pendingResumeSeconds = resumeSeconds > 4 ? resumeSeconds : 0;
        _lastValidPosSec = _pendingResumeSeconds;
        _lastValidDurSec = 0;
        _lastProgressSaveUtc = DateTime.UtcNow;

        RootGrid.Visibility = Visibility.Visible;
        HudOverlay.Visibility = Visibility.Visible;
        BufferingPanel.Visibility = Visibility.Visible;
        BufferingText.Text = "";
        BufferingText.Visibility = Visibility.Collapsed;

        MovieTitleText.Text = title;
        EpisodeSubtitleText.Text = $"{episodeName}  •  {serverName}";

        _isUpdatingSlider = true;
        SeekSlider.Maximum = Math.Max(100, _pendingResumeSeconds + 60);
        SeekSlider.Value = _pendingResumeSeconds;
        CurrentTimeText.Text = FormatTime(_pendingResumeSeconds);
        DurationText.Text = "0:00";
        _isUpdatingSlider = false;

        _activeRecord = new WatchProgressRecord
        {
            MovieSlug = slug,
            MovieTitle = title,
            SubTitle = subTitle,
            PosterUrl = posterUrl,
            BackdropUrl = backdropUrl,
            EpisodeName = episodeName,
            ServerName = serverName,
            M3u8Url = isOffline ? "" : ExtractUpstreamM3u8Url(playbackUrl),
            IsOffline = isOffline,
            OfflineDownloadId = offlineDownloadId,
            UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        };

        // Load segment timestamp map in parallel for hover preview (zero delay to video start!)
        _ = LoadPreviewSegmentsIndexAsync(isOffline, offlineDownloadId, playbackUrl, sessionToken);

        EnsureMediaPlayer();

        try
        {
            _player!.Pause();
            _player.Source = null;

            var uri = new Uri(playbackUrl);
            var amsResult = await AdaptiveMediaSource.CreateFromUriAsync(uri);
            if (amsResult.Status == AdaptiveMediaSourceCreationStatus.Success && amsResult.MediaSource != null)
            {
                var ams = amsResult.MediaSource;
                ams.InboundBitsPerSecondWindow = TimeSpan.FromSeconds(3);
                _player.Source = MediaSource.CreateFromAdaptiveMediaSource(ams);
            }
            else
            {
                _player.Source = MediaSource.CreateFromUri(uri);
            }

            _player.Play();
            _uiTimer.Start();
            ResetHudAutoHide();
            RootGrid.Focus(FocusState.Programmatic);
        }
        catch (Exception ex)
        {
            BufferingText.Text = $"Lỗi phát phim: {ex.Message}";
            BufferingText.Visibility = Visibility.Visible;
        }
    }

    private async Task LoadPreviewSegmentsIndexAsync(
        bool isOffline,
        string? offlineDownloadId,
        string playbackUrl,
        int sessionToken)
    {
        try
        {
            int port = RustCoreBridge.LastInitInfo?.LocalPort ?? 0;
            if (port <= 0) return;

            string indexUrl;
            if (isOffline && !string.IsNullOrWhiteSpace(offlineDownloadId))
            {
                indexUrl = $"http://127.0.0.1:{port}/preview/index?mode=offline&id={Uri.EscapeDataString(offlineDownloadId)}";
            }
            else
            {
                string upstreamUrl = ExtractUpstreamM3u8Url(playbackUrl);
                if (string.IsNullOrWhiteSpace(upstreamUrl)) return;
                indexUrl = $"http://127.0.0.1:{port}/preview/index?mode=online&url={Uri.EscapeDataString(upstreamUrl)}";
            }

            var json = await PreviewHttp.GetStringAsync(indexUrl);
            var segs = JsonSerializer.Deserialize<List<PreviewSegmentItem>>(json, PreviewJsonOpts);
            if (segs != null && segs.Count > 0 && sessionToken == _previewSessionToken)
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (sessionToken == _previewSessionToken)
                    {
                        _previewSegments = segs;
                    }
                });
            }
        }
        catch
        {
            // Preview is progressive enhancement — never interrupt video playback!
        }
    }

    private static string ExtractUpstreamM3u8Url(string playbackUrl)
    {
        if (Uri.TryCreate(playbackUrl, UriKind.Absolute, out var uri) &&
            uri.AbsolutePath.StartsWith("/proxy/m3u8", StringComparison.OrdinalIgnoreCase))
        {
            var q = uri.Query.TrimStart('?');
            foreach (var pair in q.Split('&'))
            {
                var idx = pair.IndexOf('=');
                if (idx > 0 && pair[..idx].Equals("url", StringComparison.OrdinalIgnoreCase))
                {
                    return Uri.UnescapeDataString(pair[(idx + 1)..]);
                }
            }
        }
        return playbackUrl;
    }

    private PreviewSegmentItem? FindSegmentForTime(double seconds)
    {
        var list = _previewSegments;
        if (list.Count == 0) return null;
        if (seconds <= list[0].End) return list[0];
        if (seconds >= list[^1].Start) return list[^1];

        int lo = 0, hi = list.Count - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >> 1;
            var s = list[mid];
            if (seconds < s.Start) hi = mid - 1;
            else if (seconds > s.End) lo = mid + 1;
            else return s;
        }
        return list[Math.Clamp(lo, 0, list.Count - 1)];
    }

    private async Task DecodeAndShowPreviewAsync(PreviewSegmentItem seg, int reqSeq, int sessionToken)
    {
        if (reqSeq != _previewDecodeSeq || sessionToken != _previewSessionToken) return;

        DispatcherQueue.TryEnqueue(() =>
        {
            if (reqSeq == _previewDecodeSeq && PreviewPopupCard.Visibility == Visibility.Visible)
            {
                PreviewLoadingRing.IsActive = true;
                PreviewLoadingRing.Visibility = Visibility.Visible;
            }
        });

        try
        {
            string? localTsPath = seg.Path;

            // Online mode: fetch ONLY the single hovered .ts segment into Rust's tiny rotating cache
            if (string.IsNullOrWhiteSpace(localTsPath) && !string.IsNullOrWhiteSpace(seg.Url))
            {
                int port = RustCoreBridge.LastInitInfo?.LocalPort ?? 0;
                if (port <= 0) return;

                string fetchUrl = $"http://127.0.0.1:{port}/preview/fetch?url={Uri.EscapeDataString(seg.Url)}";
                var respJson = await PreviewHttp.GetStringAsync(fetchUrl);
                if (reqSeq != _previewDecodeSeq || sessionToken != _previewSessionToken) return;

                var parsed = JsonSerializer.Deserialize<PreviewFetchResponse>(respJson, PreviewJsonOpts);
                localTsPath = parsed?.Path;
            }

            if (string.IsNullOrWhiteSpace(localTsPath) || !File.Exists(localTsPath)) return;

            byte[]? imageBytes = null;
            await _thumbDecodeLock.WaitAsync();
            try
            {
                if (reqSeq != _previewDecodeSeq || sessionToken != _previewSessionToken) return;
                imageBytes = await ExtractGpuThumbnailBytesAsync(localTsPath);
            }
            finally
            {
                _thumbDecodeLock.Release();
            }

            if (imageBytes == null || imageBytes.Length == 0) return;
            if (sessionToken != _previewSessionToken) return;

            DispatcherQueue.TryEnqueue(async () =>
            {
                if (sessionToken != _previewSessionToken) return;
                try
                {
                    var bmp = new BitmapImage();
                    using var mem = new InMemoryRandomAccessStream();
                    using (var writer = new DataWriter(mem.GetOutputStreamAt(0)))
                    {
                        writer.WriteBytes(imageBytes);
                        await writer.StoreAsync();
                        await writer.FlushAsync();
                        writer.DetachStream();
                    }
                    mem.Seek(0);
                    await bmp.SetSourceAsync(mem);

                    CachePreviewFrame(seg.Idx, bmp);

                    if (reqSeq == _previewDecodeSeq && PreviewPopupCard.Visibility == Visibility.Visible)
                    {
                        PreviewThumbImage.Source = bmp;
                        _lastPreviewShownSegIdx = seg.Idx;
                    }
                }
                catch { }
                finally
                {
                    if (reqSeq == _previewDecodeSeq)
                    {
                        PreviewLoadingRing.IsActive = false;
                        PreviewLoadingRing.Visibility = Visibility.Collapsed;
                    }
                }
            });
        }
        catch
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (reqSeq == _previewDecodeSeq)
                {
                    PreviewLoadingRing.IsActive = false;
                    PreviewLoadingRing.Visibility = Visibility.Collapsed;
                }
            });
        }
    }

    private static async Task<byte[]?> ExtractGpuThumbnailBytesAsync(string tsFilePath)
    {
        try
        {
            var file = await StorageFile.GetFileFromPathAsync(tsFilePath);

            // Primary path: Hardware GPU MediaComposition nearest-keyframe decode (~15-40ms!)
            try
            {
                var clip = await MediaClip.CreateFromFileAsync(file);
                var comp = new MediaComposition();
                comp.Clips.Add(clip);
                using var imgStream = await comp.GetThumbnailAsync(
                    TimeSpan.Zero, 224, 126, VideoFramePrecision.NearestKeyFrame);
                if (imgStream != null && imgStream.Size > 0)
                {
                    return await ReadRandomAccessStreamBytesAsync(imgStream);
                }
            }
            catch
            {
                // Fallback below
            }

            // Fallback: Windows Shell Video Thumbnailer
            using var shellThumb = await file.GetThumbnailAsync(ThumbnailMode.VideosView, 240);
            if (shellThumb != null && shellThumb.Size > 0)
            {
                return await ReadRandomAccessStreamBytesAsync(shellThumb);
            }
        }
        catch { }

        return null;
    }

    private static async Task<byte[]> ReadRandomAccessStreamBytesAsync(IRandomAccessStream stream)
    {
        uint size = (uint)Math.Min(stream.Size, 4 * 1024 * 1024);
        var buf = new byte[size];
        using var reader = new DataReader(stream.GetInputStreamAt(0));
        await reader.LoadAsync(size);
        reader.ReadBytes(buf);
        reader.DetachStream();
        return buf;
    }

    private void CachePreviewFrame(int segIdx, BitmapImage bmp)
    {
        if (_previewFrameCache.ContainsKey(segIdx))
        {
            _previewFrameCache[segIdx] = bmp;
            return;
        }
        _previewFrameCache[segIdx] = bmp;
        _previewCacheLru.AddLast(segIdx);
        while (_previewCacheLru.Count > 80)
        {
            int oldest = _previewCacheLru.First!.Value;
            _previewCacheLru.RemoveFirst();
            _previewFrameCache.Remove(oldest);
        }
    }

    private void UpdateHoverPreview(double pointerXOnSlider, double hoverSec)
    {
        double canvasW = PreviewOverlayCanvas.ActualWidth;
        if (canvasW <= 20) return;

        // Transform cursor X from SeekSlider coordinate space into PreviewOverlayCanvas space
        double xInCanvas = pointerXOnSlider;
        try
        {
            var pt = SeekSlider.TransformToVisual(PreviewOverlayCanvas)
                .TransformPoint(new Point(pointerXOnSlider, 0));
            xInCanvas = pt.X;
        }
        catch { }

        const double cardW = 220.0;
        double clampedLeft = Math.Clamp(xInCanvas - cardW / 2.0, 0, Math.Max(0, canvasW - cardW));
        Canvas.SetLeft(PreviewPopupCard, clampedLeft);
        Canvas.SetTop(PreviewPopupCard, 4);

        PreviewTimeText.Text = FormatTime(hoverSec);
        PreviewPopupCard.Visibility = Visibility.Visible;

        var seg = FindSegmentForTime(hoverSec);
        if (seg == null) return;

        if (seg.Idx == _lastPreviewShownSegIdx)
        {
            PreviewLoadingRing.IsActive = false;
            PreviewLoadingRing.Visibility = Visibility.Collapsed;
            return;
        }

        // Instant 0ms swap on RAM cache hit!
        if (_previewFrameCache.TryGetValue(seg.Idx, out var cached))
        {
            _previewDebounceTimer.Stop();
            _previewDecodeSeq++;
            PreviewThumbImage.Source = cached;
            _lastPreviewShownSegIdx = seg.Idx;
            PreviewLoadingRing.IsActive = false;
            PreviewLoadingRing.Visibility = Visibility.Collapsed;
            return;
        }

        // Cache miss -> debounce quickly (35ms offline, 140ms online) so sweeping cursor stays butter-smooth
        _pendingPreviewSegment = seg;
        _previewDebounceTimer.Interval = TimeSpan.FromMilliseconds(_isCurrentOffline ? 35 : 140);
        _previewDebounceTimer.Stop();
        _previewDebounceTimer.Start();
    }

    private void HidePreviewPopup()
    {
        _previewDebounceTimer.Stop();
        _pendingPreviewSegment = null;
        _previewDecodeSeq++;
        PreviewPopupCard.Visibility = Visibility.Collapsed;
        PreviewLoadingRing.IsActive = false;
        PreviewLoadingRing.Visibility = Visibility.Collapsed;
    }

    private void EnsureMediaPlayer()
    {
        if (_player != null) return;
        _player = new MediaPlayer
        {
            AutoPlay = true,
            Volume = VolumeSlider.Value / 100.0,
        };

        _player.MediaOpened += (sender, _) =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_player == null) return;
                var dur = sender.PlaybackSession.NaturalDuration.TotalSeconds;
                if (dur > 0 && !double.IsNaN(dur) && !double.IsInfinity(dur))
                {
                    _lastValidDurSec = dur;
                    _isUpdatingSlider = true;
                    SeekSlider.Maximum = dur;
                    DurationText.Text = FormatTime(dur);
                    _isUpdatingSlider = false;
                }

                ApplyPendingResumeIfNeeded(sender.PlaybackSession);
            });
        };

        _player.PlaybackSession.SeekCompleted += (session, _) =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                _isSeeking = false;
                var pos = session.Position.TotalSeconds;
                if (pos >= 0 && !double.IsNaN(pos))
                {
                    _lastValidPosSec = pos;
                }
                if (_wasPlayingBeforeSeek && _player != null && session.PlaybackState != MediaPlaybackState.Playing)
                {
                    _player.Play();
                }
                _ = SaveProgressAsync();
            });
        };

        _player.PlaybackSession.PlaybackStateChanged += (session, _) =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                var st = session.PlaybackState;
                if (st == MediaPlaybackState.Playing)
                {
                    ApplyPendingResumeIfNeeded(session);
                }

                BufferingPanel.Visibility = st == MediaPlaybackState.Opening || st == MediaPlaybackState.Buffering
                    ? Visibility.Visible
                    : Visibility.Collapsed;
                PlayPauseIcon.Glyph = st == MediaPlaybackState.Playing ? "\uE769" : "\uE768";
            });
        };

        VideoElement.SetMediaPlayer(_player);
    }

    private void ApplyPendingResumeIfNeeded(MediaPlaybackSession session)
    {
        if (_pendingResumeSeconds <= 4 || !session.CanSeek) return;

        double target = _pendingResumeSeconds;
        var dur = session.NaturalDuration.TotalSeconds;
        if (dur > 10 && !double.IsNaN(dur) && !double.IsInfinity(dur))
        {
            target = Math.Clamp(target, 0, Math.Max(0, dur - 3));
        }

        _pendingResumeSeconds = 0;
        _isSeeking = true;
        _seekTargetSec = target;
        _seekStartedUtc = DateTime.UtcNow;
        _wasPlayingBeforeSeek = true;
        _lastValidPosSec = target;

        _isUpdatingSlider = true;
        if (dur > 0 && !double.IsNaN(dur) && !double.IsInfinity(dur))
            SeekSlider.Maximum = dur;
        SeekSlider.Value = target;
        CurrentTimeText.Text = FormatTime(target);
        _isUpdatingSlider = false;

        session.Position = TimeSpan.FromSeconds(target);
    }

    public async Task StopAndCloseAsync()
    {
        if (!IsOpen) return;

        _uiTimer.Stop();
        _hudHideTimer.Stop();
        _seekDebounceTimer.Stop();
        _debouncedSeekSec = null;
        _isUserScrubbing = false;
        _isPointerOverSlider = false;
        _previewSessionToken++;
        HidePreviewPopup();

        double snapshotPos = _lastValidPosSec;
        double snapshotDur = _lastValidDurSec;
        if (_player != null)
        {
            var dur = _player.PlaybackSession.NaturalDuration.TotalSeconds;
            var pos = _isSeeking ? _seekTargetSec : _player.PlaybackSession.Position.TotalSeconds;
            if (dur > 10 && !double.IsNaN(dur) && !double.IsInfinity(dur)) snapshotDur = dur;
            if (pos >= 2 && !double.IsNaN(pos)) snapshotPos = pos;

            _player.Pause();
            _player.Source = null;
        }

        if (_isFullscreen)
        {
            _isFullscreen = false;
            UpdateFullscreenVisual();
            FullscreenRequested?.Invoke(false);
        }

        RootGrid.Visibility = Visibility.Collapsed;

        if (_pendingResumeSeconds <= 0)
        {
            await SaveProgressSnapshotAsync(snapshotPos, snapshotDur);
        }

        _activeRecord = null;
        _pendingResumeSeconds = 0;
        _isSeeking = false;
        _previewFrameCache.Clear();
        _previewCacheLru.Clear();
        Closed?.Invoke();
    }

    public void SaveProgressSyncOnExit()
    {
        if (!IsOpen || _activeRecord == null || _pendingResumeSeconds > 0) return;
        double dur = _lastValidDurSec;
        double pos = _lastValidPosSec;
        if (_player != null)
        {
            var d = _player.PlaybackSession.NaturalDuration.TotalSeconds;
            var p = _isSeeking ? _seekTargetSec : _player.PlaybackSession.Position.TotalSeconds;
            if (d > 10 && !double.IsNaN(d) && !double.IsInfinity(d)) dur = d;
            if (p >= 2 && !double.IsNaN(p)) pos = p;
        }
        if (dur <= 10 || pos < 2) return;

        _activeRecord.CurrentTimeSec = pos;
        _activeRecord.DurationSec = dur;
        _activeRecord.ProgressPercent = Math.Clamp((pos / dur) * 100.0, 0, 100);
        _activeRecord.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        try
        {
            RustCoreBridge.SaveWatchProgressAsync(_activeRecord).GetAwaiter().GetResult();
        }
        catch { }
    }

    private void UiTimer_Tick(object? sender, object e)
    {
        if (_player == null) return;
        var session = _player.PlaybackSession;
        var dur = session.NaturalDuration.TotalSeconds;
        var pos = session.Position.TotalSeconds;

        if (_isSeeking && (DateTime.UtcNow - _seekStartedUtc).TotalSeconds > 2.5)
        {
            _isSeeking = false;
        }

        if (dur > 0 && !double.IsNaN(dur) && !double.IsInfinity(dur))
        {
            _lastValidDurSec = dur;

            if (!_isUserScrubbing && !_debouncedSeekSec.HasValue && !_isSeeking)
            {
                _lastValidPosSec = pos;
                _isUpdatingSlider = true;
                SeekSlider.Maximum = dur;
                SeekSlider.Value = Math.Clamp(pos, 0, dur);
                _isUpdatingSlider = false;

                CurrentTimeText.Text = FormatTime(pos);
            }
            DurationText.Text = FormatTime(dur);

            if (!_isUserScrubbing && !_isSeeking && _pendingResumeSeconds <= 0 &&
                (DateTime.UtcNow - _lastProgressSaveUtc).TotalSeconds >= 5)
            {
                _ = SaveProgressAsync();
            }
        }
    }

    private Task SaveProgressAsync()
    {
        if (_activeRecord == null || _player == null || _pendingResumeSeconds > 0)
            return Task.CompletedTask;

        var dur = _player.PlaybackSession.NaturalDuration.TotalSeconds;
        var pos = _isSeeking ? _seekTargetSec : _player.PlaybackSession.Position.TotalSeconds;
        if (dur <= 10 || double.IsNaN(dur) || double.IsInfinity(dur)) dur = _lastValidDurSec;
        if (pos < 2 || double.IsNaN(pos)) pos = _lastValidPosSec;

        return SaveProgressSnapshotAsync(pos, dur);
    }

    private Task SaveProgressSnapshotAsync(double pos, double dur)
    {
        if (_activeRecord == null || dur <= 10 || pos < 2 || double.IsNaN(pos) || double.IsNaN(dur))
            return Task.CompletedTask;

        _lastProgressSaveUtc = DateTime.UtcNow;
        _activeRecord.CurrentTimeSec = pos;
        _activeRecord.DurationSec = dur;
        _activeRecord.ProgressPercent = Math.Clamp((pos / dur) * 100.0, 0, 100);
        _activeRecord.UpdatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return RustCoreBridge.SaveWatchProgressAsync(_activeRecord);
    }

    private void CommitSeek(double targetSeconds)
    {
        if (_player == null) return;
        var session = _player.PlaybackSession;
        var dur = session.NaturalDuration.TotalSeconds;
        if (dur <= 0 || double.IsNaN(dur) || double.IsInfinity(dur)) dur = _lastValidDurSec;
        double clamped = dur > 0 ? Math.Clamp(targetSeconds, 0, Math.Max(0, dur - 0.5)) : Math.Max(0, targetSeconds);

        _wasPlayingBeforeSeek = session.PlaybackState == MediaPlaybackState.Playing ||
                                session.PlaybackState == MediaPlaybackState.Buffering ||
                                _wasPlayingBeforeSeek;
        _isSeeking = true;
        _seekTargetSec = clamped;
        _seekStartedUtc = DateTime.UtcNow;
        _lastValidPosSec = clamped;

        _isUpdatingSlider = true;
        SeekSlider.Value = clamped;
        CurrentTimeText.Text = FormatTime(clamped);
        _isUpdatingSlider = false;

        session.Position = TimeSpan.FromSeconds(clamped);
    }

    private void StepSeek(double deltaSeconds)
    {
        if (_player == null) return;
        var dur = _player.PlaybackSession.NaturalDuration.TotalSeconds;
        if (dur <= 0 || double.IsNaN(dur) || double.IsInfinity(dur)) dur = _lastValidDurSec;

        double basePos = _debouncedSeekSec ?? (_isSeeking ? _seekTargetSec : _player.PlaybackSession.Position.TotalSeconds);
        double next = dur > 0 ? Math.Clamp(basePos + deltaSeconds, 0, Math.Max(0, dur - 0.5)) : Math.Max(0, basePos + deltaSeconds);

        _debouncedSeekSec = next;
        _isUpdatingSlider = true;
        SeekSlider.Value = next;
        CurrentTimeText.Text = FormatTime(next);
        _isUpdatingSlider = false;

        _seekDebounceTimer.Stop();
        _seekDebounceTimer.Start();
        ResetHudAutoHide();
    }

    private void SeekSlider_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        _isPointerOverSlider = true;
        _hudHideTimer.Stop();

        double sliderW = SeekSlider.ActualWidth;
        double dur = _lastValidDurSec;
        if (dur <= 1 && _player != null)
        {
            var nd = _player.PlaybackSession.NaturalDuration.TotalSeconds;
            if (nd > 1 && !double.IsNaN(nd) && !double.IsInfinity(nd)) dur = nd;
        }
        if (sliderW <= 20 || dur <= 1) return;

        var pt = e.GetCurrentPoint(SeekSlider).Position;
        const double pad = 10.0;
        double usableW = Math.Max(1.0, sliderW - pad * 2);
        double ratio = Math.Clamp((pt.X - pad) / usableW, 0.0, 1.0);
        double hoverSec = _isUserScrubbing ? SeekSlider.Value : ratio * dur;

        UpdateHoverPreview(pt.X, hoverSec);
    }

    private void SeekSlider_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        _isPointerOverSlider = false;
        if (!_isUserScrubbing)
        {
            HidePreviewPopup();
            ResetHudAutoHide();
        }
    }

    private void SeekSlider_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _isUserScrubbing = true;
        _isPointerOverSlider = true;
        _seekDebounceTimer.Stop();
        _debouncedSeekSec = null;
        _hudHideTimer.Stop();

        var pt = e.GetCurrentPoint(SeekSlider).Position;
        if (_lastValidDurSec > 1)
        {
            const double pad = 10.0;
            double usableW = Math.Max(1.0, SeekSlider.ActualWidth - pad * 2);
            double ratio = Math.Clamp((pt.X - pad) / usableW, 0.0, 1.0);
            UpdateHoverPreview(pt.X, ratio * _lastValidDurSec);
        }
    }

    private void SeekSlider_PointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_isUserScrubbing)
        {
            _isUserScrubbing = false;
            CommitSeek(SeekSlider.Value);
            if (!_isPointerOverSlider) HidePreviewPopup();
            ResetHudAutoHide();
        }
    }

    private void SeekSlider_PointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (_isUserScrubbing)
        {
            _isUserScrubbing = false;
            CommitSeek(SeekSlider.Value);
            if (!_isPointerOverSlider) HidePreviewPopup();
            ResetHudAutoHide();
        }
    }

    private void SeekSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_isUpdatingSlider || _player == null) return;

        CurrentTimeText.Text = FormatTime(e.NewValue);

        if (_isUserScrubbing)
        {
            if (_lastValidDurSec > 1 && SeekSlider.ActualWidth > 20)
            {
                const double pad = 10.0;
                double usableW = Math.Max(1.0, SeekSlider.ActualWidth - pad * 2);
                double x = pad + Math.Clamp(e.NewValue / _lastValidDurSec, 0.0, 1.0) * usableW;
                UpdateHoverPreview(x, e.NewValue);
            }
            return;
        }

        if (Math.Abs((_isSeeking ? _seekTargetSec : _player.PlaybackSession.Position.TotalSeconds) - e.NewValue) > 0.8)
        {
            _debouncedSeekSec = e.NewValue;
            _seekDebounceTimer.Stop();
            _seekDebounceTimer.Start();
        }
    }

    private async void RootGrid_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (!IsOpen) return;
        switch (e.Key)
        {
            case VirtualKey.Space:
                TogglePlayPause();
                ResetHudAutoHide();
                e.Handled = true;
                break;
            case VirtualKey.Left:
                StepSeek(-10);
                e.Handled = true;
                break;
            case VirtualKey.Right:
                StepSeek(10);
                e.Handled = true;
                break;
            case VirtualKey.F:
                ToggleFullscreen();
                e.Handled = true;
                break;
            case VirtualKey.Escape:
                if (_isFullscreen)
                    ToggleFullscreen();
                else
                    await StopAndCloseAsync();
                e.Handled = true;
                break;
        }
    }

    private void ResetHudAutoHide()
    {
        HudOverlay.Visibility = Visibility.Visible;
        _hudHideTimer.Stop();
        _hudHideTimer.Start();
    }

    private void RootGrid_PointerMoved(object sender, PointerRoutedEventArgs e) => ResetHudAutoHide();

    private void VideoSurface_Tapped(object sender, TappedRoutedEventArgs e)
    {
        TogglePlayPause();
        ResetHudAutoHide();
    }

    private void VideoSurface_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        ToggleFullscreen();
    }

    private void PlayPauseButton_Click(object sender, RoutedEventArgs e) => TogglePlayPause();

    private void TogglePlayPause()
    {
        if (_player == null) return;
        if (_player.PlaybackSession.PlaybackState == MediaPlaybackState.Playing)
        {
            _wasPlayingBeforeSeek = false;
            _player.Pause();
            _ = SaveProgressAsync();
        }
        else
        {
            _wasPlayingBeforeSeek = true;
            _player.Play();
        }
    }

    private void RewindButton_Click(object sender, RoutedEventArgs e) => StepSeek(-10);

    private void ForwardButton_Click(object sender, RoutedEventArgs e) => StepSeek(10);

    private void MuteButton_Click(object sender, RoutedEventArgs e)
    {
        _isMuted = !_isMuted;
        if (_player != null) _player.IsMuted = _isMuted;
        VolumeIcon.Glyph = _isMuted ? "\uE74F" : "\uE767";
    }

    private void VolumeSlider_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_player == null) return;
        _player.Volume = e.NewValue / 100.0;
        if (e.NewValue > 0 && _isMuted)
        {
            _isMuted = false;
            _player.IsMuted = false;
            VolumeIcon.Glyph = "\uE767";
        }
    }

    private void SpeedSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_player == null) return;
        if (SpeedSelector.SelectedItem is ComboBoxItem item &&
            double.TryParse(item.Tag?.ToString(), System.Globalization.CultureInfo.InvariantCulture, out var rate))
        {
            _player.PlaybackSession.PlaybackRate = rate;
        }
    }

    private void FullscreenButton_Click(object sender, RoutedEventArgs e) => ToggleFullscreen();

    private void ToggleFullscreen()
    {
        _isFullscreen = !_isFullscreen;
        UpdateFullscreenVisual();
        FullscreenRequested?.Invoke(_isFullscreen);
    }

    private void UpdateFullscreenVisual()
    {
        FullscreenIcon.Glyph = _isFullscreen ? "\uE73F" : "\uE740";
        FullscreenLabel.Text = _isFullscreen ? "Thu gọn" : "Toàn màn hình";
    }

    private async void BackButton_Click(object sender, RoutedEventArgs e) => await StopAndCloseAsync();

    private static string FormatTime(double sec)
    {
        if (double.IsNaN(sec) || sec < 0) return "0:00";
        var ts = TimeSpan.FromSeconds(sec);
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}"
            : $"{ts.Minutes}:{ts.Seconds:D2}";
    }
}
