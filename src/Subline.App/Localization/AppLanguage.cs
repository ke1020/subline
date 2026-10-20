namespace Subline.Localization;

public enum AppLanguage
{
    ZhHans,
    English,
    Japanese
}

public static class AppLanguageExtensions
{
    public static string ToCultureName(this AppLanguage language) => language switch
    {
        AppLanguage.English => "en",
        AppLanguage.Japanese => "ja",
        _ => "zh-Hans"
    };

    public static string ToDisplayName(this AppLanguage language) => language switch
    {
        AppLanguage.English => "English",
        AppLanguage.Japanese => "日本語",
        _ => "简体中文"
    };

    public static AppLanguage FromCulture(string? culture)
    {
        if (string.IsNullOrWhiteSpace(culture))
        {
            return AppLanguage.ZhHans;
        }

        var lower = culture.ToLowerInvariant();

        if (lower.StartsWith("zh", StringComparison.Ordinal))
        {
            return AppLanguage.ZhHans;
        }

        if (lower.StartsWith("ja", StringComparison.Ordinal))
        {
            return AppLanguage.Japanese;
        }

        return AppLanguage.English;
    }
}