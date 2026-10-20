using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Subline.Ai;
using Subline.Core;
using Subline.Media;

Console.OutputEncoding = Encoding.UTF8;

var services = new ServiceCollection();
services.AddSublineMedia();
services.AddSublineAi();

using var provider = services.BuildServiceProvider();

var command = args.Length > 0 ? args[0].ToLowerInvariant() : "help";
var options = ParseOptions(args.Skip(1));

switch (command)
{
    case "probe":
        return await ProbeAsync(provider);

    case "plan":
        return await PlanAsync(provider, options, dryRun: true);

    case "run":
        return await PlanAsync(provider, options, dryRun: false);

    case "llm":
        return await CompleteAsync(provider, options);

    case "help":
    default:
        PrintHelp();
        return 0;
}

static async Task<int> ProbeAsync(IServiceProvider provider)
{
    var locator = provider.GetRequiredService<IFFmpegLocator>();
    var toolchain = await locator.ResolveAsync();

    if (toolchain is null)
    {
        Console.WriteLine("未找到 ffmpeg；请设置 SUBLINE_FFMPEG_PATH 或把 ffmpeg 加入 PATH。");
        return 1;
    }

    Console.WriteLine($"ffmpeg : {toolchain.FfmpegPath}");
    Console.WriteLine($"ffprobe: {toolchain.FfprobePath}");
    Console.WriteLine($"version: {toolchain.Version}");
    return 0;
}

static async Task<int> PlanAsync(IServiceProvider provider, Dictionary<string, string> options, bool dryRun)
{
    if (!options.TryGetValue("input", out var input) || !options.TryGetValue("output", out var output))
    {
        Console.WriteLine("缺少参数：--input 与 --output 为必填。");
        return 2;
    }

    var kind = options.GetValueOrDefault("kind", "extract-audio").ToLowerInvariant() switch
    {
        "remux" => FfmpegPlanKind.Remux,
        "burn-in" => FfmpegPlanKind.BurnInSubtitles,
        _ => FfmpegPlanKind.ExtractAudio
    };

    var plan = new FfmpegPlan(
        kind,
        Path.GetFullPath(input),
        Path.GetFullPath(output),
        options.GetValueOrDefault("subtitle"),
        options.GetValueOrDefault("format", "wav"),
        int.TryParse(options.GetValueOrDefault("sample-rate"), out var rate) ? rate : 16000,
        int.TryParse(options.GetValueOrDefault("channels"), out var channels) ? channels : 1);

    var arguments = FfmpegArgumentBuilder.Build(plan);
    Console.WriteLine($"plan   : {kind}");
    Console.WriteLine($"args   : {string.Join(' ', arguments)}");

    if (dryRun)
    {
        Console.WriteLine("dry-run: 未执行（去掉 --dry-run 或改用 run 子命令才会真正编码）");
        return 0;
    }

    var locator = provider.GetRequiredService<IFFmpegLocator>();
    var toolchain = await locator.ResolveAsync();
    if (toolchain is null)
    {
        Console.WriteLine("未找到 ffmpeg，无法执行。");
        return 1;
    }

    var runner = provider.GetRequiredService<IFFmpegRunner>();
    var result = await runner.RunAsync(new FFmpegRequest(toolchain.FfmpegPath, arguments),
        new ConsoleProgress());

    Console.WriteLine();
    Console.WriteLine($"exit   : {result.ExitCode} canceled={result.Canceled} elapsed={result.Elapsed.TotalSeconds:0.0}s");
    if (!result.Succeeded && !string.IsNullOrWhiteSpace(result.ErrorTail))
    {
        Console.WriteLine("stderr :");
        Console.WriteLine(result.ErrorTail);
    }

    return result.Succeeded ? 0 : 1;
}

static async Task<int> CompleteAsync(IServiceProvider provider, Dictionary<string, string> options)
{
    if (!options.TryGetValue("prompt", out var prompt))
    {
        Console.WriteLine("缺少参数：--prompt 为必填。");
        return 2;
    }

    var client = provider.GetRequiredService<ILlmClient>();
    try
    {
        var response = await client.CompleteAsync(new LlmRequest(prompt, options.GetValueOrDefault("system")));
        Console.WriteLine($"model  : {response.Model}");
        Console.WriteLine(response.Content);
        return 0;
    }
    catch (Exception exception)
    {
        Console.WriteLine($"调用失败：{exception.Message}");
        return 1;
    }
}

static Dictionary<string, string> ParseOptions(IEnumerable<string> tokens)
{
    var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    string? pending = null;

    foreach (var token in tokens)
    {
        if (token.StartsWith("--", StringComparison.Ordinal))
        {
            var name = token[2..];
            if (name.Equals("dry-run", StringComparison.OrdinalIgnoreCase))
            {
                result["dry-run"] = "true";
                pending = null;
                continue;
            }

            pending = name;
            result[name] = "true";
            continue;
        }

        if (pending is not null)
        {
            result[pending] = token;
            pending = null;
        }
    }

    return result;
}

static void PrintHelp()
{
    Console.WriteLine("subline <command> [options]");
    Console.WriteLine();
    Console.WriteLine("  probe                            探测 ffmpeg/ffprobe 路径与版本");
    Console.WriteLine("  plan  --input <f> --output <f>   仅打印将要执行的 ffmpeg 参数");
    Console.WriteLine("  run   --input <f> --output <f>   执行 ffmpeg 并打印进度");
    Console.WriteLine("  llm   --prompt <text>            调用大模型（需配置密钥环境变量）");
    Console.WriteLine();
    Console.WriteLine("  通用选项：--kind remux|extract-audio|burn-in --subtitle <ass>");
    Console.WriteLine("            --format wav|flac|mp3|aac --sample-rate 16000 --channels 1");
}

internal sealed class ConsoleProgress : IProgress<FFmpegProgress>
{
    public void Report(FFmpegProgress value)
        => Console.WriteLine($"[progress] {value.OutTimeMicroseconds / 1_000_000d:0.0}s frame={value.Frame} speed={value.Speed:0.00}x");
}