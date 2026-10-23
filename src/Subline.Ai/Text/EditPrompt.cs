using System.Text.Json;
using Subline.Core;

namespace Subline.Ai.Text;

public static class EditPrompt
{
    public const string System = """
你是字幕文本校对器。输入是语音识别得到的字幕条目 JSON，每条包含 id 与 text。

任务：纠正明显的同音/近形识别错字、恢复英文大小写、补充句读标点。

严格规则：
1. 只输出一个 JSON 对象：{"edits":[...]}；没有需要修改的内容就输出 {"edits":[]}。
2. 禁止输出解释、Markdown 代码围栏、SRT、时间戳或改写后的整段文本。
3. 每条 edit 必须包含：id、type、start、end、original、replacement、reason、confidence。
4. id 必须来自输入中的条目 id。start/end 是该条 text 内的 UTF-16 下标，满足 0 <= start <= end <= text.Length。
5. original 必须与 text[start..end] 逐字符一致；insert_punct 时 start == end 且 original 为空字符串。
6. type 只能是 replace（替换错字，长度差不超过 2）、case（只改大小写，字母序列不变）、insert_punct（只插入标点或空格）。
7. confidence 为 0 到 1 的小数，低于 0.85 的修改不要输出。
8. 禁止润色、改写句式、调整语序、增删内容、翻译；不确定就不要修改。
9. 标点风格：中文用全角标点，英文用半角标点并在标点后补空格。
10. 只允许编辑 items 中列出的条目，不要编辑 context 字段的内容。
11. reason 用不超过 20 个字说明理由。
""";

    public static string BuildUserPrompt(IReadOnlyList<string> texts, IReadOnlyList<int> cueIds, string? context,
        TextEditSettings settings)
    {
        var items = new List<Dictionary<string, object?>>(texts.Count);
        for (var i = 0; i < texts.Count; i++)
        {
            items.Add(new Dictionary<string, object?>
            {
                ["id"] = cueIds[i],
                ["text"] = texts[i]
            });
        }

        var payload = new Dictionary<string, object?>
        {
            ["language"] = string.IsNullOrWhiteSpace(settings.Language) ? "auto" : settings.Language,
            ["items"] = items
        };

        if (!string.IsNullOrWhiteSpace(context))
        {
            payload["context"] = context;
        }

        if (!string.IsNullOrWhiteSpace(settings.Glossary))
        {
            payload["glossary"] = settings.Glossary;
        }

        return JsonSerializer.Serialize(payload);
    }
}