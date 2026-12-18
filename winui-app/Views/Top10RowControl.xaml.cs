using System.Numerics;
using LixfnetWinUI.Services;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.UI;

namespace LixfnetWinUI.Views;

public sealed partial class Top10RowControl : UserControl
{
    private const double SlotWidth = 228;
    private const double SlotSpacing = 10;

    private static readonly SolidColorBrush HoverPosterBorder = new(Color.FromArgb(165, 255, 255, 255));
    private static readonly SolidColorBrush NormalPosterBorder = new(Color.FromArgb(35, 255, 255, 255));

    private double _offset;
    private double _lastViewportW;
    private int _itemCount;
    private bool _isHovered;

    public event Action<MovieCard>? MovieSelected;
    public event Action<MovieCard, FrameworkElement>? MovieHoverEntered;
    public event Action<MovieCard>? MovieHoverExited;

    public Top10RowControl()
    {
        InitializeComponent();
    }

    public void SetData(string title, IList<MovieCard> movies)
    {
        RowTitleText.Text = title;
        CardsStrip.Children.Clear();
        _offset = 0;
        _itemCount = movies.Count;
        CardsStrip.Translation = Vector3.Zero;

        for (int i = 0; i < movies.Count; i++)
        {
            var m = movies[i];
            int rank = m.Rank ?? (i + 1);
            CardsStrip.Children.Add(BuildTop10Slot(m, rank));
        }

        UpdateArrows();
    }

