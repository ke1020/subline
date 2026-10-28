using Avalonia.Controls;
using Avalonia.Media;

namespace Subline.Services;

/// <summary>字幕编辑器窗口的面层配色方案（U20）。</summary>
public enum EditorPalette
{
    /// <summary>相近色：同一深色家族里色相右移一档（青蓝），与主窗口的中性炭黑区分开。</summary>
    Cool,

    /// <summary>中性炭黑（母版主窗口原配色）整体提亮一档：仍是主窗口那一族，只是比主窗口亮。</summary>
    Charcoal
}

/// <summary>
/// 编辑器配色的唯一来源：色值只写在这里，打开窗口时以窗口级资源注入，
/// XAML 里统一用 <c>{DynamicResource Editor*Brush}</c> 引用，切换时改写同名资源即可实时生效。
/// 面层明度阶梯固定为 背景 → 面板 → 卡片 → 悬浮，两套配色只换色相与整体明度。
/// </summary>
public static class EditorPalettes
{
    public const string BgKey = "EditorBgBrush";
    public const string PanelKey = "EditorPanelBrush";
    public const string Panel2Key = "EditorPanel2Brush";
    public const string Panel3Key = "EditorPanel3Brush";
    public const string BorderKey = "EditorBorderBrush";
    public const string BorderLightKey = "EditorBorderLightBrush";
    public const string StageKey = "EditorStageBrush";
    public const string TrackKey = "EditorTrackBrush";
    public const string ScrollTrackKey = "EditorScrollTrackBrush";
    public const string ScrollThumbKey = "EditorScrollThumbBrush";

    /// <summary>默认配色：缺少设置记录时使用。</summary>
    public const EditorPalette Default = EditorPalette.Cool;

    private static readonly Dictionary<string, string> CoolColors = new()
    {
        [BgKey] = "#07111A",
        [PanelKey] = "#0D1B26",
        [Panel2Key] = "#13242F",
        [Panel3Key] = "#1A2E3B",
        [BorderKey] = "#20394A",
        [BorderLightKey] = "#2C4E63",
        [StageKey] = "#04090D",
        [TrackKey] = "#0A1620",
        [ScrollTrackKey] = "#0D1B26",
        [ScrollThumbKey] = "#2C4E63"
    };

    /// <summary>原配色（#0B0D11 / #12151B / #171B22 / #1D222B / #242A34）逐档提亮，相对关系不变。</summary>
    private static readonly Dictionary<string, string> CharcoalColors = new()
    {
        [BgKey] = "#16191F",
        [PanelKey] = "#1D2129",
        [Panel2Key] = "#232833",
        [Panel3Key] = "#2B313D",
        [BorderKey] = "#333A46",
        [BorderLightKey] = "#424B5A",
        [StageKey] = "#0B0E13",
        [TrackKey] = "#1E232C",
        [ScrollTrackKey] = "#1A1F27",
        [ScrollThumbKey] = "#3A4353"
    };

    /// <summary>设置里的存储值（字符串，避免给全局 JSON 选项加枚举转换器）。</summary>
    public static string Serialize(EditorPalette palette) =>
        palette == EditorPalette.Charcoal ? "charcoal" : "cool";

    public static EditorPalette Parse(string? value) =>
        string.Equals(value, "charcoal", StringComparison.OrdinalIgnoreCase)
            ? EditorPalette.Charcoal
            : Default;

    public static EditorPalette Toggle(EditorPalette palette) =>
        palette == EditorPalette.Charcoal ? EditorPalette.Cool : EditorPalette.Charcoal;

    /// <summary>取某套配色的色值；自绘控件（拿不到 DynamicResource）用它做兜底。</summary>
    public static Color ColorFor(EditorPalette palette, string key)
    {
        var colors = palette == EditorPalette.Charcoal ? CharcoalColors : CoolColors;
        return Color.Parse(colors.TryGetValue(key, out var hex) ? hex : "#000000");
    }

    /// <summary>把整套配色写进目标资源字典（窗口级），同名键覆盖即触发 DynamicResource 重新求值。</summary>
    public static void Apply(IResourceDictionary resources, EditorPalette palette)
    {
        var colors = palette == EditorPalette.Charcoal ? CharcoalColors : CoolColors;
        foreach (var pair in colors)
        {
            resources[pair.Key] = new SolidColorBrush(Color.Parse(pair.Value));
        }
    }
}
