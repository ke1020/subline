namespace Subline.Core;

/// <summary>目标语言条目：模型官方编码 + 英文名 + 中文名。</summary>
public sealed record TargetLanguage(string Code, string EnglishName, string ChineseName)
{
    /// <summary>下拉与搜索里显示的文本：英文名 + 中文名，两种语言的用户都能认出来。</summary>
    public string Display => $"{EnglishName} · {ChineseName}";
}

/// <summary>
/// 本地翻译模型（Hy-MT3）支持的全部 102 种目标语言，编码 / 名称取自官方模型卡。
/// 同时负责把旧版本保存的目标语言（中文名、英文名、语言标签）归一成编码。
/// </summary>
public static class TargetLanguages
{
    /// <summary>未设置时的默认目标语言。</summary>
    public const string DefaultCode = "en";

    public static IReadOnlyList<TargetLanguage> All { get; } = new TargetLanguage[]
    {
        // Hy-MT2 起支持（33）
        new("zh", "Chinese", "中文"),
        new("en", "English", "英语"),
        new("fr", "French", "法语"),
        new("pt", "Portuguese", "葡萄牙语"),
        new("es", "Spanish", "西班牙语"),
        new("ja", "Japanese", "日语"),
        new("tr", "Turkish", "土耳其语"),
        new("ru", "Russian", "俄语"),
        new("ar", "Arabic", "阿拉伯语"),
        new("ko", "Korean", "韩语"),
        new("th", "Thai", "泰语"),
        new("it", "Italian", "意大利语"),
        new("de", "German", "德语"),
        new("vi", "Vietnamese", "越南语"),
        new("ms", "Malay", "马来语"),
        new("id", "Indonesian", "印尼语"),
        new("tl", "Filipino", "菲律宾语"),
        new("hi", "Hindi", "印地语"),
        new("zh-TR", "Traditional Chinese", "繁体中文"),
        new("pl", "Polish", "波兰语"),
        new("cs", "Czech", "捷克语"),
        new("nl", "Dutch", "荷兰语"),
        new("km", "Khmer", "高棉语"),
        new("my", "Burmese", "缅甸语"),
        new("fa", "Persian", "波斯语"),
        new("gu", "Gujarati", "古吉拉特语"),
        new("ur", "Urdu", "乌尔都语"),
        new("te", "Telugu", "泰卢固语"),
        new("mr", "Marathi", "马拉地语"),
        new("he", "Hebrew", "希伯来语"),
        new("bn", "Bengali", "孟加拉语"),
        new("ta", "Tamil", "泰米尔语"),
        new("uk", "Ukrainian", "乌克兰语"),

        // 中文少数民族语言与方言（5）
        new("bo", "Tibetan", "藏语"),
        new("mn", "Traditional Mongolian", "传统蒙古语"),
        new("yue", "Cantonese", "粤语"),
        new("kk", "Arabic Kazakh", "阿拉伯字母哈萨克语"),
        new("ug", "Uyghur", "维吾尔语"),

        // Hy-MT3 新增（64）
        new("el", "Greek", "希腊语"),
        new("ro", "Romanian", "罗马尼亚语"),
        new("hu", "Hungarian", "匈牙利语"),
        new("bg", "Bulgarian", "保加利亚语"),
        new("sr", "Serbian", "塞尔维亚语"),
        new("hr", "Croatian", "克罗地亚语"),
        new("sk", "Slovak", "斯洛伐克语"),
        new("sl", "Slovenian", "斯洛文尼亚语"),
        new("sq", "Albanian", "阿尔巴尼亚语"),
        new("mk", "Macedonian", "马其顿语"),
        new("be", "Belarusian", "白俄罗斯语"),
        new("lt", "Lithuanian", "立陶宛语"),
        new("lv", "Latvian", "拉脱维亚语"),
        new("et", "Estonian", "爱沙尼亚语"),
        new("fi", "Finnish", "芬兰语"),
        new("sv", "Swedish", "瑞典语"),
        new("da", "Danish", "丹麦语"),
        new("nb", "Norwegian", "挪威语"),
        new("nn", "Norwegian Nynorsk", "新挪威语"),
        new("is", "Icelandic", "冰岛语"),
        new("ga", "Irish", "爱尔兰语"),
        new("gd", "Scottish Gaelic", "苏格兰盖尔语"),
        new("cy", "Welsh", "威尔士语"),
        new("ca", "Catalan", "加泰罗尼亚语"),
        new("gl", "Galician", "加利西亚语"),
        new("eu", "Basque", "巴斯克语"),
        new("af", "Afrikaans", "南非荷兰语"),
        new("lb", "Luxembourgish", "卢森堡语"),
        new("mt", "Maltese", "马耳他语"),
        new("eo", "Esperanto", "世界语"),
        new("yi", "Yiddish", "意第绪语"),
        new("hy", "Armenian", "亚美尼亚语"),
        new("ka", "Georgian", "格鲁吉亚语"),
        new("az", "Azerbaijani", "阿塞拜疆语"),
        new("uz", "Uzbek", "乌兹别克语"),
        new("ky", "Kyrgyz", "吉尔吉斯语"),
        new("tk", "Turkmen", "土库曼语"),
        new("tg", "Tajik", "塔吉克语"),
        new("tt", "Tatar", "鞑靼语"),
        new("ba", "Bashkir", "巴什基尔语"),
        new("ku", "Kurdish", "库尔德语"),
        new("ckb", "Central Kurdish", "中库尔德语"),
        new("ps", "Pashto", "普什图语"),
        new("ne", "Nepali", "尼泊尔语"),
        new("si", "Sinhala", "僧伽罗语"),
        new("pa", "Punjabi", "旁遮普语"),
        new("sd", "Sindhi", "信德语"),
        new("as", "Assamese", "阿萨姆语"),
        new("or", "Odia", "奥里亚语"),
        new("kn", "Kannada", "卡纳达语"),
        new("ml", "Malayalam", "马拉雅拉姆语"),
        new("sa", "Sanskrit", "梵语"),
        new("lo", "Lao", "老挝语"),
        new("jv", "Javanese", "爪哇语"),
        new("su", "Sundanese", "巽他语"),
        new("ceb", "Cebuano", "宿务语"),
        new("war", "Waray", "瓦瑞语"),
        new("sw", "Swahili", "斯瓦希里语"),
        new("am", "Amharic", "阿姆哈拉语"),
        new("so", "Somali", "索马里语"),
        new("mg", "Malagasy", "马达加斯加语"),
        new("ht", "Haitian Creole", "海地克里奥尔语"),
        new("kk-Cyrl", "Cyrillic Kazakh", "西里尔哈萨克语"),
        new("mn-Cyrl", "Cyrillic Mongolian", "西里尔蒙古语")
    };

