using Avalonia;
using Avalonia.Styling;

namespace Subline.Services;

/// <summary>应用外观主题。色值定义在 <c>App.axaml</c> 的 <c>ThemeDictionaries</c> 里，这里只管切换与记忆。</summary>
public enum AppTheme
{
    /// <summary>深色（默认）：原有配色，长时间剪辑更省眼睛。</summary>
    Dark,

    /// <summary>浅色：白天 / 明亮环境使用，面层仍按 背景 → 面板 → 卡片 逐级抬高。</summary>
    Light
}

public static class AppThemes
{
    public const AppTheme Default = AppTheme.Dark;

    /// <summary>设置里的存储值（字符串，避免给全局 JSON 选项加枚举转换器）。</summary>
    public static string Serialize(AppTheme theme) => theme == AppTheme.Light ? "light" : "dark";

    public static AppTheme Parse(string? value) =>
        string.Equals(value, "light", StringComparison.OrdinalIgnoreCase) ? AppTheme.Light : Default;

    /// <summary>
    /// 切主题：只改 <see cref="Application.RequestedThemeVariant"/>。
    /// 自定义令牌在 App.axaml 的 ThemeDictionaries 里成对定义，Fluent 控件主题也按同一个变体切换，
    /// 因此不需要逐个控件改属性（规范 §8.2）。
    /// </summary>
    public static void Apply(AppTheme theme)
    {
        if (Application.Current is { } app)
        {
            app.RequestedThemeVariant = theme == AppTheme.Light ? ThemeVariant.Light : ThemeVariant.Dark;
        }
    }
}
