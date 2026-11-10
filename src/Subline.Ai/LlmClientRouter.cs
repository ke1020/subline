using Subline.Ai.Engine;
using Subline.Ai.Llm;
using Subline.Ai.Models;

namespace Subline.Ai;

/// <summary>
/// 按 profileId 前缀分派请求：<c>local:&lt;模型 id&gt;</c> 走本机 llama-server，
/// 其余（含空值 = 当前激活平台）沿用 <see cref="HttpLlmClient"/> 的远程调用。
/// </summary>
public sealed class LlmClientRouter : ILlmClient
{
    /// <summary>本地模型在「处理模型」下拉里的取值前缀，与远程平台 profile id 互不冲突。</summary>
    public const string LocalPrefix = "local:";

    private readonly HttpLlmClient _remote;
    private readonly ILocalLlmHost _local;
    private readonly IModelInstaller _installer;
    private readonly EngineCatalog _engines;

    public LlmClientRouter(HttpLlmClient remote, ILocalLlmHost local, IModelInstaller installer,
        EngineCatalog engines)
    {
        _remote = remote;
        _local = local;
        _installer = installer;
        _engines = engines;
    }

    /// <summary>把清单 id 变成「处理模型」下拉的取值。</summary>
    public static string ToLocalProfileId(string modelId) => LocalPrefix + modelId;

    /// <summary>判断取值是否为本地模型，并取出清单 id。</summary>
    public static bool TryGetLocalModelId(string? profileId, out string modelId)
    {
        modelId = string.Empty;
        if (string.IsNullOrWhiteSpace(profileId)
            || !profileId.StartsWith(LocalPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        modelId = profileId[LocalPrefix.Length..].Trim();
        return modelId.Length > 0;
    }

    public Task<LlmResponse> CompleteAsync(LlmRequest request, CancellationToken cancellationToken = default)
        => _remote.CompleteAsync(request, cancellationToken);

    public Task<LlmResponse> CompleteAsync(LlmRequest request, string profileId,
        CancellationToken cancellationToken = default)
        => TryGetLocalModelId(profileId, out var modelId)
            ? CompleteLocalAsync(request, modelId, cancellationToken)
            : _remote.CompleteAsync(request, profileId, cancellationToken);

    private async Task<LlmResponse> CompleteLocalAsync(LlmRequest request, string modelId,
        CancellationToken cancellationToken)
    {
        var model = LocalTranslateModelLocator.FindInstalled(_installer, modelId)
                    ?? throw new InvalidOperationException(
                        $"本地翻译模型未安装：{modelId}。请在「模型管理 → 本地模型」下载后再试。");

        var spec = EngineSpecs.Resolve(model.EngineId);
        // llama.cpp 只用本应用目录 tools/llamacpp 下的构建：否则 PATH / 显式路径会绕过统一安装位置。
        var runtime = _engines.Locator(spec)
                          .Resolve(null, EngineVariantPreference.Auto, managedOnly: true)
                      ?? throw new InvalidOperationException(
                          "未找到 llama.cpp 引擎：请在「模型管理 → 本地模型」安装引擎，或把它放到 tools/llamacpp 下。");

        var useGpu = !EngineLocator.IsCpuVariant(runtime.Variant);
        var session = await _local
            .EnsureAsync(runtime.ExecutablePath, model, useGpu, trace: null, cancellationToken)
            .ConfigureAwait(false);

        return await _local.CompleteAsync(session, request, cancellationToken).ConfigureAwait(false);
    }
}
