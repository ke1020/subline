using System;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Data.Converters;

namespace Subline.Converters;

/// <summary>
/// 像素数与 <see cref="GridLength"/> 的双向映射（U9）。
/// 放在 View 层是为了让 ViewModel 继续只暴露像素数，不必引用 Avalonia.Controls。
/// </summary>
public sealed class PixelsToGridLengthConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is double pixels ? new GridLength(Math.Max(0, pixels)) : new GridLength(0);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => value is GridLength length ? length.Value : 0d;
}
