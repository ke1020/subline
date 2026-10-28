using System.Security.Cryptography;

namespace Subline.Core;

/// <summary>
/// 密钥的对称加解密：AES-256-GCM，密文布局为 <c>nonce(12) | tag(16) | ciphertext</c>。
/// 单独放在 Core 便于单测；文件读写与密钥文件权限由上层（App 的 <c>AesGcmSecretStore</c>）负责。
/// </summary>
public static class SecretCipher
{
    /// <summary>密钥长度（AES-256）。</summary>
    public const int KeySize = 32;

    /// <summary>GCM nonce 长度，12 字节是标准取值。</summary>
    public const int NonceSize = 12;

    /// <summary>GCM 认证标签长度。</summary>
    public const int TagSize = 16;

    /// <summary>生成一把新密钥。</summary>
    public static byte[] CreateKey() => RandomNumberGenerator.GetBytes(KeySize);

    /// <summary>加密并返回 <c>nonce|tag|ciphertext</c>；每次调用使用新的随机 nonce。</summary>
    public static byte[] Encrypt(byte[] plaintext, byte[] key, byte[]? associatedData = null)
    {
        ValidateKey(key);

        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[TagSize];

        using var aes = new AesGcm(key, TagSize);
        aes.Encrypt(nonce, plaintext, ciphertext, tag, associatedData);

        var payload = new byte[NonceSize + TagSize + ciphertext.Length];
        nonce.CopyTo(payload, 0);
        tag.CopyTo(payload, NonceSize);
        ciphertext.CopyTo(payload, NonceSize + TagSize);
        return payload;
    }

    /// <summary>
    /// 解密 <c>nonce|tag|ciphertext</c>。密钥不匹配、数据被篡改或长度不足都会抛
    /// <see cref="CryptographicException"/>，由调用方按「读不到密钥」处理。
    /// </summary>
    public static byte[] Decrypt(byte[] payload, byte[] key, byte[]? associatedData = null)
    {
        ValidateKey(key);

        if (payload.Length < NonceSize + TagSize)
        {
            throw new CryptographicException("密文长度不足。");
        }

        var nonce = payload.AsSpan(0, NonceSize);
        var tag = payload.AsSpan(NonceSize, TagSize);
        var ciphertext = payload.AsSpan(NonceSize + TagSize);
        var plaintext = new byte[ciphertext.Length];

        using var aes = new AesGcm(key, TagSize);
        aes.Decrypt(nonce, ciphertext, tag, plaintext, associatedData);
        return plaintext;
    }

    private static void ValidateKey(byte[] key)
    {
        if (key is null || key.Length != KeySize)
        {
            throw new ArgumentException($"密钥必须是 {KeySize} 字节。", nameof(key));
        }
    }
}