    private static readonly Dictionary<string, TargetLanguage> Index = BuildIndex();

    /// <summary>按编码 / 英文名 / 中文名（以及旧版保存的标签）解析目标语言。</summary>
    public static bool TryResolve(string? value, out TargetLanguage language)
    {
        var key = value?.Trim();
        if (string.IsNullOrEmpty(key))
        {
            language = Index[DefaultCode];
            return true;
        }

        if (Index.TryGetValue(key, out var found))
        {
            language = found;
            return true;
        }

        language = null!;
        return false;
    }

    /// <summary>把任意历史取值归一成语言编码；认不出时原样返回，交给调用方按自由文本处理。</summary>
    public static string NormalizeCode(string? value)
        => TryResolve(value, out var language) ? language.Code : value?.Trim() ?? string.Empty;

    /// <summary>提示词里使用的语言名（模型卡推荐用语言全称）；认不出时按用户输入原样使用。</summary>
    public static string ToPromptName(string? value)
    {
        if (TryResolve(value, out var language))
        {
            return language.EnglishName;
        }

        var trimmed = value?.Trim();
        return string.IsNullOrEmpty(trimmed) ? "English" : trimmed;
    }

    /// <summary>输出文件名里的语言标签；认不出时返回 null，由调用方走旧的兜底逻辑。</summary>
    public static string? ToFileTag(string? value)
    {
        if (!TryResolve(value, out var language))
        {
            return null;
        }

        return language.Code switch
        {
            // 沿用旧版文件名约定，避免升级后中文输出文件改名。
            "zh" => "zh-hans",
            "zh-TR" => "zh-hant",
            _ => language.Code.ToLowerInvariant()
        };
    }

    private static Dictionary<string, TargetLanguage> BuildIndex()
    {
        var map = new Dictionary<string, TargetLanguage>(StringComparer.OrdinalIgnoreCase);
        foreach (var language in All)
        {
            map[language.Code] = language;
            map.TryAdd(language.EnglishName, language);
            map.TryAdd(language.ChineseName, language);
        }

        // 旧版本「目标语言」下拉存的是这些标签，升级后必须还能对应上。
        Add("zh", "中文", "简体中文", "zh-hans", "zh-cn");
        Add("zh-TR", "繁体中文", "繁體中文", "zh-hant", "zh-tw");
        Add("es", "Español");
        Add("fr", "Français");
        Add("de", "Deutsch");
        Add("ko", "한국어");
        Add("ja", "日本語");

        return map;

        void Add(string code, params string[] aliases)
        {
            if (!map.TryGetValue(code, out var language))
            {
                return;
            }

            foreach (var alias in aliases)
            {
                map[alias] = language;
            }
        }
    }
}
