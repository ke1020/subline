using Microsoft.Extensions.DependencyInjection;
using Subline.Core;

namespace Subline.Media;

public static class MediaServiceCollectionExtensions
{
    public static IServiceCollection AddSublineMedia(this IServiceCollection services,
        Action<FfmpegOptions>? configure = null)
    {
        var options = new FfmpegOptions();
        configure?.Invoke(options);

        services.AddSingleton(options);
        services.AddSingleton<IFFmpegLocator, FFmpegLocator>();
        services.AddSingleton<IFFmpegRunner, FFmpegRunner>();
        services.AddSingleton<IMediaProbe, FFprobeService>();
        return services;
    }
}