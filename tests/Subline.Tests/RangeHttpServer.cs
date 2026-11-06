using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Subline.Tests;

/// <summary>
/// 测试用的极简 HTTP 服务器：只支持 HEAD / GET + 单段 Range，用于验证分片并行下载路径。
/// 刻意用 TcpListener 而不是 HttpListener —— 后者在 Windows 上需要 URL ACL / 管理员权限。
/// </summary>
internal sealed class RangeHttpServer : IDisposable
{
    private readonly TcpListener _listener;
    private readonly byte[] _payload;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _acceptLoop;

    public RangeHttpServer(byte[] payload)
    {
        _payload = payload;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _acceptLoop = Task.Run(AcceptLoopAsync);
    }

    public int Port { get; }

    public string Url => $"http://127.0.0.1:{Port}/file.bin";

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_cts.Token);
            }
            catch (Exception)
            {
                return;
            }

            _ = Task.Run(() => HandleAsync(client));
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                var head = await ReadHeadAsync(stream);
                if (head is null)
                {
                    return;
                }

                var lines = head.Split("\r\n");
                var requestLine = lines[0].Split(' ');
                var method = requestLine[0];
                var rangeHeader = lines
                    .Skip(1)
                    .FirstOrDefault(line => line.StartsWith("Range:", StringComparison.OrdinalIgnoreCase));

                var (offset, length, partial) = ParseRange(rangeHeader);
                var status = partial ? "206 Partial Content" : "200 OK";

                var builder = new StringBuilder();
                builder.Append($"HTTP/1.1 {status}\r\n");
                builder.Append("Content-Type: application/octet-stream\r\n");
                builder.Append("Accept-Ranges: bytes\r\n");
                builder.Append($"Content-Length: {length}\r\n");
                if (partial)
                {
                    builder.Append($"Content-Range: bytes {offset}-{offset + length - 1}/{_payload.Length}\r\n");
                }

                builder.Append("Connection: close\r\n\r\n");

                var header = Encoding.ASCII.GetBytes(builder.ToString());
                await stream.WriteAsync(header, _cts.Token);

                if (!string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase) && length > 0)
                {
                    await stream.WriteAsync(_payload.AsMemory(offset, length), _cts.Token);
                }

                await stream.FlushAsync(_cts.Token);
            }
            catch (Exception)
            {
                // 客户端主动断开（取消下载）会走到这里，忽略即可。
            }
        }
    }

    /// <summary>返回 (偏移, 长度, 是否 Partial)。</summary>
    private (int Offset, int Length, bool Partial) ParseRange(string? header)
    {
        if (header is null)
        {
            return (0, _payload.Length, false);
        }

        var raw = header["Range:".Length..].Trim();
        if (!raw.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
        {
            return (0, _payload.Length, false);
        }

        var spec = raw["bytes=".Length..].Split(',')[0].Trim();
        var parts = spec.Split('-');
        var start = int.TryParse(parts[0], out var s) ? s : 0;
        var end = parts.Length > 1 && int.TryParse(parts[1], out var e) ? e : _payload.Length - 1;

        start = Math.Clamp(start, 0, Math.Max(0, _payload.Length - 1));
        end = Math.Clamp(end, start, _payload.Length - 1);
        return (start, end - start + 1, true);
    }

    private async Task<string?> ReadHeadAsync(NetworkStream stream)
    {
        var buffer = new byte[8192];
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total), _cts.Token);
            if (read == 0)
            {
                return null;
            }

            total += read;
            var text = Encoding.ASCII.GetString(buffer, 0, total);
            if (text.Contains("\r\n\r\n", StringComparison.Ordinal))
            {
                return text[..text.IndexOf("\r\n\r\n", StringComparison.Ordinal)];
            }
        }

        return null;
    }

    public void Dispose()
    {
        _cts.Cancel();
        _listener.Stop();
        try
        {
            _acceptLoop.Wait(TimeSpan.FromSeconds(2));
        }
        catch (Exception)
        {
            // 关闭阶段不关心异常。
        }

        _cts.Dispose();
    }
}
