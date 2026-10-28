using Subline.Services;
using Xunit;

namespace Subline.Tests;

/// <summary>
/// 非 Windows 的密钥存储（TASK-007）：AES-256-GCM + 同目录 0600 密钥文件。
/// 这里钉住「写入后能读回」「文件里没有明文」「密钥文件被写坏还能启动」三件事，
/// 因为它们在 Linux / macOS 上出问题就是「API Key 丢了 / 应用起不来」。
/// </summary>
public sealed class SecretStoreTests
{
    private static AesGcmSecretStore CreateStore(TestWorkspace workspace) =>
        new(workspace.Combine("secrets.json"), workspace.Combine("secrets.key"));

    [Fact]
    public void 保存的密钥在重启后仍可读回()
    {
        using var workspace = new TestWorkspace();
        var store = CreateStore(workspace);

        store.SetSecret("llm", "sk-test-1234567890");
        store.SetSecret("tts", "tts-token");

        var reopened = CreateStore(workspace);

        Assert.Equal("sk-test-1234567890", reopened.GetSecret("llm"));
        Assert.Equal("tts-token", reopened.GetSecret("tts"));
        Assert.True(reopened.HasSecret("llm"));
    }

    [Fact]
    public void 密文文件里不含明文()
    {
        using var workspace = new TestWorkspace();
        var store = CreateStore(workspace);
        const string secret = "sk-plain-text-must-not-appear";

        store.SetSecret("llm", secret);

        var content = File.ReadAllText(store.FilePath);

        Assert.DoesNotContain(secret, content, StringComparison.Ordinal);
        Assert.Contains("v1:", content, StringComparison.Ordinal);
    }

    [Fact]
    public void 同一个值两次写入的密文不同()
    {
        using var workspace = new TestWorkspace();
        var store = CreateStore(workspace);

        store.SetSecret("llm", "same-value");
        var first = File.ReadAllText(store.FilePath);

        store.SetSecret("llm", "same-value");
        var second = File.ReadAllText(store.FilePath);

        // 每次加密用新 nonce：两次密文必须不一样，否则说明 nonce 复用了。
        Assert.NotEqual(first, second);
        Assert.Equal("same-value", store.GetSecret("llm"));
    }

    [Fact]
    public void 删除后读不到且不留在文件里()
    {
        using var workspace = new TestWorkspace();
        var store = CreateStore(workspace);
        store.SetSecret("llm", "sk-to-delete");

        store.DeleteSecret("llm");

        Assert.Null(store.GetSecret("llm"));
        Assert.False(store.HasSecret("llm"));
        Assert.DoesNotContain("sk-to-delete", File.ReadAllText(store.FilePath), StringComparison.Ordinal);
    }

    [Fact]
    public void 不存在的键与空参数都返回空()
    {
        using var workspace = new TestWorkspace();
        var store = CreateStore(workspace);

        store.SetSecret("  ", "value");
        store.SetSecret("empty", "");

        Assert.Null(store.GetSecret("missing"));
        Assert.Null(store.GetSecret(""));
        Assert.Null(store.GetSecret("empty"));
    }

    [Fact]
    public void 密钥文件是32字节且Unix上仅本人可读写()
    {
        using var workspace = new TestWorkspace();
        var store = CreateStore(workspace);
        store.SetSecret("llm", "value");

        var key = File.ReadAllBytes(store.KeyPath);
        Assert.Equal(32, key.Length);
        Assert.Contains(key, b => b != 0);

        if (OperatingSystem.IsWindows())
        {
            return; // Windows 没有 POSIX 权限位，DPAPI 才是那边的实现。
        }

        var mode = File.GetUnixFileMode(store.KeyPath);
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode);
    }

    [Fact]
    public void 密钥文件被写坏时重新生成而不是抛异常()
    {
        using var workspace = new TestWorkspace();
        var store = CreateStore(workspace);
        store.SetSecret("llm", "old-value");

        // 模拟写一半断电：密钥文件只剩 5 个字节。
        File.WriteAllBytes(store.KeyPath, [1, 2, 3, 4, 5]);

        var reopened = CreateStore(workspace);
        reopened.SetSecret("llm", "new-value");

        Assert.Equal(32, File.ReadAllBytes(store.KeyPath).Length);
        Assert.Equal("new-value", reopened.GetSecret("llm"));
    }

    [Fact]
    public void 旧版DPAPI密文按没有密钥处理()
    {
        using var workspace = new TestWorkspace();
        var store = CreateStore(workspace);
        workspace.WriteFile("secrets.json",
            """{"version":2,"secrets":{"llm":"AQAAANcmnd8BFdERjHoAwE/Cl+sBAAAA"}}""");

        var reopened = CreateStore(workspace);

        // 非 v1: 前缀的条目读不出来，但不能把整个文件当成损坏。
        Assert.Null(reopened.GetSecret("llm"));
        reopened.SetSecret("llm", "fresh");
        Assert.Equal("fresh", reopened.GetSecret("llm"));
    }
}
