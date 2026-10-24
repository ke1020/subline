using System.Diagnostics;
using System.Text;

namespace Subline.Core.Diagnostics;

/// <summary>
/// 任务调试日志的写入契约。Ai / Media 层只依赖该抽象，不关心日志如何落盘；
/// 关闭调试模式时调用方直接传 <c>null</c>，各层无需再做判断。
/// </summary>
public interface IDebugTrace
{
    bool IsEnabled { get; }

    /// <summary>开启一个新段落，用于在日志中分组。</summary>
    void Section(string title);

    /// <summary>写入一行带相对时间戳的日志。</summary>
    void Write(string message);
}

/// <summary>
/// 在内存中收集调试日志，供调用方（App 层）在任务结束时统一落盘。
/// 实例线程安全：ffmpeg 标准错误、ASR 识别线程都可能并发写入。
/// </summary>
public sealed class DebugTrace : IDebugTrace
{
    private readonly StringBuilder _builder = new();
    private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
    private readonly object _gate = new();

    private DebugTrace()
    {
    }

    /// <summary>调试模式关闭时返回 <c>null</c>，调用方据此跳过全部采集逻辑。</summary>
    public static DebugTrace? Create(bool enabled) => enabled ? new DebugTrace() : null;

    public bool IsEnabled => true;

    public void Section(string title)
    {
        lock (_gate)
        {
            _builder.Append('\n')
                .Append("===== ")
                .Append(title)
                .Append(" =====")
                .Append('\n');
        }
    }

    public void Write(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        var elapsed = _stopwatch.Elapsed;
        var stamp = ((int)elapsed.TotalMinutes).ToString("00") + ":"
            + elapsed.Seconds.ToString("00") + "."
            + elapsed.Milliseconds.ToString("000");

        lock (_gate)
        {
            _builder.Append('[').Append(stamp).Append("] ").Append(message).Append('\n');
        }
    }

    /// <summary>取出完整文本，供写入磁盘。</summary>
    public string ToText()
    {
        lock (_gate)
        {
            return _builder.ToString();
        }
    }
}
