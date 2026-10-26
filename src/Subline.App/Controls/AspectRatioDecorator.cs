using System;
using Avalonia;
using Avalonia.Controls;

namespace Subline.Controls;

/// <summary>
/// 按固定宽高比排布子元素（默认 16:9）：以可用宽度为准算高度，
/// 高度不够时改以可用高度反推宽度，并在剩余空间里居中。
/// </summary>
public sealed class AspectRatioDecorator : Decorator
{
    public static readonly StyledProperty<double> RatioProperty =
        AvaloniaProperty.Register<AspectRatioDecorator, double>(nameof(Ratio), 16d / 9d);

    static AspectRatioDecorator()
    {
        AffectsMeasure<AspectRatioDecorator>(RatioProperty);
    }

    /// <summary>宽 / 高。非正数时按 16:9 处理。</summary>
    public double Ratio
    {
        get => GetValue(RatioProperty);
        set => SetValue(RatioProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var size = Fit(availableSize);
        Child?.Measure(size);
        return size;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Child is not null)
        {
            var size = Fit(finalSize);
            var x = Math.Max(0, (finalSize.Width - size.Width) / 2);
            var y = Math.Max(0, (finalSize.Height - size.Height) / 2);

            Child.Arrange(new Rect(x, y, size.Width, size.Height));
        }

        return finalSize;
    }

    private Size Fit(Size available)
    {
        var ratio = Ratio > 0 ? Ratio : 16d / 9d;
        var width = double.IsInfinity(available.Width)
            ? double.IsInfinity(available.Height) ? 0 : available.Height * ratio
            : available.Width;
        var height = width / ratio;

        if (!double.IsInfinity(available.Height) && height > available.Height)
        {
            height = available.Height;
            width = height * ratio;
        }

        return new Size(Math.Max(0, width), Math.Max(0, height));
    }
}
