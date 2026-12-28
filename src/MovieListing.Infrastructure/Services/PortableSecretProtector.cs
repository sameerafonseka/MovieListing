using System.Security.Cryptography;
using System.Text;

namespace MovieListing.Infrastructure.Services;

/// <summary>
/// Encrypts saved API keys with AES-GCM using a random key kept in the app data folder (secret.key).
/// The same files therefore work on Windows and in a Linux container sharing that folder, unlike Windows DPAPI.
/// </summary>
public sealed class PortableSecretProtector
{
    public const string KeyFileName = "secret.key";
    private const string TokenPrefix = "v1.";
    private const int KeySize = 32;
    private const int NonceSize = 12;
    private const int TagSize = 16;

    private readonly string _keyPath;
    private readonly object _sync = new();
    private byte[]? _key;

    public PortableSecretProtector(string appDataDirectory)
    {
        _keyPath = Path.Combine(appDataDirectory, KeyFileName);
    }

    public string Protect(string plaintext, byte[] associatedData)
    {
        var key = GetOrCreateKey();
        var plainBytes = Encoding.UTF8.GetBytes(plaintext);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var cipher = new byte[plainBytes.Length];
        var tag = new byte[TagSize];

        using (var aes = new AesGcm(key, TagSize))
        {
            aes.Encrypt(nonce, plainBytes, cipher, tag, associatedData);
        }

        var payload = new byte[NonceSize + TagSize + cipher.Length];
        Buffer.BlockCopy(nonce, 0, payload, 0, NonceSize);
        Buffer.BlockCopy(tag, 0, payload, NonceSize, TagSize);
        Buffer.BlockCopy(cipher, 0, payload, NonceSize + TagSize, cipher.Length);
        return TokenPrefix + Convert.ToBase64String(payload);
    }

    public bool TryUnprotect(string token, byte[] associatedData, out string plaintext)
    {
        plaintext = string.Empty;
        if (!token.StartsWith(TokenPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            var payload = Convert.FromBase64String(token[TokenPrefix.Length..]);
            if (payload.Length < NonceSize + TagSize)
            {
                return false;
            }

            var key = TryReadKey();
            if (key is null)
            {
                return false;
            }

            var nonce = payload.AsSpan(0, NonceSize);
            var tag = payload.AsSpan(NonceSize, TagSize);
            var cipher = payload.AsSpan(NonceSize + TagSize);
            var plain = new byte[cipher.Length];
            using (var aes = new AesGcm(key, TagSize))
            {
                aes.Decrypt(nonce, cipher, tag, plain, associatedData);
            }

            plaintext = Encoding.UTF8.GetString(plain);
            return true;
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or ArgumentException)
        {
            return false;
        }
    }

    private byte[]? TryReadKey()
    {
        lock (_sync)
        {
            if (_key is not null)
            {
                return _key;
            }

            if (!File.Exists(_keyPath))
            {
                return null;
            }

            try
            {
                var key = File.ReadAllBytes(_keyPath);
                return key.Length == KeySize ? _key = key : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }

    private byte[] GetOrCreateKey()
    {
        lock (_sync)
        {
            if (_key is not null)
            {
                return _key;
            }

            if (File.Exists(_keyPath))
            {
                var existing = File.ReadAllBytes(_keyPath);
                if (existing.Length != KeySize)
                {
                    throw new InvalidOperationException($"{KeyFileName} in the app data folder is not a valid MovieListing encryption key.");
                }

                return _key = existing;
            }

            var directory = Path.GetDirectoryName(_keyPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var key = RandomNumberGenerator.GetBytes(KeySize);
            var temp = _keyPath + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllBytes(temp, key);
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
                }

                try
                {
                    File.Move(temp, _keyPath, overwrite: false);
                }
                catch (IOException) when (File.Exists(_keyPath))
                {
                    // Another host sharing the folder created the key first.
                    var other = File.ReadAllBytes(_keyPath);
                    if (other.Length != KeySize)
                    {
                        throw new InvalidOperationException($"{KeyFileName} in the app data folder is not a valid MovieListing encryption key.");
                    }

                    return _key = other;
                }

                return _key = key;
            }
            finally
            {
                try
                {
                    if (File.Exists(temp))
                    {
                        File.Delete(temp);
                    }
                }
                catch (IOException)
                {
                }
            }
        }
    }
}
