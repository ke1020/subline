using Subline.Ai.Models;

namespace Subline.Ai.Llm;

/// <summary>已安装的本地翻译模型：清单 id、显示名、GGUF 路径与承载它的引擎 id。</summary>
public sealed record LocalTranslateModel(string Id, string Name, string ModelPath, string EngineId);

/// <summary>
/// 本地翻译模型一律来自模型清单（<c>models.json</c>）里 <c>kind=translate</c> 且已安装的条目：
/// 目录固定为 <c>&lt;模型根&gt;/translate/&lt;id&gt;</c>，由模型管理页下载安装。
/// </summary>
public static class LocalTranslateModelLocator
{
    /// <summary>列出清单里已安装的翻译模型；未安装的条目不出现在「处理模型」下拉中。</summary>
    public static IReadOnlyList<LocalTranslateModel> ScanInstalled(IModelInstaller installer)
    {
        var models = new List<LocalTranslateModel>();

        foreach (var descriptor in ModelCatalog.All)
        {
            if (descriptor.Kind != ModelKind.Translate)
            {
                continue;
            }

            if (Resolve(installer, descriptor) is { } model)
            {
                models.Add(model);
            }
        }

        return models
            .OrderBy(model => model.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    /// <summary>按清单 id（即模型目录名）查找已安装的翻译模型；未安装返回 null。</summary>
    public static LocalTranslateModel? FindInstalled(IModelInstaller installer, string? modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId))
        {
            return null;
        }

        var descriptor = ModelCatalog.Find(modelId.Trim());
        return descriptor is null || descriptor.Kind != ModelKind.Translate
            ? null
            : Resolve(installer, descriptor);
    }

    private static LocalTranslateModel? Resolve(IModelInstaller installer, ModelDescriptor descriptor)
    {
        if (!installer.IsInstalled(descriptor))
        {
            return null;
        }

        var modelPath = Path.Combine(installer.GetModelPath(descriptor), descriptor.FileName);
        return File.Exists(modelPath)
            ? new LocalTranslateModel(descriptor.Id, descriptor.Name, modelPath, descriptor.EngineId)
            : null;
    }
}
