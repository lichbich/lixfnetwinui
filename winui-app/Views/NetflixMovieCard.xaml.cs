using System.Numerics;
using LixfnetWinUI.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.UI;

namespace LixfnetWinUI.Views;

public sealed partial class NetflixMovieCard : UserControl
{
    public static readonly DependencyProperty MovieProperty =
        DependencyProperty.Register(
            nameof(Movie),
            typeof(MovieCard),
            typeof(NetflixMovieCard),
            new PropertyMetadata(null, OnMovieChanged));

    public MovieCard? Movie
    {
        get => (MovieCard?)GetValue(MovieProperty);
        set => SetValue(MovieProperty, value);
    }

    public event Action<MovieCard>? CardClicked;
    public event Action<MovieCard, FrameworkElement>? CardHoverEntered;
    public event Action<MovieCard>? CardHoverExited;

    private string? _loadedUrl;

    public NetflixMovieCard()
    {
        InitializeComponent();
        DataContextChanged += (_, args) =>
        {
            if (args.NewValue is MovieCard m)
            {
                Movie = m;
            }
        };
    }

    private static void OnMovieChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is NetflixMovieCard card)
        {
            card.BindMovie(e.NewValue as MovieCard);
        }
    }

    private void BindMovie(MovieCard? m)
    {
        if (m == null) return;

        TitleText.Text = m.TitleUpper;
        MetaText.Text = m.CompactMeta;

        if (m.HasRibbon)
        {
            RibbonText.Text = m.Ribbon;
            RibbonBadge.Visibility = Visibility.Visible;
        }
        else
        {
            RibbonBadge.Visibility = Visibility.Collapsed;
        }

        if (!string.IsNullOrWhiteSpace(m.EpisodeCurrent))
        {
            EpisodeText.Text = m.EpisodeCurrent;
            EpisodeBadge.Visibility = Visibility.Visible;
        }
        else
        {
            EpisodeBadge.Visibility = Visibility.Collapsed;
        }

        // Only decode new image when URL actually changed (smooth recycling inside ItemsRepeater!)
        var url = m.ImageUrl;
        if (_loadedUrl != url)
        {
            _loadedUrl = url;
            if (!string.IsNullOrWhiteSpace(url) && Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                ArtworkImg.Source = new BitmapImage(uri)
                {
                    DecodePixelType = DecodePixelType.Logical,
                    DecodePixelWidth = 340,
                };
            }
            else
            {
                ArtworkImg.Source = null;
            }
        }
    }

    private static readonly SolidColorBrush HoverBorderBrush = new(Color.FromArgb(150, 255, 255, 255));
    private static readonly SolidColorBrush NormalBorderBrush = new(Color.FromArgb(28, 255, 255, 255));

    private void CardBorder_PointerEntered(object sender, PointerRoutedEventArgs e)
    {
        // Compute CenterPoint lazily ONLY when actually hovered (zero SizeChanged overhead across 220+ cards!)
        CardBorder.CenterPoint = new Vector3(
            (float)(CardBorder.ActualWidth / 2.0),
            (float)(CardBorder.ActualHeight / 2.0),
            0f);
        CardBorder.Scale = new Vector3(1.04f, 1.04f, 1f);
        CardBorder.BorderBrush = HoverBorderBrush;
        Canvas.SetZIndex(this, 10);
        if (Movie != null)
        {
            CardHoverEntered?.Invoke(Movie, this);
        }
    }

    private void CardBorder_PointerExited(object sender, PointerRoutedEventArgs e)
    {
        CardBorder.Scale = Vector3.One;
        CardBorder.BorderBrush = NormalBorderBrush;
        Canvas.SetZIndex(this, 0);
        if (Movie != null)
        {
            CardHoverExited?.Invoke(Movie);
        }
    }

    private void CardBorder_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (Movie != null)
        {
            CardClicked?.Invoke(Movie);
        }
    }
}
