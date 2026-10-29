using System;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;

namespace Subline.Services;

/// <summary>
/// 单实例守卫。
/// <para>
/// 判定用命名互斥量：抢到的是首进程，抢不到的说明已有实例在跑（包括缩到托盘、看不见窗口的情况）。
/// 通知用命名管道，而不是 Windows 的窗口消息广播 —— macOS / Linux 没有 HWND，管道是三平台行为一致的通道。
/// </para>
/// <para>
/// 名字里带用户名：同一台机器上的多用户各自可以跑一个实例，互不干扰。
/// 互斥量在进程退出时由系统释放；进程崩溃留下的「被遗弃」互斥量会被下一个进程接管（见 <see cref="TryAcquire"/>）。
/// </para>
/// </summary>
internal static class SingleInstance
{
    private static Mutex? _mutex;
    private static CancellationTokenSource? _cancellation;

    /// <summary>名字里带用户名，避免不同用户之间的实例互相顶掉。</summary>
    private static string Scope => $"Subline-{Environment.UserName}";

    private static string MutexName => $"{Scope}-single-instance";

    private static string PipeName => $"{Scope}-activate";

    /// <summary>
    /// 第二个实例连上来时触发（在后台线程上调用，消费方需要自己切回 UI 线程）。
    /// </summary>
    public static event Action? ActivationRequested;

    /// <summary>
    /// 尝试成为唯一实例。返回 false 表示已有实例在跑，调用方应当通知对方后直接退出。
    /// </summary>
    public static bool TryAcquire()
    {
        try
        {
            var mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
            if (!createdNew)
            {
                // 同名互斥量已存在：可能是另一个活着的实例，也可能是上次崩溃留下的「被遗弃」互斥量。
                // WaitOne(0) 不阻塞：抢不到说明有活进程持有，抢到（或被遗弃）说明可以接管。
                var owned = false;
                try
                {
                    owned = mutex.WaitOne(0);
                }
                catch (AbandonedMutexException)
                {
                    owned = true;
                }

                if (!owned)
                {
                    mutex.Dispose();
                    return false;
                }
            }

            _mutex = mutex;
            StartListener();
            return true;
        }
        catch (Exception ex)
        {
            // 拿不到互斥量（权限、平台限制）时不阻塞启动：宁可多开，也不让应用起不来。
            Debug.WriteLine($"单实例检测失败，按多实例继续: {ex}");
            return true;
        }
    }

    /// <summary>
    /// 通知已在运行的实例把窗口叫到前台。启动瞬间首进程可能还没挂上管道，因此在超时内重试。
    /// </summary>
    public static bool NotifyExisting(int timeoutMilliseconds = 4000)
    {
        var deadline = Environment.TickCount64 + timeoutMilliseconds;
        while (Environment.TickCount64 < deadline)
        {
            try
            {
                using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
                client.Connect(500);
                using var writer = new StreamWriter(client, new UTF8Encoding(false));
                writer.WriteLine("activate");
                writer.Flush();
                return true;
            }
            catch (Exception)
            {
                Thread.Sleep(120);
            }
        }

        return false;
    }

    private static void StartListener()
    {
        _cancellation = new CancellationTokenSource();
        var token = _cancellation.Token;

        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(
                        PipeName,
                        PipeDirection.In,
                        maxNumberOfServerInstances: 1,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous);

                    await server.WaitForConnectionAsync(token).ConfigureAwait(false);
                    using var reader = new StreamReader(server, Encoding.UTF8);
                    _ = await reader.ReadToEndAsync(token).ConfigureAwait(false);

                    ActivationRequested?.Invoke();
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    // 管道被占用/被关闭之类的瞬时错误：稍等再挂一个新的监听实例。
                    Debug.WriteLine($"单实例监听异常，准备重试: {ex}");
                    try
                    {
                        await Task.Delay(200, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                }
            }
        }, token);
    }

    /// <summary>进程退出前释放监听；互斥量随进程结束由系统回收。</summary>
    public static void Shutdown()
    {
        _cancellation?.Cancel();
        _cancellation?.Dispose();
        _cancellation = null;

        _mutex?.Dispose();
        _mutex = null;
    }
}
