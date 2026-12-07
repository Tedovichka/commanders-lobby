using System.Globalization;
using System.Windows.Input;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Lobby.Client.Services;
using Lobby.Client.ViewModels;

namespace Lobby.Client.Views;

/// <summary>
/// The map as the skirmish menu of the game shows it: its picture in its proportions, the start
/// positions with the colors of the players who start there, the supplies and the tech buildings.
/// Without the picture of the map, a sketch. A free start position can be clicked to take it.
/// </summary>
public sealed class MapPreview : Avalonia.Controls.Control
{
    public static readonly StyledProperty<IReadOnlyList<MapMarker>?> MarkersProperty =
        AvaloniaProperty.Register<MapPreview, IReadOnlyList<MapMarker>?>(nameof(Markers));

    public static readonly StyledProperty<MapPicture?> PictureProperty =
        AvaloniaProperty.Register<MapPreview, MapPicture?>(nameof(Picture));

    /// <summary>Called with the index of the start position that was clicked.</summary>
    public static readonly StyledProperty<ICommand?> PickCommandProperty =
        AvaloniaProperty.Register<MapPreview, ICommand?>(nameof(PickCommand));

    /// <summary>Called with the index of the start position that was right-clicked.</summary>
    public static readonly StyledProperty<ICommand?> ClearCommandProperty =
        AvaloniaProperty.Register<MapPreview, ICommand?>(nameof(ClearCommand));

    static MapPreview()
    {
        AffectsRender<MapPreview>(MarkersProperty, PictureProperty);
    }

    public IReadOnlyList<MapMarker>? Markers
    {
        get => GetValue(MarkersProperty);
        set => SetValue(MarkersProperty, value);
    }

    public MapPicture? Picture
    {
        get => GetValue(PictureProperty);
        set => SetValue(PictureProperty, value);
    }

    public ICommand? PickCommand
    {
        get => GetValue(PickCommandProperty);
        set => SetValue(PickCommandProperty, value);
    }

    public ICommand? ClearCommand
    {
        get => GetValue(ClearCommandProperty);
        set => SetValue(ClearCommandProperty, value);
    }

    private static readonly IBrush Frame = new SolidColorBrush(Color.Parse("#0B0E12"));
    private static readonly IBrush Ground = new SolidColorBrush(Color.Parse("#1E2A30"));
    private static readonly IBrush Water = new SolidColorBrush(Color.Parse("#2A3A45"));
    private static readonly IBrush Ridge = new SolidColorBrush(Color.Parse("#2B2F26"));
    private static readonly IPen GridPen = new Pen(new SolidColorBrush(Color.FromArgb(14, 255, 255, 255)), 1);
    private static readonly IBrush FreeFill = new SolidColorBrush(Color.FromArgb(140, 13, 16, 21));
    private static readonly IPen FreeRing = new Pen(new SolidColorBrush(Color.Parse("#E9EDF2")), 2);
    private static readonly IPen MarkerEdge = new Pen(new SolidColorBrush(Color.Parse("#0D1015")), 2);
    private static readonly IPen HoverRing = new Pen(new SolidColorBrush(Color.Parse("#F0A641")), 3);
    private static readonly IBrush SupplyBrush = new SolidColorBrush(Color.Parse("#F2D16B"));
    private static readonly IBrush TechBrush = new SolidColorBrush(Color.Parse("#7FD3F0"));
    private static readonly IPen SmallEdge = new Pen(new SolidColorBrush(Color.FromArgb(200, 13, 16, 21)), 1.5);

    private int _hover = -1;

    public MapPreview()
    {
        // The pictures of the maps are small: smooth when they grow.
        RenderOptions.SetBitmapInterpolationMode(this, Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality);
    }

    /// <summary>Where the map goes in the control: in its own proportions, in the middle, as the game does.</summary>
    private Rect MapRect()
    {
        Rect bounds = new(Bounds.Size);
        MapPicture? picture = Picture;
        if (picture is null || picture.Width <= 0 || picture.Height <= 0)
            return bounds;
        double scale = Math.Min(bounds.Width / picture.Width, bounds.Height / picture.Height);
        double width = picture.Width * scale;
        double height = picture.Height * scale;
        return new Rect(bounds.X + (bounds.Width - width) / 2, bounds.Y + (bounds.Height - height) / 2, width, height);
    }

    private double MarkerSize => (Markers?.Count ?? 0) > 8 ? 18 : 28;

    private static Point CenterOf(MapMarker marker, Rect map) => new(map.X + map.Width * marker.X, map.Y + map.Height * marker.Y);

