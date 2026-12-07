using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Lobby.Client.Views;

/// <summary>One number of the score screen through a match: its title, its value at the end, and a line from start to end.</summary>
public sealed class StatChart : Control
{
    public static readonly StyledProperty<string> TitleProperty = AvaloniaProperty.Register<StatChart, string>(nameof(Title), "");

    public static readonly StyledProperty<IReadOnlyList<double>?> ValuesProperty =
        AvaloniaProperty.Register<StatChart, IReadOnlyList<double>?>(nameof(Values));

    public static readonly StyledProperty<string> TotalProperty = AvaloniaProperty.Register<StatChart, string>(nameof(Total), "");

    /// <summary>The minutes of the match, for the last mark under the line.</summary>
    public static readonly StyledProperty<double> MinutesProperty = AvaloniaProperty.Register<StatChart, double>(nameof(Minutes));

    public static readonly StyledProperty<string> LineColorProperty = AvaloniaProperty.Register<StatChart, string>(nameof(LineColor), "#F0A641");

    static StatChart()
    {
        AffectsRender<StatChart>(TitleProperty, ValuesProperty, TotalProperty, MinutesProperty, LineColorProperty);
    }

    public string Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public IReadOnlyList<double>? Values
    {
        get => GetValue(ValuesProperty);
        set => SetValue(ValuesProperty, value);
    }

    public string Total
    {
        get => GetValue(TotalProperty);
        set => SetValue(TotalProperty, value);
    }

    public double Minutes
    {
        get => GetValue(MinutesProperty);
        set => SetValue(MinutesProperty, value);
    }

    public string LineColor
    {
        get => GetValue(LineColorProperty);
        set => SetValue(LineColorProperty, value);
    }

    private static readonly IBrush Muted = new SolidColorBrush(Color.Parse("#8A95A3"));
    private static readonly IBrush Text = new SolidColorBrush(Color.Parse("#E9EDF2"));
    private static readonly IPen Axis = new Pen(new SolidColorBrush(Color.Parse("#262E3B")), 1);
    private static readonly Typeface Face = new(new FontFamily("avares://CommandersOnline/Assets/Fonts/Plex#IBM Plex Sans"));
    private static readonly Typeface Bold = new(new FontFamily("avares://CommandersOnline/Assets/Fonts/Plex#IBM Plex Sans"), FontStyle.Normal, FontWeight.SemiBold);

    private static FormattedText Label(string text, Typeface face, double size, IBrush brush) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, brush);

    public override void Render(DrawingContext context)
    {
        Rect bounds = Bounds;
        context.DrawText(Label(Title, Face, 13, Muted), new Point(0, 0));
        FormattedText total = Label(Total, Bold, 18, Text);
        context.DrawText(total, new Point(bounds.Width - total.Width, -3));

        const double top = 26;
        const double bottomText = 16;
        var plot = new Rect(0, top, bounds.Width, Math.Max(10, bounds.Height - top - bottomText));
        context.DrawLine(Axis, plot.BottomLeft, plot.BottomRight);
        context.DrawText(Label("0", Face, 11, Muted), new Point(0, plot.Bottom + 2));
        FormattedText end = Label(string.Create(CultureInfo.InvariantCulture, $"{Minutes:0} min"), Face, 11, Muted);
        context.DrawText(end, new Point(plot.Right - end.Width, plot.Bottom + 2));

        IReadOnlyList<double> values = Values ?? Array.Empty<double>();
        if (values.Count < 2)
            return;
        double max = Math.Max(1, values.Max());
        var color = Color.Parse(LineColor);
        var geometry = new StreamGeometry();
        var area = new StreamGeometry();
        using (StreamGeometryContext line = geometry.Open())
        using (StreamGeometryContext fill = area.Open())
        {
            fill.BeginFigure(plot.BottomLeft, true);
            for (int i = 0; i < values.Count; ++i)
            {
                var point = new Point(plot.X + plot.Width * i / (values.Count - 1), plot.Bottom - plot.Height * Math.Max(0, values[i]) / max);
                if (i == 0)
                    line.BeginFigure(point, false);
                else
                    line.LineTo(point);
                fill.LineTo(point);
            }
            fill.LineTo(plot.BottomRight);
            fill.EndFigure(true);
            line.EndFigure(false);
        }
        context.DrawGeometry(new SolidColorBrush(color, 0.15), null, area);
        context.DrawGeometry(null, new Pen(new SolidColorBrush(color), 2, lineJoin: PenLineJoin.Round), geometry);
    }
}
