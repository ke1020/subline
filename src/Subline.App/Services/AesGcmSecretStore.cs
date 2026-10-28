using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Subline.Ai;
using Subline.Core;

namespace Subline.Services;

/// <summary>
/// 非 Windows 平台的密钥存储：AES-256-GCM 加密，密钥放在同目录的 <c>secrets.key</c>（Unix 上 0600）。
/// 这**不是** OS 级保护（Keychain / libsecret 那类），只保证「配置文件被随手翻看或误提交」时不会泄露明文；
/// 目录整体被复制走时保护力有限。取舍与后续替换方案见 docs/features/多分辨率多平台修复清单.md 的 TASK-007。
/// </summary>
public sealed class AesGcmSecretStore : ISecretStore
{
    private const string FileName = "secrets.json";
    private const string KeyFileName = "secrets.key";
    private const string CipherPrefix = "v1:";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private readonly object _gate = new();
    private readonly Dictionary<string, string> _secrets;
    private readonly byte[] _key;

    public AesGcmSecretStore()
        : this(DefaultFilePath, DefaultKeyPath)
    {
    }

    public AesGcmSecretStore(string filePath, string keyPath)
    {
        FilePath = filePath;
        KeyPath = keyPath;
        _key = LoadOrCreateKey(keyPath);
        _secrets = Load(filePath);
    }

    public string FilePath { get; }

    public string KeyPath { get; }

    private static string DefaultFilePath => Path.Combine(AppPaths.UserDataRoot, FileName);

    private static string DefaultKeyPath => Path.Combine(AppPaths.UserDataRoot, KeyFileName);

    public string? GetSecret(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        lock (_gate)
        {
            return _secrets.TryGetValue(name, out var cipherText) ? Unprotect(cipherText) : null;
        }
    }

    public bool HasSecret(string name) => !string.IsNullOrWhiteSpace(GetSecret(name));

    public void SetSecret(string name, string value)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrEmpty(value))
        {
            return;
        }

        var cipherText = Protect(value);
        lock (_gate)
        {
            _secrets[name] = cipherText;
            Save();
        }
    }

    public void DeleteSecret(string name)
    {
        lock (_gate)
        {
            if (_secrets.Remove(name))
            {
                Save();
            }
        }
    }

    private string Protect(string value)
    {
        var payload = SecretCipher.Encrypt(Encoding.UTF8.GetBytes(value), _key);
        return CipherPrefix + Convert.ToBase64String(payload);
    }

    private string? Unprotect(string cipherText)
    {
        if (!cipherText.StartsWith(CipherPrefix, StringComparison.Ordinal))
        {
            // Windows 上用 DPAPI 写过的旧文件在这里读不出来，按「没有密钥」处理。
            return null;
        }

        try
        {
            var payload = Convert.FromBase64String(cipherText[CipherPrefix.Length..]);
            return Encoding.UTF8.GetString(SecretCipher.Decrypt(payload, _key));
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or ArgumentException)
        {
            return null;
        }
    }

    private static byte[] LoadOrCreateKey(string keyPath)
    {
        var directory = Path.GetDirectoryName(keyPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        if (TryReadKey(keyPath) is { } existing)
        {
            return existing;
        }

        var key = SecretCipher.CreateKey();
        if (TryWriteKey(keyPath, key, overwrite: false))
        {
            return key;
        }

        // 另一个进程刚创建好：读回它写的那把，避免两边各用一把密钥。
        if (TryReadKey(keyPath) is { } shared)
        {
            return shared;
        }

        // 文件在、但内容不是合法的 32 字节密钥（写一半断电 / 手工建了空文件）：
        // 覆盖成新密钥。旧密文解不开会按「没有密钥」处理，总好过启动即崩溃。
        if (TryWriteKey(keyPath, key, overwrite: true))
        {
            return key;
        }

        throw new IOException($"密钥文件既无法创建也无法读取：{keyPath}");
    }

    private static bool TryWriteKey(string keyPath, byte[] key, bool overwrite)
    {
        try
        {
            using var stream = new FileStream(keyPath,
                overwrite ? FileMode.Create : FileMode.CreateNew, FileAccess.Write, FileShare.None);
            stream.Write(key);
            stream.Flush(flushToDisk: true);
            RestrictPermissions(keyPath);
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static byte[]? TryReadKey(string keyPath)
    {
        try
        {
            if (!File.Exists(keyPath))
            {
                return null;
            }

            var key = File.ReadAllBytes(keyPath);
            return key.Length == SecretCipher.KeySize ? key : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Unix 上把密钥文件收紧到 0600：只有当前用户可读写。</summary>
    private static void RestrictPermissions(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // 某些文件系统（FAT / 网络盘）不支持 POSIX 权限：加密本身仍然有效，只是权限收紧失败。
        }
    }

    private static Dictionary<string, string> Load(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return new Dictionary<string, string>(StringComparer.Ordinal);
            }

            var json = File.ReadAllText(path).TrimStart('\uFEFF');
            var file = JsonSerializer.Deserialize<SecretFile>(json, JsonOptions);
            return file?.Secrets is null
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : new Dictionary<string, string>(file.Secrets, StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }
    }

    private void Save()
    {
        var directory = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = JsonSerializer.Serialize(new SecretFile { Secrets = _secrets }, JsonOptions);
        var tempPath = FilePath + ".tmp";
        File.WriteAllText(tempPath, json, new UTF8Encoding(false));
        File.Move(tempPath, FilePath, overwrite: true);
        RestrictPermissions(FilePath);
    }

    private sealed class SecretFile
    {
        public int Version { get; set; } = 2;

        public Dictionary<string, string> Secrets { get; set; } = new();
    }
}

/// <summary>按平台选择密钥存储实现：Windows 走 DPAPI，其它平台走 AES-GCM 文件。</summary>
public static class SecretStores
{
    public static ISecretStore CreateDefault() => OperatingSystem.IsWindows()
        ? new DpapiSecretStore()
        : new AesGcmSecretStore();
}
