using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Subline.Controls;

public sealed class ThinBar : Control
{
    public static readonly StyledProperty<double> ValueProperty =
        AvaloniaProperty.Register<ThinBar, double>(nameof(Value));

    public static readonly StyledProperty<IBrush?> TrackBrushProperty =
        AvaloniaProperty.Register<ThinBar, IBrush?>(nameof(TrackBrush));

    public static readonly StyledProperty<IBrush?> FillBrushProperty =
        AvaloniaProperty.Register<ThinBar, IBrush?>(nameof(FillBrush));

    private static readonly IBrush DefaultTrack = new SolidColorBrush(Color.Parse("#1D222B"));
    private static readonly IBrush DefaultFill = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
        GradientStops =
        {
            new GradientStop(Color.Parse("#5B8CFF"), 0),
            new GradientStop(Color.Parse("#9D6BFF"), 1)
        }
    };

    static ThinBar()
    {
        AffectsRender<ThinBar>(ValueProperty, TrackBrushProperty, FillBrushProperty);
    }

    public double Value
    {
        get => GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public IBrush? TrackBrush
    {
        get => GetValue(TrackBrushProperty);
        set => SetValue(TrackBrushProperty, value);
    }

    public IBrush? FillBrush
    {
        get => GetValue(FillBrushProperty);
        set => SetValue(FillBrushProperty, value);
    }

    public override void Render(DrawingContext context)
    {
        var width = Bounds.Width;
        var height = Bounds.Height;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        var radius = height / 2;
        context.DrawRectangle(TrackBrush ?? DefaultTrack, null,
            new RoundedRect(new Rect(0, 0, width, height), radius));

        var ratio = Math.Clamp(Value / 100d, 0, 1);
        if (ratio <= 0)
        {
            return;
        }

        var fillWidth = Math.Max(width * ratio, Math.Min(height, width));
        context.DrawRectangle(FillBrush ?? DefaultFill, null,
            new RoundedRect(new Rect(0, 0, fillWidth, height), radius));
    }
}