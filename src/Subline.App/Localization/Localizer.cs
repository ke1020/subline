using System.Globalization;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Platform;

namespace Subline.Localization;

public sealed class Localizer
{
    private const string ResourcePrefix = "L.";
    private const string FallbackCatalog = "zh-Hans";
    private const string SettingsFileName = "settings.json";

    private static readonly JsonSerializerOptions SettingsJsonOptions = new(JsonSerializerDefaults.Web);

    private readonly Dictionary<string, Dictionary<string, string>> _catalogs = new(StringComparer.Ordinal);
    private readonly List<string> _appliedKeys = new();

    private IResourceDictionary? _resources;
    private Dictionary<string, string> _current = new(StringComparer.Ordinal);
    private Dictionary<string, string> _fallback = new(StringComparer.Ordinal);

    public AppLanguage Current { get; private set; } = AppLanguage.ZhHans;

    public event EventHandler? LanguageChanged;

    public IReadOnlyList<AppLanguage> SupportedLanguages { get; } = new[]
    {
        AppLanguage.ZhHans,
        AppLanguage.English,
        AppLanguage.Japanese
    };

    public string this[string key] => Get(key);

    public string Get(string key)
    {
        if (string.IsNullOrEmpty(key))
        {
            return string.Empty;
        }

        if (_current.TryGetValue(key, out var value))
        {
            return value;
        }

        return _fallback.TryGetValue(key, out var fallback) ? fallback : key;
    }

    public string Format(string key, params object?[] args)
    {
        var template = Get(key);
        return args.Length == 0 ? template : string.Format(CultureInfo.CurrentCulture, template, args);
    }

    public void Initialize(IResourceDictionary? resources)
    {
        _resources = resources;
        LoadCatalogs();

        var language = AppLanguageExtensions.FromCulture(CultureInfo.CurrentUICulture.Name);
        var stored = ReadStoredLanguage();
        if (stored is not null)
        {
            language = stored.Value;
        }

        Current = language;
        _current = _catalogs.TryGetValue(Current.ToCultureName(), out var catalog) ? catalog : _fallback;
        ApplyResources();
    }

    public void SetLanguage(AppLanguage language, bool persist = true)
    {
        if (language == Current && _appliedKeys.Count > 0)
        {
            return;
        }

        Current = language;
        _current = _catalogs.TryGetValue(Current.ToCultureName(), out var catalog) ? catalog : _fallback;

        ApplyResources();

        if (persist)
        {
            SaveLanguage(language);
        }

        LanguageChanged?.Invoke(this, EventArgs.Empty);
    }

    private void LoadCatalogs()
    {
        if (_catalogs.Count > 0)
        {
            return;
        }

        foreach (var language in SupportedLanguages)
        {
            var name = language.ToCultureName();
            var catalog = LoadCatalog(name);
            if (catalog is not null)
            {
                _catalogs[name] = catalog;
            }
        }

        _fallback = _catalogs.TryGetValue(FallbackCatalog, out var zh) ? zh : new Dictionary<string, string>();
    }

    private static Dictionary<string, string>? LoadCatalog(string cultureName)
    {
        try
        {
            var uri = new Uri($"avares://Subline/Localization/Strings.{cultureName}.json");
            if (AssetLoader.Exists(uri))
            {
                using var stream = AssetLoader.Open(uri);
                return JsonSerializer.Deserialize<Dictionary<string, string>>(stream);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or JsonException
                                       or NotSupportedException or ArgumentException)
        {
            // 无 Avalonia 宿主（如冒烟测试）时 avares 不可用，回退到输出目录文件。
        }

        var fallbackPath = Path.Combine(AppContext.BaseDirectory, "Localization",
            $"Strings.{cultureName}.json");
        if (!File.Exists(fallbackPath))
        {
            return null;
        }

        using var file = File.OpenRead(fallbackPath);
        return JsonSerializer.Deserialize<Dictionary<string, string>>(file);
    }

    private void ApplyResources()
    {
        if (_resources is null)
        {
            return;
        }

        foreach (var key in _appliedKeys)
        {
            _resources.Remove(key);
        }

        _appliedKeys.Clear();

        foreach (var (key, value) in _current)
        {
            var resourceKey = ResourcePrefix + key;
            _resources[resourceKey] = value;
            _appliedKeys.Add(resourceKey);
        }
    }

    private static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Subline",
        SettingsFileName);

    private static AppLanguage? ReadStoredLanguage()
    {
        try
        {
            if (!File.Exists(SettingsPath))
            {
                return null;
            }

            var json = File.ReadAllText(SettingsPath).TrimStart('\uFEFF');
            var settings = JsonSerializer.Deserialize<AppSettings>(json, SettingsJsonOptions);
            return settings?.Language is { Length: > 0 } language
                ? AppLanguageExtensions.FromCulture(language)
                : null;        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void SaveLanguage(AppLanguage language)
    {
        try
        {
            var directory = Path.GetDirectoryName(SettingsPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            using var stream = File.Create(SettingsPath);
            JsonSerializer.Serialize(stream, new AppSettings { Language = language.ToCultureName() }, SettingsJsonOptions);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 写入失败只影响下次启动的语言，不阻塞当前切换。
        }
    }

    private sealed class AppSettings
    {
        public string? Language { get; set; }
    }
}