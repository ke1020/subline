using System.Globalization;
using System.Text.Json;

using Avalonia.Controls;
using Avalonia.Platform;
using Subline.Services;

namespace Subline.Localization;

public sealed class Localizer
{
    private const string ResourcePrefix = "L.";
    private const string FallbackCatalog = "zh-Hans";

    private readonly Dictionary<string, Dictionary<string, string>> _catalogs = new(StringComparer.Ordinal);
    private readonly List<string> _appliedKeys = new();
    private readonly ISettingsStore _settings;
    private readonly IEditionService? _edition;

    private IResourceDictionary? _resources;
    private Dictionary<string, string> _current = new(StringComparer.Ordinal);
    private Dictionary<string, string> _fallback = new(StringComparer.Ordinal);

    /// <summary>
    /// 当前语言整本字典。挂在宿主 <see cref="ResourceDictionary.MergedDictionaries"/> 上，
    /// 切语言时整本替换而非逐键增删 —— 逐键会产生 2×N 次资源变更广播，主窗口 200+ 处
    /// DynamicResource 会被反复重新解析（实测单次切换 2s+）。
    /// </summary>
    private ResourceDictionary? _languageDictionary;

    public Localizer(ISettingsStore settings, IEditionService? edition = null)
    {
        _settings = settings;
        _edition = edition;
    }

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
        if (args.Length == 0)
        {
            return template;
        }

        try
        {
            return string.Format(CultureInfo.CurrentCulture, template, args);
        }
        catch (FormatException)
        {
            // 占位符与实参对不上时不能连提示本身一起抛：调用点往往正处在「任务失败」的分支里，
            // 这里再抛一次会把真正的失败原因顶掉（日志里只剩 FormatException）。
            return string.Concat(template, " ", string.Join(' ', args));
        }
    }

    public void Initialize(IResourceDictionary? resources)
    {
        _resources = resources;
        LoadCatalogs();

        // 版本默认语言（国内版中文 / 国际版英文）优先于系统区域设置；
        // 只有「同一发行版本内保存过」的语言才覆盖它 —— 旧配置没有 LanguageEdition，
        // 或语言是在另一版本里选的，都按当前版本默认语言启动。
        var language = _edition?.DefaultLanguage
            ?? AppLanguageExtensions.FromCulture(CultureInfo.CurrentUICulture.Name);
        if (_settings.Current.Language is { Length: > 0 } stored
            && (_edition is null || _edition.ShouldUseStoredLanguage(_settings.Current.LanguageEdition)))
        {
            language = AppLanguageExtensions.FromCulture(stored);
        }

        Current = language;
        _current = _catalogs.TryGetValue(Current.ToCultureName(), out var catalog) ? catalog : _fallback;
        ApplyResources();
    }

    public void SetLanguage(AppLanguage language, bool persist = true)
    {
        if (language == Current && (_languageDictionary is not null || _appliedKeys.Count > 0))
        {
            return;
        }

        Current = language;
        _current = _catalogs.TryGetValue(Current.ToCultureName(), out var catalog) ? catalog : _fallback;

        ApplyResources();

        if (persist)
        {
            _settings.Current.Language = language.ToCultureName();
            _settings.Current.LanguageEdition = _edition?.Profile.Edition;
            _settings.Save();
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

        if (_resources is ResourceDictionary host)
        {
            ApplyLanguageDictionary(host);
            return;
        }

        ApplyPerKey(_resources);
    }

    /// <summary>
    /// 整本字典替换：新旧字典在 <see cref="ResourceDictionary.MergedDictionaries"/> 中换位，
    /// 宿主只广播一次资源变更，DynamicResource 只重新解析一遍。
    /// </summary>
    private void ApplyLanguageDictionary(ResourceDictionary host)
    {
        var next = new ResourceDictionary();
        foreach (var (key, value) in _current)
        {
            next[ResourcePrefix + key] = value;
        }

        var previous = _languageDictionary;
        _languageDictionary = next;

        if (previous is null)
        {
            host.MergedDictionaries.Add(next);
            return;
        }

        var merged = host.MergedDictionaries;
        for (var index = 0; index < merged.Count; index++)
        {
            if (!ReferenceEquals(merged[index], previous))
            {
                continue;
            }

            merged[index] = next;
            return;
        }

        merged.Add(next);
    }

    /// <summary>非 <see cref="ResourceDictionary"/> 宿主（测试替身）退化为逐键刷新。</summary>
    private void ApplyPerKey(IResourceDictionary host)
    {
        foreach (var key in _appliedKeys)
        {
            host.Remove(key);
        }

        _appliedKeys.Clear();

        foreach (var (key, value) in _current)
        {
            var resourceKey = ResourcePrefix + key;
            host[resourceKey] = value;
            _appliedKeys.Add(resourceKey);
        }
    }

}