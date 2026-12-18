using System.Numerics;
using LixfnetWinUI.Services;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Media.Streaming.Adaptive;
using Windows.UI;

namespace LixfnetWinUI.Views;

public sealed partial class MovieDetailOverlay : UserControl
{
    private const double ModalTargetVolume = 0.65;
    private readonly Random _rng = new();
    private MovieDetail? _detail;
    private int _selectedServerIndex;
    private bool _descExpanded;
    private bool _isSingleEpisodeMovie;
    private List<DownloadRecord> _downloads = new();
    private List<WatchProgressRecord> _watchProgress = new();

    // Native GPU Modal Trailer Player with seamless timestamp handoff & smooth fade cycle
    private MediaPlayer? _modalPlayer;
    private readonly DispatcherTimer _modalCooldownTimer;
    private readonly DispatcherTimer _modalClipDurationTimer;
    private int _modalTrailerSeq;
    private int _modalAudioFadeSeq;
    private int _modalAnimSeq;
    private bool _modalStreamLoaded;
    private bool _modalInCooldown;
    private TimeSpan? _pendingSeekTarget;
    private bool _needsRandomJump;
    private bool _isOpen;

    private sealed class EpisodeRowUiRefs
    {
        public required ProgressBar Bar { get; init; }
        public required TextBlock StatusText { get; init; }
        public required StackPanel ProgressBox { get; init; }
        public required Button DlBtn { get; init; }
        public required Border OfflineBadge { get; init; }
        public required EpisodeServer Server { get; init; }
        public required EpisodeItem Episode { get; init; }
    }

    private readonly Dictionary<string, EpisodeRowUiRefs> _episodeRowRefs = new();

    public event Action<MovieDetail, EpisodeServer, EpisodeItem>? PlayRequested;
    public event Action<StartDownloadRequest>? DownloadRequested;
    public event Action<string>? PauseDownloadRequested;
    public event Action<string>? ResumeDownloadRequested;
    public event Action? Opened;
    public event Action? Closed;

