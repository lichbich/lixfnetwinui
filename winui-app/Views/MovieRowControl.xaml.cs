using System.Numerics;
using LixfnetWinUI.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;

namespace LixfnetWinUI.Views;

public sealed partial class MovieRowControl : UserControl
{
    private const double CardWidth = 256;
    private const double CardSpacing = 12;

    private double _offset;
    private double _lastViewportW;
    private int _itemCount;
    private bool _isHovered;

    public event Action<MovieCard>? MovieSelected;
    public event Action<MovieCard, FrameworkElement>? MovieHoverEntered;
    public event Action<MovieCard>? MovieHoverExited;

    public MovieRowControl()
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

        foreach (var movie in movies)
        {
            var card = new NetflixMovieCard
            {
                Width = CardWidth,
                Height = 144,
                Movie = movie,
            };
            card.CardClicked += NetflixMovieCard_CardClicked;
            card.CardHoverEntered += (m, el) => MovieHoverEntered?.Invoke(m, el);
            card.CardHoverExited += m => MovieHoverExited?.Invoke(m);
            CardsStrip.Children.Add(card);
        }

        UpdateArrows();
    }

    private double TotalContentWidth =>
        _itemCount <= 0 ? 0 : (_itemCount * CardWidth) + ((_itemCount - 1) * CardSpacing);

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

    private void NetflixMovieCard_CardClicked(MovieCard movie)
    {
        MovieSelected?.Invoke(movie);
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

        // Keep arrows gently visible whenever scrollable (brighter on hover), matching web LIXFNET!
        ScrollLeftBtn.Opacity = canLeft ? (_isHovered ? 1.0 : 0.72) : 0.0;
        ScrollLeftBtn.IsHitTestVisible = canLeft;

        ScrollRightBtn.Opacity = canRight ? (_isHovered ? 1.0 : 0.78) : 0.0;
        ScrollRightBtn.IsHitTestVisible = canRight;
    }

    private void ScrollLeftBtn_Click(object sender, RoutedEventArgs e)
    {
        double step = Math.Max(CardWidth + CardSpacing, Math.Floor(ViewportGrid.ActualWidth / (CardWidth + CardSpacing)) * (CardWidth + CardSpacing));
        _offset = Math.Max(0, _offset - step);
        CardsStrip.Translation = new Vector3((float)-_offset, 0, 0);
        UpdateArrows();
    }

    private void ScrollRightBtn_Click(object sender, RoutedEventArgs e)
    {
        double step = Math.Max(CardWidth + CardSpacing, Math.Floor(ViewportGrid.ActualWidth / (CardWidth + CardSpacing)) * (CardWidth + CardSpacing));
        _offset = Math.Min(MaxScrollOffset, _offset + step);
        CardsStrip.Translation = new Vector3((float)-_offset, 0, 0);
        UpdateArrows();
    }
}
