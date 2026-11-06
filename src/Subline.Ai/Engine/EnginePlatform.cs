using System.Runtime.InteropServices;

namespace Subline.Ai.Engine;

/// <summary>
/// 平台约定的唯一来源：RID 目录名。可执行文件名、变体优先级属于具体引擎，见 <see cref="EngineSpec"/>。
/// </summary>
public static class EnginePlatform
{
    /// <summary>RID（win-x64 / linux-x64 / osx-arm64 / osx-x64 …），用于 tools/&lt;engine&gt;/&lt;rid&gt; 目录。</summary>
    public static string Rid { get; } = ResolveRid();

    public static string ResolveRid()
    {
        var architecture = RuntimeInformation.ProcessArchitecture;

        if (OperatingSystem.IsWindows())
        {
            return architecture switch
            {
                Architecture.Arm64 => "win-arm64",
                Architecture.X86 => "win-x86",
                _ => "win-x64",
            };
        }

        if (OperatingSystem.IsMacOS())
        {
            return architecture == Architecture.Arm64 ? "osx-arm64" : "osx-x64";
        }

        if (OperatingSystem.IsLinux())
        {
            return architecture switch
            {
                Architecture.Arm64 => "linux-arm64",
                Architecture.Arm => "linux-arm",
                _ => "linux-x64",
            };
        }

        return "unknown";
    }
}
