using Subline.Ai.Models;
using Subline.Core;
using Xunit;

namespace Subline.Tests;

/// <summary>
/// 模型清单的换代约定：Cohere Transcribe 2 / Nano 正常出现在下载列表，
/// 旧版 <c>cohere-transcribe-q4_k</c> 标 hidden 退出列表，但清单与识别登记仍保留，
/// 装过旧版的用户不会被强制换模型。
/// </summary>
public sealed class ModelCatalogTests
{
    [Theory]
    [InlineData(AsrModelCatalog.CohereTranscribe2)]
    [InlineData(AsrModelCatalog.CohereTranscribe2Nano)]
    public void CohereTranscribe2IsSelectable(string modelId)
    {
        Assert.Contains(modelId, AsrModelCatalog.SupportedModelIds);
        Assert.Equal(modelId, AsrModelCatalog.NormalizeModelId(modelId));
        Assert.True(AsrModelCatalog.IsCrispAsr(modelId));
        Assert.True(AsrModelCatalog.SupportsNativePunctuation(modelId));

        var descriptor = ModelCatalog.Find(modelId);
        Assert.NotNull(descriptor);
        var model = descriptor!;
        Assert.Equal(ModelKind.Asr, model.Kind);
        Assert.False(model.Hidden);
        Assert.Equal("asr", model.Subdirectory);
        Assert.EndsWith(".gguf", model.FileName, StringComparison.Ordinal);
        Assert.True(model.SizeBytes > 0);
        Assert.Contains(model, ModelCatalog.Visible);
    }

    [Fact]
    public void LegacyCohereTranscribeIsHiddenButStillSupported()
    {
        const string legacy = AsrModelCatalog.CohereTranscribe;

        Assert.Contains(legacy, AsrModelCatalog.SupportedModelIds);
        Assert.Equal(legacy, AsrModelCatalog.NormalizeModelId(legacy));
        Assert.True(AsrModelCatalog.IsCrispAsr(legacy));

        var descriptor = ModelCatalog.Find(legacy);
        Assert.NotNull(descriptor);
        Assert.True(descriptor!.Hidden);
        Assert.Contains(descriptor, ModelCatalog.All);
        Assert.DoesNotContain(ModelCatalog.Visible, model => model.Id == legacy);
    }

    [Fact]
    public void VisibleCatalogNeverContainsHiddenEntries()
    {
        Assert.All(ModelCatalog.Visible,
            model => Assert.Contains(ModelCatalog.All, entry => entry.Id == model.Id));
        Assert.DoesNotContain(ModelCatalog.Visible, model => model.Hidden);
    }

    /// <summary>
    /// 转写参数面板的模型下拉直接读 <c>languages</c> 作为注解，
    /// 不能再写 <c>multilingual</c> 这种占位值，否则用户只看到「多语言」。
    /// </summary>
    [Fact]
    public void AsrModelsDeclareConcreteLanguages()
    {
        var asrModels = ModelCatalog.All.Where(model => model.Kind == ModelKind.Asr).ToArray();
        Assert.NotEmpty(asrModels);
        Assert.All(asrModels, model =>
        {
            Assert.NotEmpty(model.Languages);
            Assert.DoesNotContain("multilingual", model.Languages, StringComparer.OrdinalIgnoreCase);
            Assert.Equal(model.Languages.Count,
                model.Languages.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        });

        Assert.Equal(14, ModelCatalog.Find(AsrModelCatalog.CohereTranscribe2)!.Languages.Count);
        Assert.Equal(14, ModelCatalog.Find(AsrModelCatalog.CohereTranscribe2Nano)!.Languages.Count);
        Assert.Equal(25, ModelCatalog.Find(AsrModelCatalog.ParakeetTdt06BV3Crisp)!.Languages.Count);
    }
}
