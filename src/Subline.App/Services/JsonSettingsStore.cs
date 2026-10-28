using System.Text;
using System.Text.Json;

namespace Subline.Services;

public sealed class JsonSettingsStore : ISettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    public JsonSettingsStore()
    {
        SettingsFilePath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Subline",
            "settings.json");
        Current = Load(SettingsFilePath);
    }

    public AppSettings Current { get; }

    public string SettingsFilePath { get; }

    public void Save()
    {
        try
        {
            var directory = Path.GetDirectoryName(SettingsFilePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var json = JsonSerializer.Serialize(Current, JsonOptions);
            File.WriteAllText(SettingsFilePath, json, new UTF8Encoding(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 写入失败只影响下次启动的配置，不阻塞当前操作。
        }
    }

    private static AppSettings Load(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return new AppSettings();
            }

            var json = File.ReadAllText(path).TrimStart('\uFEFF');
            var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
            return MigrateWatermarkMargins(settings, json);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new AppSettings();
        }
    }

    /// <summary>
    /// 水印边距从「一个值」拆成水平 / 垂直两项后，老 settings.json 里的
    /// <c>textMarginPercent</c> / <c>logoMarginPercent</c> 会直接被忽略（属性已不存在），
    /// 用户调过的边距就会悄悄回到默认 3%。这里读到旧字段时把值同时铺到两个新字段上，
    /// 升级前后看到的边距保持一致；新字段一旦存在就不再覆盖。
    /// </summary>
    private static AppSettings MigrateWatermarkMargins(AppSettings settings, string json)
    {
        if (settings.Watermark is not { } watermark)
        {
            return settings;
        }

        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("watermark", out var element) ||
            element.ValueKind != JsonValueKind.Object)
        {
            return settings;
        }

        var legacyText = TryReadMargin(element, "textMarginPercent");
        var legacyLogo = TryReadMargin(element, "logoMarginPercent");
        if (legacyText is null && legacyLogo is null)
        {
            return settings;
        }

        settings.Watermark = watermark with
        {
            TextMarginHorizontalPercent = legacyText ?? watermark.TextMarginHorizontalPercent,
            TextMarginVerticalPercent = legacyText ?? watermark.TextMarginVerticalPercent,
            LogoMarginHorizontalPercent = legacyLogo ?? watermark.LogoMarginHorizontalPercent,
            LogoMarginVerticalPercent = legacyLogo ?? watermark.LogoMarginVerticalPercent
        };

        return settings;
    }

    private static int? TryReadMargin(JsonElement watermark, string name)
        => watermark.TryGetProperty(name, out var value) && value.TryGetInt32(out var percent)
            ? Math.Clamp(percent, 0, 30)
            : null;
}