    private UIElement BuildTop10Slot(MovieCard movie, int rank)
    {
        var slot = new Grid
        {
            Width = SlotWidth,
            Height = 226,
            Background = new SolidColorBrush(Colors.Transparent),
        };

        // Giant Netflix-style rank numeral tucked behind the left side of the portrait poster!
        // Layered subtle shadow + bold metallic gray number matching web Top 10!
        double numFontSize = rank >= 10 ? 128 : 154;
        var rankOutline = new TextBlock
        {
            Text = rank.ToString(),
            FontSize = numFontSize,
            FontWeight = FontWeights.Black,
            CharacterSpacing = rank >= 10 ? -90 : -40,
            Foreground = new SolidColorBrush(Color.FromArgb(255, 78, 78, 88)),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(rank >= 10 ? -6 : 4, 0, 0, -14),
            IsHitTestVisible = false,
        };
        var rankInner = new TextBlock
        {
            Text = rank.ToString(),
            FontSize = numFontSize,
            FontWeight = FontWeights.Black,
            CharacterSpacing = rank >= 10 ? -90 : -40,
            Foreground = new SolidColorBrush(Color.FromArgb(255, 24, 24, 28)),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(rank >= 10 ? -4 : 6, 0, 0, -12),
            IsHitTestVisible = false,
        };
        slot.Children.Add(rankOutline);
        slot.Children.Add(rankInner);

        // Portrait 2:3 Poster Card (overlapping the right edge of the big numeral)
        var posterCard = new Border
        {
            Width = 148,
            Height = 220,
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Color.FromArgb(255, 28, 28, 34)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(35, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            CenterPoint = new Vector3(74f, 110f, 0f),
            ScaleTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(160) },
        };

        var cardGrid = new Grid();
        var img = new Image { Stretch = Stretch.UniformToFill };
        var url = movie.PortraitImageUrl;
        if (!string.IsNullOrWhiteSpace(url) && Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            img.Source = new BitmapImage(uri)
            {
                DecodePixelType = DecodePixelType.Logical,
                DecodePixelWidth = 220,
            };
        }
        cardGrid.Children.Add(img);

        // Bottom dark gradient scrim for crisp uppercase title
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
                    new GradientStop { Color = Color.FromArgb(25, 0, 0, 0), Offset = 0.52 },
                    new GradientStop { Color = Color.FromArgb(215, 8, 8, 12), Offset = 0.86 },
                    new GradientStop { Color = Color.FromArgb(245, 8, 8, 12), Offset = 1.0 },
                },
            },
        };
        cardGrid.Children.Add(scrim);

        // Top-Left Platform / TOP 10 Badge (matches Screenshot 3!)
        cardGrid.Children.Add(BuildPlatformBadge(movie.Platform));

        // Optional red TẬP MỚI ribbon if ongoing series
        if (movie.HasRibbon)
        {
            cardGrid.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(240, 229, 9, 20)),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(6, 2, 6, 2),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 8, 8, 0),
                Child = new TextBlock
                {
                    Text = movie.Ribbon,
                    FontSize = 9,
                    FontWeight = FontWeights.ExtraBold,
                    Foreground = new SolidColorBrush(Colors.White),
                },
            });
        }

        // Bottom Title Overlay
        var titleBlock = new TextBlock
        {
            Text = movie.TitleUpper,
            FontSize = 11.5,
            FontWeight = FontWeights.ExtraBold,
            Foreground = new SolidColorBrush(Colors.White),
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(8, 0, 8, 8),
        };
        cardGrid.Children.Add(titleBlock);

        posterCard.Child = cardGrid;
        slot.Children.Add(posterCard);

        slot.PointerEntered += (_, _) =>
        {
            posterCard.Scale = new Vector3(1.045f, 1.045f, 1f);
            posterCard.BorderBrush = HoverPosterBorder;
            Canvas.SetZIndex(slot, 10);
            MovieHoverEntered?.Invoke(movie, posterCard);
        };
        slot.PointerExited += (_, _) =>
        {
            posterCard.Scale = Vector3.One;
            posterCard.BorderBrush = NormalPosterBorder;
            Canvas.SetZIndex(slot, 0);
            MovieHoverExited?.Invoke(movie);
        };
        slot.Tapped += (_, _) => MovieSelected?.Invoke(movie);

        return slot;
    }

    private static UIElement BuildPlatformBadge(string? platform)
    {
        if (platform == "apple" || platform == "hbo" || platform == "disney")
        {
            string label = platform switch
            {
                "apple" => "tv+ TOP 10",
                "hbo" => "HBO TOP 10",
                _ => "Disney+ TOP 10",
            };
            var bg = platform == "disney"
                ? Color.FromArgb(235, 17, 60, 207)
                : Color.FromArgb(225, 16, 16, 20);
            return new Border
            {
                Background = new SolidColorBrush(bg),
                BorderBrush = new SolidColorBrush(Color.FromArgb(65, 255, 255, 255)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 2, 6, 2),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(7, 7, 0, 0),
                Child = new TextBlock
                {
                    Text = label,
                    FontSize = 9,
                    FontWeight = FontWeights.ExtraBold,
                    Foreground = new SolidColorBrush(Colors.White),
                },
            };
        }

        // Netflix Iconic Crimson Square "TOP 10" Badge
        return new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(245, 229, 9, 20)),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(4, 2, 4, 2),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(7, 7, 0, 0),
            Child = new StackPanel
            {
                Spacing = -2,
                Children =
                {
                    new TextBlock
                    {
                        Text = "TOP",
                        FontSize = 7.5,
                        FontWeight = FontWeights.Black,
                        Foreground = new SolidColorBrush(Colors.White),
                        HorizontalAlignment = HorizontalAlignment.Center,
                    },
                    new TextBlock
                    {
                        Text = "10",
                        FontSize = 11,
                        FontWeight = FontWeights.Black,
                        Foreground = new SolidColorBrush(Colors.White),
                        HorizontalAlignment = HorizontalAlignment.Center,
                    },
                },
            },
        };
    }

    private double TotalContentWidth =>
        _itemCount <= 0 ? 0 : (_itemCount * SlotWidth) + ((_itemCount - 1) * SlotSpacing);

    private double MaxScrollOffset =>
        Math.Max(0, TotalContentWidth - ViewportGrid.ActualWidth);

    private void ViewportGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (Math.Abs(e.NewSize.Width - _lastViewportW) < 2.0) return;
        _lastViewportW = e.NewSize.Width;
        ViewportClip.Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height);
        if (_offset > MaxScrollOffset)
        {
            _offset = MaxScrollOffset;
            CardsStrip.Translation = new Vector3((float)-_offset, 0, 0);
        }
        UpdateArrows();
    }

    private void Carousel_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        _isHovered = true;
        UpdateArrows();
    }

    private void Carousel_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        _isHovered = false;
        UpdateArrows();
    }

    private void UpdateArrows()
    {
        double maxOffset = MaxScrollOffset;
        bool canLeft = _offset > 4;
        bool canRight = maxOffset > 4 && _offset < maxOffset - 4;

        ScrollLeftBtn.Opacity = canLeft ? (_isHovered ? 1.0 : 0.72) : 0.0;
        ScrollLeftBtn.IsHitTestVisible = canLeft;

        ScrollRightBtn.Opacity = canRight ? (_isHovered ? 1.0 : 0.78) : 0.0;
        ScrollRightBtn.IsHitTestVisible = canRight;
    }

    private void ScrollLeftBtn_Click(object sender, RoutedEventArgs e)
    {
        double step = Math.Max(SlotWidth + SlotSpacing, Math.Floor(ViewportGrid.ActualWidth / (SlotWidth + SlotSpacing)) * (SlotWidth + SlotSpacing));
        _offset = Math.Max(0, _offset - step);
        CardsStrip.Translation = new Vector3((float)-_offset, 0, 0);
        UpdateArrows();
    }

    private void ScrollRightBtn_Click(object sender, RoutedEventArgs e)
    {
        double step = Math.Max(SlotWidth + SlotSpacing, Math.Floor(ViewportGrid.ActualWidth / (SlotWidth + SlotSpacing)) * (SlotWidth + SlotSpacing));
        _offset = Math.Min(MaxScrollOffset, _offset + step);
        CardsStrip.Translation = new Vector3((float)-_offset, 0, 0);
        UpdateArrows();
    }
}
