using System;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using GameCore.Abstractions;

namespace GameCore.Storage
{
    public sealed class NoOpEncryptor : IEncryptor
    {
        public byte[] Encrypt(byte[] plainBytes) => plainBytes;
        public byte[] Decrypt(byte[] cipherBytes) => cipherBytes;
    }

    /// <summary>
    /// Authenticated AES-256-CBC + HMAC-SHA256 (Encrypt-then-MAC) encryptor.
    /// Format v2: [4B magic "GCA2"] [16B random IV] [ciphertext] [32B HMAC-SHA256].
    /// Detects any single-bit tampering/corruption immediately before decrypting, while remaining backward-compatible with v1 saves.
    /// </summary>
    public sealed class AesEncryptor : IEncryptor
    {
        private static readonly byte[] MagicV2 = { (byte)'G', (byte)'C', (byte)'A', (byte)'2' };
        private const int IvLength = 16;
        private const int MacLength = 32;

        private readonly byte[] _encKey;
        private readonly byte[] _macKey;
        private readonly byte[] _legacyKey;

        public AesEncryptor(string passphrase)
        {
            if (string.IsNullOrEmpty(passphrase))
                throw new ArgumentException("Passphrase must not be empty.", nameof(passphrase));

            using var sha = SHA256.Create();
            _legacyKey = sha.ComputeHash(Encoding.UTF8.GetBytes(passphrase));
            _encKey = sha.ComputeHash(Encoding.UTF8.GetBytes("enc::" + passphrase));
            _macKey = sha.ComputeHash(Encoding.UTF8.GetBytes("mac::" + passphrase));
        }

        public byte[] Encrypt(byte[] plainBytes)
        {
            using var aes = Aes.Create();
            aes.Key = _encKey;
            aes.GenerateIV();

            byte[] cipherBytes;
            using (var ms = new MemoryStream())
            {
                using (var cs = new CryptoStream(ms, aes.CreateEncryptor(), CryptoStreamMode.Write))
                {
                    cs.Write(plainBytes, 0, plainBytes.Length);
                    cs.FlushFinalBlock();
                }
                cipherBytes = ms.ToArray();
            }

            // Build [MagicV2][IV][Cipher] then append 32-byte HMAC-SHA256
            int headerAndCipherLen = MagicV2.Length + IvLength + cipherBytes.Length;
            var output = new byte[headerAndCipherLen + MacLength];
            Buffer.BlockCopy(MagicV2, 0, output, 0, MagicV2.Length);
            Buffer.BlockCopy(aes.IV, 0, output, MagicV2.Length, IvLength);
            Buffer.BlockCopy(cipherBytes, 0, output, MagicV2.Length + IvLength, cipherBytes.Length);

            using (var hmac = new HMACSHA256(_macKey))
            {
                byte[] tag = hmac.ComputeHash(output, 0, headerAndCipherLen);
                Buffer.BlockCopy(tag, 0, output, headerAndCipherLen, MacLength);
            }

            return output;
        }

        public byte[] Decrypt(byte[] payload)
        {
            if (payload == null || payload.Length <= IvLength)
                throw new CryptographicException("Encrypted payload is truncated or invalid.");

            if (HasMagicV2(payload))
                return DecryptAuthenticatedV2(payload);

            return DecryptLegacyV1(payload);
        }

        private byte[] DecryptAuthenticatedV2(byte[] payload)
        {
            int minLen = MagicV2.Length + IvLength + MacLength + 1;
            if (payload.Length < minLen)
                throw new CryptographicException("Authenticated save payload is truncated.");

            int signedLen = payload.Length - MacLength;
            using (var hmac = new HMACSHA256(_macKey))
            {
                byte[] expectedMac = hmac.ComputeHash(payload, 0, signedLen);
                if (!ConstantTimeEquals(expectedMac, 0, payload, signedLen, MacLength))
                    throw new CryptographicException("Save integrity verification failed (file was tampered or corrupted).");
            }

            var iv = new byte[IvLength];
            Buffer.BlockCopy(payload, MagicV2.Length, iv, 0, IvLength);

            int cipherOffset = MagicV2.Length + IvLength;
            int cipherLen = signedLen - cipherOffset;

            using var aes = Aes.Create();
            aes.Key = _encKey;
            aes.IV = iv;

            using var ms = new MemoryStream(payload, cipherOffset, cipherLen);
            using var cs = new CryptoStream(ms, aes.CreateDecryptor(), CryptoStreamMode.Read);
            using var output = new MemoryStream();
            cs.CopyTo(output);
            return output.ToArray();
        }

        private byte[] DecryptLegacyV1(byte[] cipherBytes)
        {
            using var aes = Aes.Create();
            aes.Key = _legacyKey;

            var iv = new byte[IvLength];
            Buffer.BlockCopy(cipherBytes, 0, iv, 0, IvLength);
            aes.IV = iv;

            using var ms = new MemoryStream(cipherBytes, IvLength, cipherBytes.Length - IvLength);
            using var cs = new CryptoStream(ms, aes.CreateDecryptor(), CryptoStreamMode.Read);
            using var output = new MemoryStream();
            cs.CopyTo(output);
            return output.ToArray();
        }

        private static bool HasMagicV2(byte[] data)
        {
            if (data.Length < MagicV2.Length) return false;
            for (int i = 0; i < MagicV2.Length; i++)
            {
                if (data[i] != MagicV2[i]) return false;
            }
            return true;
        }

        private static bool ConstantTimeEquals(byte[] a, int aOffset, byte[] b, int bOffset, int length)
        {
            int diff = 0;
            for (int i = 0; i < length; i++)
                diff |= a[aOffset + i] ^ b[bOffset + i];
            return diff == 0;
        }
    }

    public sealed class GZipCompressor : ICompressor
    {
        public byte[] Compress(byte[] rawBytes)
        {
            using var output = new MemoryStream();
            using (var gzip = new GZipStream(output, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
                gzip.Write(rawBytes, 0, rawBytes.Length);
            return output.ToArray();
        }

        public byte[] Decompress(byte[] compressedBytes)
        {
            using var input = new MemoryStream(compressedBytes);
            using var gzip = new GZipStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            gzip.CopyTo(output);
            return output.ToArray();
        }
    }

    public interface ISaveMigrator
    {
        bool CanMigrate(Type dataType, int fromVersion);
        object Migrate(Type dataType, object data, int fromVersion);
    }
}