    public override void Render(DrawingContext context)
    {
        Rect bounds = new(Bounds.Size);
        MapPicture? picture = Picture;
        using (context.PushClip(new RoundedRect(bounds, 4)))
        {
            Rect map = MapRect();
            if (picture?.Image is not null)
            {
                context.FillRectangle(Frame, bounds);
                context.DrawImage(picture.Image, new Rect(picture.Image.Size), map);
            }
            else
            {
                // No picture: a sketch.
                context.FillRectangle(Ground, bounds);
                context.FillRectangle(Water, new Rect(0, bounds.Height * 0.42, bounds.Width, bounds.Height * 0.16));
                context.FillRectangle(Ridge, new Rect(bounds.Width * 0.44, 0, bounds.Width * 0.12, bounds.Height));
                for (double x = 24; x < bounds.Width; x += 24)
                    context.DrawLine(GridPen, new Point(x, 0), new Point(x, bounds.Height));
                for (double y = 24; y < bounds.Height; y += 24)
                    context.DrawLine(GridPen, new Point(0, y), new Point(bounds.Width, y));
            }

            if (picture is not null)
            {
                foreach (Point supply in picture.Supplies)
                {
                    var center = new Point(map.X + map.Width * supply.X, map.Y + map.Height * supply.Y);
                    // A small diamond, like the boxes of a supply pile.
                    var geometry = new StreamGeometry();
                    using (StreamGeometryContext g = geometry.Open())
                    {
                        g.BeginFigure(new Point(center.X, center.Y - 5), true);
                        g.LineTo(new Point(center.X + 5, center.Y));
                        g.LineTo(new Point(center.X, center.Y + 5));
                        g.LineTo(new Point(center.X - 5, center.Y));
                        g.EndFigure(true);
                    }
                    context.DrawGeometry(SupplyBrush, SmallEdge, geometry);
                }
                foreach (Point tech in picture.Techs)
                {
                    var center = new Point(map.X + map.Width * tech.X, map.Y + map.Height * tech.Y);
                    context.DrawRectangle(TechBrush, SmallEdge, new Rect(center.X - 4, center.Y - 4, 8, 8));
                }
            }

            IReadOnlyList<MapMarker> markers = Markers ?? Array.Empty<MapMarker>();
            double size = MarkerSize;
            for (int i = 0; i < markers.Count; ++i)
            {
                MapMarker marker = markers[i];
                Point center = CenterOf(marker, map);
                // No numbers: a free start is an empty ring, a taken one has the color of its player. Whoever
                // takes none gets a free one at random when the match starts.
                if (marker.Taken)
                    context.DrawEllipse(new SolidColorBrush(Color.Parse(marker.Color)), MarkerEdge, center, size / 2, size / 2);
                else
                    context.DrawEllipse(FreeFill, FreeRing, center, size / 2 - 1, size / 2 - 1);
                if (i == _hover)
                    context.DrawEllipse(null, HoverRing, center, size / 2 + 4, size / 2 + 4);
            }
        }
    }

    private int MarkerAt(Point point)
    {
        IReadOnlyList<MapMarker> markers = Markers ?? Array.Empty<MapMarker>();
        Rect map = MapRect();
        double reach = MarkerSize / 2 + 6;
        for (int i = markers.Count - 1; i >= 0; --i)
        {
            Point center = CenterOf(markers[i], map);
            if (Math.Abs(point.X - center.X) <= reach && Math.Abs(point.Y - center.Y) <= reach)
                return i;
        }
        return -1;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        int hover = PickCommand is null ? -1 : MarkerAt(e.GetPosition(this));
        if (hover >= 0 && !(PickCommand?.CanExecute(Markers![hover].Number - 1) ?? false))
            hover = -1;
        if (hover != _hover)
        {
            _hover = hover;
            Cursor = hover >= 0 ? new Cursor(StandardCursorType.Hand) : Cursor.Default;
            InvalidateVisual();
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_hover >= 0)
        {
            _hover = -1;
            InvalidateVisual();
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        PointerPointProperties buttons = e.GetCurrentPoint(this).Properties;
        ICommand? command = buttons.IsLeftButtonPressed ? PickCommand : buttons.IsRightButtonPressed ? ClearCommand : null;
        if (command is null)
            return;
        int index = MarkerAt(e.GetPosition(this));
        if (index < 0)
            return;
        int start = Markers![index].Number - 1;
        if (command.CanExecute(start))
        {
            command.Execute(start);
            e.Handled = true;
        }
    }
}