    public MovieDetailOverlay()
    {
        InitializeComponent();
        ModalMuteIcon.Glyph = AppPreferences.MuteIconGlyph;
        AppPreferences.TrailerMutedChanged += OnGlobalTrailerMutedChanged;

        _modalCooldownTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _modalCooldownTimer.Tick += (_, _) =>
        {
            _modalCooldownTimer.Stop();
            _modalInCooldown = false;
            if (_modalPlayer != null && _modalStreamLoaded && _isOpen)
            {
                TriggerNextRandomModalClip();
            }
        };

        _modalClipDurationTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(120) };
        _modalClipDurationTimer.Tick += async (_, _) =>
        {
            _modalClipDurationTimer.Stop();
            _modalInCooldown = true;
            int seqSnap = _modalTrailerSeq;
            ModalVideoHost.Opacity = 0; // Gentle 1.15s fade back to backdrop
            double startVol = _modalPlayer?.Volume ?? ModalTargetVolume;
            await FadeModalVolumeAsync(startVol, 0.0, 1400, seqSnap);
            if (seqSnap != _modalTrailerSeq || !_isOpen) return;
            _modalPlayer?.Pause();
            _modalCooldownTimer.Stop();
            _modalCooldownTimer.Start();
        };
    }

    public bool IsOpen => _isOpen;

    private void OnGlobalTrailerMutedChanged(bool muted)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            ModalMuteIcon.Glyph = AppPreferences.MuteIconGlyph;
            if (_modalPlayer != null)
            {
                _modalPlayer.IsMuted = muted;
                if (!muted && _isOpen && !_modalInCooldown && _modalPlayer.Volume < 0.05)
                {
                    _ = FadeModalVolumeAsync(_modalPlayer.Volume, ModalTargetVolume, 450, _modalTrailerSeq);
                }
            }
        });
    }

    public void DisposePlayer()
    {
        AppPreferences.TrailerMutedChanged -= OnGlobalTrailerMutedChanged;
        StopModalTrailer();
        var p = _modalPlayer;
        _modalPlayer = null;
        if (p != null)
        {
            _ = Task.Run(() => { try { p.Dispose(); } catch { } });
        }
    }

    public async void ShowMovie(
        MovieCard card,
        List<DownloadRecord> currentDownloads,
        List<WatchProgressRecord>? watchProgress = null,
        PreviewHandoffState? handoff = null)
    {
        _downloads = currentDownloads;
        _watchProgress = watchProgress ?? new List<WatchProgressRecord>();
        _selectedServerIndex = 0;
        _descExpanded = false;
        _isSingleEpisodeMovie = false;
        _isOpen = true;
        int animSeq = ++_modalAnimSeq;

        StopModalTrailer();

        // Silky Netflix scale + fade-in open transition!
        RootBackdrop.Visibility = Visibility.Visible;
        RootBackdrop.Opacity = 0;
        ModalCardBorder.Opacity = 0;
        ModalCardBorder.CenterPoint = new Vector3(425f, 320f, 0f);
        ModalCardBorder.Scale = new Vector3(0.94f, 0.94f, 1f);
        DispatcherQueue.TryEnqueue(() =>
        {
            if (animSeq != _modalAnimSeq || !_isOpen) return;
            RootBackdrop.Opacity = 1.0;
            ModalCardBorder.Opacity = 1.0;
            ModalCardBorder.Scale = Vector3.One;
        });

        SingleMovieProgressBox.Visibility = Visibility.Collapsed;
        EpisodesSection.Visibility = Visibility.Collapsed;
        ModalScroller.ChangeView(null, 0, null, disableAnimation: true);
        Opened?.Invoke();

        TitleText.Text = card.Title;
        SubTitleText.Text = card.SubTitle.ToUpperInvariant();
        SubTitleText.Visibility = string.IsNullOrWhiteSpace(card.SubTitle) ? Visibility.Collapsed : Visibility.Visible;
        LogoImg.Visibility = Visibility.Collapsed;
        TitleText.Visibility = Visibility.Visible;
        SetImage(BackdropImg, card.ImageUrl, 960);

        _detail = null;
        PlayPrimaryButton.Visibility = Visibility.Visible;
        DownloadPrimaryButton.Visibility = Visibility.Visible;
        ActorsText.Visibility = Visibility.Collapsed;
        GenresText.Visibility = Visibility.Collapsed;
        AttributesText.Visibility = Visibility.Collapsed;
        DirectorText.Visibility = Visibility.Collapsed;
        ToggleDescBtn.Visibility = Visibility.Collapsed;
        YearText.Text = card.Year > 0 ? card.Year.ToString() : "";
        EpisodeStatusText.Text = "";
        DurationText.Text = "";
        DescriptionText.Text = "";

        MovieDetail? resolvedDetail = handoff?.Detail;
        if (resolvedDetail == null)
        {
            LoadingOverlay.Visibility = Visibility.Visible;
            var res = await RustCoreBridge.GetMovieDetailAsync(card.Slug);
            if (animSeq != _modalAnimSeq || !_isOpen) return;
            LoadingOverlay.Visibility = Visibility.Collapsed;

            if (!res.Ok || res.Data == null)
            {
                PlayPrimaryButton.Visibility = Visibility.Collapsed;
                DownloadPrimaryButton.Visibility = Visibility.Collapsed;
                DescriptionText.MaxLines = 0;
                DescriptionText.Text = res.Error ?? "Phim này hiện chưa có bản phát trên nguồn PhimAPI.";
                return;
            }
            resolvedDetail = res.Data;
        }
        else
        {
            LoadingOverlay.Visibility = Visibility.Collapsed;
        }

        _detail = resolvedDetail;
        PlayPrimaryButton.Visibility = Visibility.Visible;
        BindDetail(_detail);

        // Kick off synchronized native GPU trailer inside the Modal Hero!
        int seq = ++_modalTrailerSeq;
        _ = StartModalTrailerAsync(_detail, handoff, seq);
    }

    public void UpdateDownloads(List<DownloadRecord> downloads)
    {
        _downloads = downloads;
        if (IsOpen && _detail != null)
        {
            RefreshDownloadIndicators();
        }
    }

    public void UpdateWatchProgress(List<WatchProgressRecord> watchProgress)
    {
        _watchProgress = watchProgress;
        if (IsOpen && _detail != null)
        {
            RefreshDownloadIndicators();
        }
    }

    public async void Close()
    {
        if (!_isOpen) return;
        _isOpen = false;
        int animSeq = ++_modalAnimSeq;

        StopModalTrailer();
        RootBackdrop.Opacity = 0;
        ModalCardBorder.Opacity = 0;
        ModalCardBorder.Scale = new Vector3(0.95f, 0.95f, 1f);
        Closed?.Invoke();

        await Task.Delay(210);
        if (animSeq != _modalAnimSeq || _isOpen) return;

        RootBackdrop.Visibility = Visibility.Collapsed;
        _episodeRowRefs.Clear();
        _detail = null;
    }

    // ================= SYNCED NATIVE GPU MODAL TRAILER PLAYER =================

    private void EnsureModalPlayer()
    {
        if (_modalPlayer != null) return;
        _modalPlayer = new MediaPlayer
        {
            AutoPlay = true,
            IsMuted = AppPreferences.IsTrailerMuted,
            IsLoopingEnabled = true,
            Volume = 0.0,
        };
        _modalPlayer.MediaOpened += (sender, _) =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_modalPlayer == null || !_isOpen || _modalInCooldown) return;
                ModalVideoHost.Visibility = Visibility.Visible;
                var dur = sender.PlaybackSession.NaturalDuration.TotalSeconds;
                if (_pendingSeekTarget.HasValue && sender.PlaybackSession.CanSeek)
                {
                    var target = _pendingSeekTarget.Value;
                    _pendingSeekTarget = null;
                    _needsRandomJump = false;
                    if (dur > 10 && target.TotalSeconds > dur - 8)
                    {
                        target = TimeSpan.FromSeconds(Math.Max(0, dur * 0.15));
                    }
                    sender.PlaybackSession.Position = target;
                    _modalPlayer.Play();
                }
                else if (_needsRandomJump && dur > 180 && sender.PlaybackSession.CanSeek)
                {
                    double minStart = Math.Max(85.0, dur * 0.12);
                    double maxStart = Math.Max(minStart + 10.0, Math.Min(dur * 0.42, dur - 140.0));
                    double randomStart = minStart + _rng.NextDouble() * Math.Max(1.0, maxStart - minStart);
                    _needsRandomJump = false;
                    sender.PlaybackSession.Position = TimeSpan.FromSeconds(randomStart);
                    _modalPlayer.Play();
                }
                else
                {
                    _pendingSeekTarget = null;
                    _needsRandomJump = false;
                    RevealModalVideoAndStartTimer();
                }
            });
        };
        _modalPlayer.PlaybackSession.SeekCompleted += (_, _) =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_modalPlayer == null || !_isOpen || _modalInCooldown) return;
                RevealModalVideoAndStartTimer();
            });
        };
        _modalPlayer.PlaybackSession.PlaybackStateChanged += (session, _) =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (_modalPlayer == null || !_isOpen || _modalInCooldown || _pendingSeekTarget.HasValue || _needsRandomJump)
                    return;
                if (session.PlaybackState == MediaPlaybackState.Playing && ModalVideoHost.Opacity < 0.5)
                {
                    RevealModalVideoAndStartTimer();
                }
            });
        };
        ModalVideoPlayer.SetMediaPlayer(_modalPlayer);
    }

    private async Task FadeModalVolumeAsync(double fromVol, double toVol, int durationMs, int seqSnap)
    {
        int fadeSeq = ++_modalAudioFadeSeq;
        if (_modalPlayer == null) return;
        int steps = Math.Max(1, durationMs / 65);
        int delayMs = Math.Max(20, durationMs / steps);
        for (int i = 1; i <= steps; i++)
        {
            await Task.Delay(delayMs);
            if (fadeSeq != _modalAudioFadeSeq || seqSnap != _modalTrailerSeq || _modalPlayer == null) return;
            double t = (double)i / steps;
            double eased = t * t * (3.0 - 2.0 * t);
            _modalPlayer.Volume = Math.Clamp(fromVol + (toVol - fromVol) * eased, 0.0, 1.0);
        }
    }

    private void RevealModalVideoAndStartTimer()
    {
        if (_modalPlayer == null || !_isOpen || _modalInCooldown) return;
        ModalVideoHost.Visibility = Visibility.Visible;
        ModalMuteBtn.Visibility = Visibility.Visible;
        _modalPlayer.Volume = 0.0;
        ModalVideoHost.Opacity = 1.0;
        _modalPlayer.Play();
        _ = FadeModalVolumeAsync(0.0, ModalTargetVolume, 1000, _modalTrailerSeq);
        _modalCooldownTimer.Stop();
        _modalClipDurationTimer.Stop();
        _modalClipDurationTimer.Start();
    }

    private void TriggerNextRandomModalClip()
    {
        if (_modalPlayer == null || !_modalStreamLoaded || !_isOpen) return;
        var session = _modalPlayer.PlaybackSession;
        var dur = session.NaturalDuration.TotalSeconds;
        ModalVideoHost.Visibility = Visibility.Visible;
        ModalVideoHost.Opacity = 0;
        if (dur > 180 && session.CanSeek)
        {
            double minStart = Math.Max(85.0, dur * 0.12);
            double maxStart = Math.Max(minStart + 10.0, Math.Min(dur * 0.42, dur - 140.0));
            double randomStart = minStart + _rng.NextDouble() * Math.Max(1.0, maxStart - minStart);
            session.Position = TimeSpan.FromSeconds(randomStart);
            _modalPlayer.Play();
        }
        else
        {
            RevealModalVideoAndStartTimer();
        }
    }

    private string? ResolveModalPlaybackUrl(MovieDetail detail, PreviewHandoffState? handoff)
    {
        if (!string.IsNullOrWhiteSpace(handoff?.PlaybackUrl))
            return handoff.PlaybackUrl;

        var offlineHit = _downloads.FirstOrDefault(d =>
            d.Status == "completed" &&
            string.Equals(d.MovieSlug, detail.Slug, StringComparison.OrdinalIgnoreCase));
        if (offlineHit != null)
        {
            var localUrl = RustCoreBridge.GetOfflinePlayUrl(offlineHit.Id);
            if (!string.IsNullOrWhiteSpace(localUrl)) return localUrl;
        }

        var m3u8 = detail.Servers.FirstOrDefault()?.Items
            .FirstOrDefault(x => !string.IsNullOrWhiteSpace(x.M3u8Url))?.M3u8Url;
        if (string.IsNullOrWhiteSpace(m3u8)) return null;
        return RustCoreBridge.GetOnlinePlayUrl(m3u8);
    }

    private async Task StartModalTrailerAsync(MovieDetail detail, PreviewHandoffState? handoff, int seq)
    {
        try
        {
            var playUrl = ResolveModalPlaybackUrl(detail, handoff);
            if (string.IsNullOrWhiteSpace(playUrl) || seq != _modalTrailerSeq || !_isOpen) return;

            var uri = new Uri(playUrl);
            var amsRes = await AdaptiveMediaSource.CreateFromUriAsync(uri);
            if (seq != _modalTrailerSeq || !_isOpen) return;

            bool muted = AppPreferences.IsTrailerMuted;
            ModalMuteIcon.Glyph = AppPreferences.MuteIconGlyph;

            EnsureModalPlayer();
            ModalVideoHost.Visibility = Visibility.Visible;
            ModalVideoHost.Opacity = 0;
            _modalInCooldown = false;
            _modalClipDurationTimer.Stop();
            _modalCooldownTimer.Stop();

            if (handoff != null && handoff.HasVideoPlaying && handoff.Position.TotalSeconds > 1.0)
            {
                // Seamless exact timestamp continuation from Card Hover or Hero Banner!
                _pendingSeekTarget = handoff.Position;
                _needsRandomJump = false;
            }
            else
            {
                _pendingSeekTarget = null;
                _needsRandomJump = true;
            }

            _modalPlayer!.IsMuted = muted;
            _modalPlayer.Volume = 0.0;
            if (amsRes.Status == AdaptiveMediaSourceCreationStatus.Success && amsRes.MediaSource != null)
            {
                amsRes.MediaSource.InboundBitsPerSecondWindow = TimeSpan.FromSeconds(2);
                _modalPlayer.Source = MediaSource.CreateFromAdaptiveMediaSource(amsRes.MediaSource);
            }
            else
            {
                _modalPlayer.Source = MediaSource.CreateFromUri(uri);
            }
            _modalStreamLoaded = true;
            _modalPlayer.Play();
        }
        catch { }
    }

    private void StopModalTrailer()
    {
        _modalTrailerSeq++;
        _modalAudioFadeSeq++;
        _modalStreamLoaded = false;
        _modalInCooldown = false;
        _pendingSeekTarget = null;
        _needsRandomJump = false;
        _modalClipDurationTimer.Stop();
        _modalCooldownTimer.Stop();
        ModalVideoHost.Opacity = 0;
        ModalVideoHost.Visibility = Visibility.Collapsed;
        ModalMuteBtn.Visibility = Visibility.Collapsed;
        _modalPlayer?.Pause();
    }

    private void ModalMuteBtn_Click(object sender, RoutedEventArgs e)
    {
        AppPreferences.ToggleTrailerMuted();
    }

    private void BindDetail(MovieDetail d)
    {
        TitleText.Text = d.Title;
        SubTitleText.Text = d.SubTitle.ToUpperInvariant();
        SubTitleText.Visibility = string.IsNullOrWhiteSpace(d.SubTitle) ? Visibility.Collapsed : Visibility.Visible;

        if (!string.IsNullOrWhiteSpace(d.LogoUrl))
        {
            SetImage(LogoImg, d.LogoUrl, 420);
            LogoImg.Visibility = Visibility.Visible;
            TitleText.Visibility = Visibility.Collapsed;
        }
        else
        {
            LogoImg.Visibility = Visibility.Collapsed;
            TitleText.Visibility = Visibility.Visible;
        }

        SetImage(BackdropImg, !string.IsNullOrWhiteSpace(d.BackdropUrl) ? d.BackdropUrl : d.PosterUrl, 1080);

        var scorePct = d.Rating > 0 ? Math.Min(99, Math.Max(75, (int)Math.Round(d.Rating * 10 + 4))) : 95;
        MatchScoreText.Text = $"{scorePct}% Phù hợp";
        YearText.Text = d.Year > 0 ? d.Year.ToString() : "Mới";
        AgeBadgeText.Text = d.Genres.Any(g => g.Contains("Kinh Dị", StringComparison.OrdinalIgnoreCase)) ? "T18" : "T16";

        EpisodeStatusText.Text = !string.IsNullOrWhiteSpace(d.EpisodeCurrent) ? d.EpisodeCurrent : "Full";
        DurationText.Text = d.Duration;
        DurationText.Visibility = string.IsNullOrWhiteSpace(d.Duration) ? Visibility.Collapsed : Visibility.Visible;

        QualityTagText.Text = string.IsNullOrWhiteSpace(d.Quality) ? "HD" : d.Quality;
        LangTagText.Text = string.IsNullOrWhiteSpace(d.Lang) ? "Vietsub" : d.Lang;

        var desc = string.IsNullOrWhiteSpace(d.Description)
            ? "Nội dung phim đang được cập nhật."
            : d.Description.Trim();
        DescriptionText.Text = desc;
        _descExpanded = false;
        DescriptionText.MaxLines = 3;
        ToggleDescText.Text = "Xem thêm ⌄";
        ToggleDescBtn.Visibility = desc.Length > 175 ? Visibility.Visible : Visibility.Collapsed;

        // Right metadata column: muted gray label + bright white value (exact Netflix web style!)
        SetLabeledMetadata(ActorsText, "Diễn viên: ", string.Join(", ", d.Actors.Take(10)));
        SetLabeledMetadata(GenresText, "Thể loại: ", string.Join(", ", d.Genres));

        var attrParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(d.Lang)) attrParts.Add(d.Lang);
        if (!string.IsNullOrWhiteSpace(d.Quality)) attrParts.Add(d.Quality);
        if (!string.IsNullOrWhiteSpace(d.Country)) attrParts.Add(d.Country);
        SetLabeledMetadata(AttributesText, "Thuộc tính: ", string.Join(", ", attrParts));
        SetLabeledMetadata(DirectorText, "Đạo diễn: ", string.Join(", ", d.Directors));

        // Detect single 1-episode movie (1 server & <= 1 episode) -> hide redundant Episodes section!
        _isSingleEpisodeMovie = d.Servers.Count == 1 && d.Servers[0].Items.Count <= 1;

        RenderServersAndEpisodes();
    }

    private static void SetLabeledMetadata(TextBlock tb, string label, string value)
    {
        tb.Inlines.Clear();
        if (string.IsNullOrWhiteSpace(value))
        {
            tb.Visibility = Visibility.Collapsed;
            return;
        }
        tb.Visibility = Visibility.Visible;
        tb.Inlines.Add(new Run
        {
            Text = label,
            Foreground = new SolidColorBrush(Color.FromArgb(255, 119, 119, 119)),
        });
        tb.Inlines.Add(new Run
        {
            Text = value,
            Foreground = new SolidColorBrush(Color.FromArgb(255, 229, 229, 229)),
        });
    }

    private DownloadRecord? FindDownloadFor(string slug, string episodeDisplayName, string serverName)
    {
        return _downloads.FirstOrDefault(d =>
            string.Equals(d.MovieSlug, slug, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(d.EpisodeName, episodeDisplayName, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(d.ServerName, serverName, StringComparison.OrdinalIgnoreCase));
    }

    private void RenderServersAndEpisodes()
    {
        ServerTabsPanel.Children.Clear();
        EpisodesListPanel.Children.Clear();
        _episodeRowRefs.Clear();

        if (_detail == null || _detail.Servers.Count == 0 || _isSingleEpisodeMovie)
        {
            EpisodesSection.Visibility = Visibility.Collapsed;
            RefreshDownloadIndicators();
            return;
        }

        EpisodesSection.Visibility = Visibility.Visible;
        if (_selectedServerIndex >= _detail.Servers.Count) _selectedServerIndex = 0;

        for (int i = 0; i < _detail.Servers.Count; i++)
        {
            int idx = i;
            var srv = _detail.Servers[i];
            bool active = idx == _selectedServerIndex;
            var btn = new Button
            {
                Content = srv.ServerName,
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(12, 5, 12, 5),
                FontSize = 11.5,
                FontWeight = active ? FontWeights.Bold : FontWeights.Normal,
                Background = new SolidColorBrush(active ? Color.FromArgb(255, 229, 9, 20) : Color.FromArgb(255, 38, 38, 38)),
                Foreground = new SolidColorBrush(active ? Colors.White : Color.FromArgb(255, 195, 195, 195)),
                BorderThickness = new Thickness(0),
            };
            btn.Click += (_, _) =>
            {
                _selectedServerIndex = idx;
                RenderServersAndEpisodes();
            };
            ServerTabsPanel.Children.Add(btn);
        }

        var activeServer = _detail.Servers[_selectedServerIndex];
        EpisodeCountPillText.Text = $"{activeServer.Items.Count} tập";
        ServerHeaderStatusText.Text = !string.IsNullOrWhiteSpace(_detail.EpisodeCurrent) ? _detail.EpisodeCurrent : "";

        string thumbUrl = !string.IsNullOrWhiteSpace(_detail.BackdropUrl) ? _detail.BackdropUrl : _detail.PosterUrl;

        for (int i = 0; i < activeServer.Items.Count; i++)
        {
            int epNum = i + 1;
            var ep = activeServer.Items[i];

            var rowContainer = new Border
            {
                Background = new SolidColorBrush(Colors.Transparent),
                BorderBrush = new SolidColorBrush(Color.FromArgb(255, 38, 38, 38)),
                BorderThickness = new Thickness(0, 0, 0, 1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 12, 10, 12),
            };
            rowContainer.PointerEntered += (_, _) =>
                rowContainer.Background = new SolidColorBrush(Color.FromArgb(255, 35, 35, 38));
            rowContainer.PointerExited += (_, _) =>
                rowContainer.Background = new SolidColorBrush(Colors.Transparent);

            var rowGrid = new Grid { ColumnSpacing = 14 };
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            // Col 0: Episode Index
            var idxTxt = new TextBlock
            {
                Text = epNum.ToString(),
                FontSize = 17,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 179, 179, 179)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(idxTxt, 0);
            rowGrid.Children.Add(idxTxt);

            // Col 1: 16:9 Netflix Episode Thumbnail + Play Overlay + Offline Badge
            var thumbBorder = new Border
            {
                Width = 116,
                Height = 66,
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Color.FromArgb(255, 28, 28, 32)),
            };
            var thumbGrid = new Grid();
            var thumbImg = new Image { Stretch = Stretch.UniformToFill };
            string epThumb = !string.IsNullOrWhiteSpace(ep.StillUrl) ? ep.StillUrl : thumbUrl;
            SetImage(thumbImg, epThumb, 240);
            thumbGrid.Children.Add(thumbImg);

            // Subtle dark scrim + circular play icon
            thumbGrid.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(75, 0, 0, 0)),
                Child = new Border
                {
                    Width = 30,
                    Height = 30,
                    CornerRadius = new CornerRadius(15),
                    Background = new SolidColorBrush(Color.FromArgb(180, 18, 18, 22)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(180, 255, 255, 255)),
                    BorderThickness = new Thickness(1),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new FontIcon
                    {
                        Glyph = "\uE768",
                        FontSize = 11,
                        Foreground = new SolidColorBrush(Colors.White),
                    },
                },
            });

            // Green checkmark badge when episode is downloaded offline (matches web Watched/Downloaded dot)
            var offlineBadge = new Border
            {
                Width = 18,
                Height = 18,
                CornerRadius = new CornerRadius(9),
                Background = new SolidColorBrush(Color.FromArgb(255, 22, 163, 74)),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(4),
                Visibility = Visibility.Collapsed,
                Child = new FontIcon
                {
                    Glyph = "\uE73E",
                    FontSize = 10,
                    Foreground = new SolidColorBrush(Colors.White),
                },
            };
            thumbGrid.Children.Add(offlineBadge);
            thumbBorder.Child = thumbGrid;
            Grid.SetColumn(thumbBorder, 1);
            rowGrid.Children.Add(thumbBorder);

            // Col 2: Episode Title + Duration + Optional Compact Progress Bar (ONLY when downloading/paused!)
            var infoStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 5 };
            var titleLine = new Grid();
            titleLine.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            titleLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            string epHeading = !string.IsNullOrWhiteSpace(ep.EpisodeTitle)
                ? $"{ep.DisplayName} — {ep.EpisodeTitle}"
                : ep.DisplayName;
            var epTitle = new TextBlock
            {
                Text = epHeading,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Colors.White),
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            Grid.SetColumn(epTitle, 0);
            titleLine.Children.Add(epTitle);

            string? epDurLabel = ep.FormattedDuration;
            if (string.IsNullOrWhiteSpace(epDurLabel) && !string.IsNullOrWhiteSpace(_detail.Duration))
            {
                epDurLabel = _detail.Duration;
            }
            if (!string.IsNullOrWhiteSpace(epDurLabel))
            {
                var durTxt = new TextBlock
                {
                    Text = epDurLabel,
                    FontSize = 12,
                    Foreground = new SolidColorBrush(Color.FromArgb(255, 163, 163, 163)),
                    Margin = new Thickness(10, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                Grid.SetColumn(durTxt, 1);
                titleLine.Children.Add(durTxt);
            }
            infoStack.Children.Add(titleLine);

            // Progress bar inside episode row — ONLY visible while actively downloading/paused/failed!
            var progBar = new ProgressBar
            {
                Minimum = 0,
                Maximum = 100,
                Value = 0,
                Height = 4,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 229, 9, 20)),
            };
            var statusTxt = new TextBlock
            {
                FontSize = 11,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 180, 180, 188)),
            };
            var progBox = new StackPanel
            {
                Spacing = 3,
                Visibility = Visibility.Collapsed,
                Children = { progBar, statusTxt },
            };
            infoStack.Children.Add(progBox);

            Grid.SetColumn(infoStack, 2);
            rowGrid.Children.Add(infoStack);

            // Col 3: Compact Download Icon Button
            Button? dlBtn = null;
            if (!string.IsNullOrWhiteSpace(ep.M3u8Url))
            {
                dlBtn = new Button
                {
                    Content = new FontIcon { Glyph = "\uE896", FontSize = 14 },
                    Width = 38,
                    Height = 38,
                    CornerRadius = new CornerRadius(19),
                    Background = new SolidColorBrush(Color.FromArgb(255, 36, 36, 40)),
                    BorderBrush = new SolidColorBrush(Color.FromArgb(70, 255, 255, 255)),
                    BorderThickness = new Thickness(1),
                    Foreground = new SolidColorBrush(Colors.White),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                ToolTipService.SetToolTip(dlBtn, "Tải tập này xem Offline");
                dlBtn.Click += (_, _) => HandleEpisodeDownloadButtonClick(activeServer, ep);
                Grid.SetColumn(dlBtn, 3);
                rowGrid.Children.Add(dlBtn);
            }

            // Clicking anywhere on the episode row plays it immediately!
            rowContainer.Tapped += (_, e) =>
            {
                // Ignore taps bubbling from the download button itself
                if (dlBtn != null && e.OriginalSource is DependencyObject src && IsDescendantOf(src, dlBtn))
                    return;
                if (_detail != null) PlayRequested?.Invoke(_detail, activeServer, ep);
            };

            if (dlBtn != null)
            {
                var key = $"{activeServer.ServerName}||{ep.DisplayName}";
                _episodeRowRefs[key] = new EpisodeRowUiRefs
                {
                    Bar = progBar,
                    StatusText = statusTxt,
                    ProgressBox = progBox,
                    DlBtn = dlBtn,
                    OfflineBadge = offlineBadge,
                    Server = activeServer,
                    Episode = ep,
                };
            }

            rowContainer.Child = rowGrid;
            EpisodesListPanel.Children.Add(rowContainer);
        }

        RefreshDownloadIndicators();
    }

    private void RefreshDownloadIndicators()
    {
        if (_detail == null) return;

        // 1. Update Series Episode Rows (compact, zero duplication!)
        foreach (var kv in _episodeRowRefs)
        {
            var r = kv.Value;
            var dl = FindDownloadFor(_detail.Slug, r.Episode.DisplayName, r.Server.ServerName);

            if (dl == null)
            {
                r.ProgressBox.Visibility = Visibility.Collapsed;
                r.OfflineBadge.Visibility = Visibility.Collapsed;
                r.DlBtn.Width = 38;
                r.DlBtn.Content = new FontIcon { Glyph = "\uE896", FontSize = 14 };
                r.DlBtn.Background = new SolidColorBrush(Color.FromArgb(255, 36, 36, 40));
                r.DlBtn.BorderBrush = new SolidColorBrush(Color.FromArgb(70, 255, 255, 255));
                r.DlBtn.IsEnabled = true;
                ToolTipService.SetToolTip(r.DlBtn, "Tải tập này xem Offline");
            }
            else if (dl.Status == "completed")
            {
                // Completed -> hide progress bar, just show clean green checkmark!
                r.ProgressBox.Visibility = Visibility.Collapsed;
                r.OfflineBadge.Visibility = Visibility.Visible;
                r.DlBtn.Width = 38;
                r.DlBtn.Content = new FontIcon { Glyph = "\uE73E", FontSize = 14 };
                r.DlBtn.Background = new SolidColorBrush(Color.FromArgb(255, 20, 83, 45));
                r.DlBtn.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 34, 197, 94));
                r.DlBtn.IsEnabled = false;
                ToolTipService.SetToolTip(r.DlBtn, $"Đã tải Offline ({dl.SizeFormatted})");
            }
            else if (dl.Status == "downloading" || dl.Status == "queued")
            {
                r.ProgressBox.Visibility = Visibility.Visible;
                r.OfflineBadge.Visibility = Visibility.Collapsed;
                r.Bar.IsIndeterminate = dl.TotalSegments == 0;
                r.Bar.Value = dl.ProgressPercent;
                r.Bar.Foreground = new SolidColorBrush(Color.FromArgb(255, 229, 9, 20));
                r.StatusText.Text = dl.TotalSegments == 0
                    ? "Đang chuẩn bị tải..."
                    : $"{dl.ProgressPercent:F0}% • {dl.SizeFormatted}" + (dl.SpeedBytesPerSec > 0 ? $" • {dl.SpeedFormatted}" : "");

                r.DlBtn.Width = 38;
                r.DlBtn.Content = new FontIcon { Glyph = "\uE769", FontSize = 13 };
                r.DlBtn.Background = new SolidColorBrush(Color.FromArgb(255, 153, 27, 27));
                r.DlBtn.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 239, 68, 68));
                r.DlBtn.IsEnabled = true;
                ToolTipService.SetToolTip(r.DlBtn, "Tạm dừng tải");
            }
            else
            {
                r.ProgressBox.Visibility = Visibility.Visible;
                r.OfflineBadge.Visibility = Visibility.Collapsed;
                r.Bar.IsIndeterminate = false;
                r.Bar.Value = dl.ProgressPercent;
                r.Bar.Foreground = new SolidColorBrush(Color.FromArgb(255, 245, 158, 11));
                r.StatusText.Text = dl.Status == "failed" ? "Tải lỗi — bấm ▶ để thử lại" : $"Tạm dừng {dl.ProgressPercent:F0}%";

                r.DlBtn.Width = 38;
                r.DlBtn.Content = new FontIcon { Glyph = "\uE768", FontSize = 13 };
                r.DlBtn.Background = new SolidColorBrush(Color.FromArgb(255, 180, 83, 9));
                r.DlBtn.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 245, 158, 11));
                r.DlBtn.IsEnabled = true;
                ToolTipService.SetToolTip(r.DlBtn, "Tiếp tục tải");
            }
        }

        // 2. Update Hero Action Row (For series: NEVER show duplicate Hero progress bar!)
        if (_detail.Servers.Count > 0 && _selectedServerIndex < _detail.Servers.Count)
        {
            var srv = _detail.Servers[_selectedServerIndex];
            var firstEp = srv.Items.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x.M3u8Url));
            var dl = firstEp != null ? FindDownloadFor(_detail.Slug, firstEp.DisplayName, srv.ServerName) : null;

            var savedWp = _watchProgress.FirstOrDefault(w =>
                string.Equals(w.MovieSlug, _detail.Slug, StringComparison.OrdinalIgnoreCase) &&
                w.CurrentTimeSec >= 5 && w.ProgressPercent < 97);
            if (savedWp != null)
            {
                var ts = TimeSpan.FromSeconds(savedWp.CurrentTimeSec);
                string timeLabel = ts.TotalHours >= 1
                    ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}"
                    : $"{ts.Minutes}:{ts.Seconds:D2}";
                PlayPrimaryText.Text = $"Tiếp tục ({timeLabel})";
            }
            else
            {
                PlayPrimaryText.Text = dl?.Status == "completed" ? "Xem Offline" : "Phát";
            }

            if (!_isSingleEpisodeMovie)
            {
                // Multi-episode series: keep Hero clean, show progress ONLY inside the episode row!
                SingleMovieProgressBox.Visibility = Visibility.Collapsed;
                DownloadPrimaryButton.Visibility = Visibility.Collapsed;
                return;
            }

            // Single 1-episode movie (like Phí Phòng): show compact Download pill + ONE sleek inline bar right beside it!
            DownloadPrimaryButton.Visibility = Visibility.Visible;
            if (dl == null)
            {
                DownloadPrimaryIcon.Glyph = "\uE896";
                DownloadPrimaryText.Text = "Tải Offline";
                DownloadPrimaryButton.Background = new SolidColorBrush(Color.FromArgb(255, 42, 42, 46));
                DownloadPrimaryButton.BorderBrush = new SolidColorBrush(Color.FromArgb(90, 255, 255, 255));
                SingleMovieProgressBox.Visibility = Visibility.Collapsed;
            }
            else if (dl.Status == "completed")
            {
                DownloadPrimaryIcon.Glyph = "\uE73E";
                DownloadPrimaryText.Text = $"Đã tải ({dl.SizeFormatted})";
                DownloadPrimaryButton.Background = new SolidColorBrush(Color.FromArgb(255, 20, 83, 45));
                DownloadPrimaryButton.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 34, 197, 94));
                SingleMovieProgressBox.Visibility = Visibility.Collapsed;
            }
            else if (dl.Status == "downloading" || dl.Status == "queued")
            {
                DownloadPrimaryIcon.Glyph = "\uE769";
                DownloadPrimaryText.Text = "Tạm dừng";
                DownloadPrimaryButton.Background = new SolidColorBrush(Color.FromArgb(255, 153, 27, 27));
                DownloadPrimaryButton.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 239, 68, 68));

                SingleMovieProgressBox.Visibility = Visibility.Visible;
                SingleMovieProgressBar.IsIndeterminate = dl.TotalSegments == 0;
                SingleMovieProgressBar.Value = dl.ProgressPercent;
                SingleMovieProgressBar.Foreground = new SolidColorBrush(Color.FromArgb(255, 229, 9, 20));
                SingleMovieProgressText.Text = dl.TotalSegments == 0
                    ? "Đang chuẩn bị..."
                    : $"{dl.ProgressPercent:F0}%" + (dl.SpeedBytesPerSec > 0 ? $" • {dl.SpeedFormatted}" : $" • {dl.SizeFormatted}");
            }
            else
            {
                DownloadPrimaryIcon.Glyph = "\uE768";
                DownloadPrimaryText.Text = dl.Status == "failed" ? "Thử lại" : "Tiếp tục";
                DownloadPrimaryButton.Background = new SolidColorBrush(Color.FromArgb(255, 180, 83, 9));
                DownloadPrimaryButton.BorderBrush = new SolidColorBrush(Color.FromArgb(255, 245, 158, 11));

                SingleMovieProgressBox.Visibility = Visibility.Visible;
                SingleMovieProgressBar.IsIndeterminate = false;
                SingleMovieProgressBar.Value = dl.ProgressPercent;
                SingleMovieProgressBar.Foreground = new SolidColorBrush(Color.FromArgb(255, 245, 158, 11));
                SingleMovieProgressText.Text = $"Tạm dừng {dl.ProgressPercent:F0}%";
            }
        }
    }

    private void ToggleDescBtn_Click(object sender, RoutedEventArgs e)
    {
        _descExpanded = !_descExpanded;
        DescriptionText.MaxLines = _descExpanded ? 0 : 3;
        ToggleDescText.Text = _descExpanded ? "Thu gọn ⌃" : "Xem thêm ⌄";
    }

    private void HandleEpisodeDownloadButtonClick(EpisodeServer srv, EpisodeItem ep)
    {
        if (_detail == null || string.IsNullOrWhiteSpace(ep.M3u8Url)) return;

        var existing = FindDownloadFor(_detail.Slug, ep.DisplayName, srv.ServerName);
        if (existing != null)
        {
            if (existing.Status == "downloading" || existing.Status == "queued")
            {
                PauseDownloadRequested?.Invoke(existing.Id);
                return;
            }
            if (existing.Status == "paused" || existing.Status == "failed")
            {
                ResumeDownloadRequested?.Invoke(existing.Id);
                return;
            }
            if (existing.Status == "completed") return;
        }

        DownloadRequested?.Invoke(new StartDownloadRequest
        {
            MovieSlug = _detail.Slug,
            MovieTitle = _detail.Title,
            SubTitle = _detail.SubTitle,
            EpisodeName = ep.DisplayName,
            ServerName = srv.ServerName,
            PosterUrl = !string.IsNullOrWhiteSpace(_detail.PosterUrl) ? _detail.PosterUrl : _detail.BackdropUrl,
            M3u8Url = ep.M3u8Url,
        });
    }

    private void PlayPrimaryButton_Click(object sender, RoutedEventArgs e)
    {
        if (_detail == null || _detail.Servers.Count == 0) return;
        var srv = _detail.Servers[_selectedServerIndex];
        var ep = srv.Items.FirstOrDefault();
        if (ep != null) PlayRequested?.Invoke(_detail, srv, ep);
    }

    private void DownloadPrimaryButton_Click(object sender, RoutedEventArgs e)
    {
        if (_detail == null || _detail.Servers.Count == 0) return;
        var srv = _detail.Servers[_selectedServerIndex];
        var ep = srv.Items.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x.M3u8Url));
        if (ep != null) HandleEpisodeDownloadButtonClick(srv, ep);
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void RootBackdrop_PointerPressed(object sender, PointerRoutedEventArgs e) => Close();

    private void Card_PointerPressed(object sender, PointerRoutedEventArgs e) => e.Handled = true;

    private static bool IsDescendantOf(DependencyObject node, DependencyObject ancestor)
    {
        var current = node;
        while (current != null)
        {
            if (ReferenceEquals(current, ancestor)) return true;
            current = VisualTreeHelper.GetParent(current);
        }
        return false;
    }

    private static void SetImage(Image target, string? url, int decodeWidth)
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
