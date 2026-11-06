using Subline.Core;

namespace Subline.Ai.Engine;

/// <summary>
/// 引擎注册表：按 <see cref="EngineSpec"/> 提供清单、安装器与定位器，全部为进程内单例。
/// 清单解析失败时只降级该引擎（不能下载、只能手动放置），不影响其它引擎与应用启动。
/// </summary>
public sealed class EngineCatalog
{
    private readonly Dictionary<string, EngineManifest> _manifests = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, EngineInstaller> _installers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, EngineLocator> _locators = new(StringComparer.OrdinalIgnoreCase);

    public EngineCatalog(NetworkOptions network, string? baseDirectory = null)
    {
        foreach (var spec in EngineSpecs.All)
        {
            EngineManifest manifest;
            try
            {
                manifest = EngineManifest.LoadDefault(spec, baseDirectory);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or
                                           System.Text.Json.JsonException or UnauthorizedAccessException)
            {
                manifest = EngineManifest.Empty(spec);
            }

            _manifests[spec.Id] = manifest;
            _installers[spec.Id] = new EngineInstaller(spec, manifest, network, baseDirectory);
            _locators[spec.Id] = new EngineLocator(spec, baseDirectory);
        }
    }

    public EngineManifest Manifest(EngineSpec spec) => _manifests[spec.Id];

    public EngineInstaller Installer(EngineSpec spec) => _installers[spec.Id];

    public EngineLocator Locator(EngineSpec spec) => _locators[spec.Id];

    public EngineManifest Manifest(string? engineId) => Manifest(EngineSpecs.Resolve(engineId));

    public EngineInstaller Installer(string? engineId) => Installer(EngineSpecs.Resolve(engineId));

    public EngineLocator Locator(string? engineId) => Locator(EngineSpecs.Resolve(engineId));
}
