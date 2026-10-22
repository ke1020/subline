using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Subline.Ai;

namespace Subline.Services;

public sealed class DpapiSecretStore : ISecretStore
{
    private const string FileName = "secrets.json";
    private const int CryptProtectUiForbidden = 0x1;

    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Subline.Secrets.v1");
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private readonly object _gate = new();
    private readonly Dictionary<string, string> _secrets;

    public DpapiSecretStore()
        : this(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Subline",
            FileName))
    {
    }

    public DpapiSecretStore(string filePath)
    {
        FilePath = filePath;
        _secrets = Load(filePath);
    }

    public string FilePath { get; }

    public string? GetSecret(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        lock (_gate)
        {
            return _secrets.TryGetValue(name, out var protectedValue) ? Unprotect(protectedValue) : null;
        }
    }

    public bool HasSecret(string name) => !string.IsNullOrWhiteSpace(GetSecret(name));

    public void SetSecret(string name, string value)
    {
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrEmpty(value))
        {
            return;
        }

        var protectedValue = Protect(value);
        lock (_gate)
        {
            _secrets[name] = protectedValue;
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
    }

    private static string Protect(string value)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("当前系统暂不支持加密存储密钥。");
        }

        return Convert.ToBase64String(ProtectBytes(Encoding.UTF8.GetBytes(value)));
    }

    private static string? Unprotect(string protectedValue)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        try
        {
            var bytes = Convert.FromBase64String(protectedValue);
            return Encoding.UTF8.GetString(UnprotectBytes(bytes));
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException)
        {
            return null;
        }
    }

    private static byte[] ProtectBytes(byte[] data)
    {
        var input = CreateBlob(data);
        var entropy = CreateBlob(Entropy);
        DataBlob output = default;
        try
        {
            if (!CryptProtectData(ref input, null, ref entropy, IntPtr.Zero, IntPtr.Zero,
                    CryptProtectUiForbidden, out output))
            {
                throw new CryptographicException(Marshal.GetLastWin32Error());
            }

            return CopyBlob(output);
        }
        finally
        {
            FreeBlob(ref input);
            FreeBlob(ref entropy);
            if (output.Data != IntPtr.Zero)
            {
                LocalFree(output.Data);
            }
        }
    }

    private static byte[] UnprotectBytes(byte[] data)
    {
        var input = CreateBlob(data);
        var entropy = CreateBlob(Entropy);
        DataBlob output = default;
        IntPtr description = IntPtr.Zero;
        try
        {
            if (!CryptUnprotectData(ref input, out description, ref entropy, IntPtr.Zero, IntPtr.Zero,
                    CryptProtectUiForbidden, out output))
            {
                throw new CryptographicException(Marshal.GetLastWin32Error());
            }

            return CopyBlob(output);
        }
        finally
        {
            FreeBlob(ref input);
            FreeBlob(ref entropy);
            if (description != IntPtr.Zero)
            {
                LocalFree(description);
            }

            if (output.Data != IntPtr.Zero)
            {
                LocalFree(output.Data);
            }
        }
    }

    private static DataBlob CreateBlob(byte[] data)
    {
        var blob = new DataBlob { Size = data.Length, Data = Marshal.AllocHGlobal(data.Length) };
        Marshal.Copy(data, 0, blob.Data, data.Length);
        return blob;
    }

    private static byte[] CopyBlob(DataBlob blob)
    {
        var bytes = new byte[blob.Size];
        Marshal.Copy(blob.Data, bytes, 0, blob.Size);
        return bytes;
    }

    private static void FreeBlob(ref DataBlob blob)
    {
        if (blob.Data != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(blob.Data);
            blob.Data = IntPtr.Zero;
            blob.Size = 0;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int Size;
        public IntPtr Data;
    }

    private sealed class SecretFile
    {
        public int Version { get; set; } = 1;

        public Dictionary<string, string> Secrets { get; set; } = new();
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(ref DataBlob dataIn, string? description,
        ref DataBlob optionalEntropy, IntPtr reserved, IntPtr prompt, int flags, out DataBlob dataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(ref DataBlob dataIn, out IntPtr description,
        ref DataBlob optionalEntropy, IntPtr reserved, IntPtr prompt, int flags, out DataBlob dataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr handle);
}