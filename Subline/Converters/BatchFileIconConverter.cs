using System;
using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Subline.Models;

namespace Subline.Converters;

public sealed class BatchFileIconConverter : IValueConverter
{
    public static readonly BatchFileIconConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var key = value switch
        {
            BatchFileType.Video => "Icon.Video",
            BatchFileType.Audio => "Icon.Audio",
            BatchFileType.Subtitle => "Icon.Subtitle",
            _ => "Icon.Files"
        };

        return Application.Current is { } app && app.TryFindResource(key, out var resource)
            ? resource
            : null;
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}