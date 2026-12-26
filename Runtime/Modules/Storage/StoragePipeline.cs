using System;
using System.Collections.Generic;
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
    /// Authenticated AES-256-CBC + HMAC-SHA256 (Encrypt-then-MAC) encryptor with PBKDF2 key derivation.
    /// Format v3: [4B magic "GCA3"] [4B PBKDF2 iterations, little-endian] [16B salt] [16B random IV] [ciphertext] [32B HMAC-SHA256].
    /// The salt and iteration count travel inside the payload, so exported saves (cloud sync) decrypt on any device.
    /// Still reads v2 ("GCA2", single SHA-256 keys) and v1 (unauthenticated) saves; every new write is v3.
    /// NOTE: this protects saves against casual editing and corruption. A passphrase shipped inside the client can always be
    /// extracted by a determined attacker, so validate anything valuable (currency, purchases) on a server.
    /// </summary>
    public sealed class AesEncryptor : IEncryptor
    {
        /// <summary>
        /// Default PBKDF2-HMAC-SHA256 iteration count. Keys are derived once per salt and cached, so the cost
        /// (tens of milliseconds on low-end phones) is normally paid once per session, not once per save.
        /// </summary>
        public const int DefaultKdfIterations = 20000;

        private const int MinKdfIterations = 1000;
        private const int MaxKdfIterations = 2000000; // rejects tampered headers that would stall the device
        private const int MaxCachedKeySets = 8;

        private static readonly byte[] MagicV2 = { (byte)'G', (byte)'C', (byte)'A', (byte)'2' };
        private static readonly byte[] MagicV3 = { (byte)'G', (byte)'C', (byte)'A', (byte)'3' };
        private const int MagicLength = 4;
        private const int IterationsLength = 4;
        private const int SaltLength = 16;
        private const int IvLength = 16;
        private const int MacLength = 32;
        private const int V3HeaderLength = MagicLength + IterationsLength + SaltLength + IvLength;

        private sealed class KeySet
        {
            public byte[] Salt;
            public int Iterations;
            public byte[] EncKey;
            public byte[] MacKey;
        }

        private readonly byte[] _passphraseBytes;
        private readonly int _iterations;

        // Legacy keys, only used to read saves written before v3.
        private readonly byte[] _v2EncKey;
        private readonly byte[] _v2MacKey;
        private readonly byte[] _legacyKey;

        // SaveAsync/LoadAsync run this class on the thread pool, so key state is guarded by a lock.
        private readonly object _keyLock = new object();
        private readonly List<KeySet> _keyCache = new List<KeySet>(2);
        private KeySet _activeKeys;

        public AesEncryptor(string passphrase, int kdfIterations = DefaultKdfIterations)
        {
            if (string.IsNullOrEmpty(passphrase))
                throw new ArgumentException("Passphrase must not be empty.", nameof(passphrase));
            if (kdfIterations < MinKdfIterations || kdfIterations > MaxKdfIterations)
                throw new ArgumentOutOfRangeException(nameof(kdfIterations),
                    $"PBKDF2 iterations must be between {MinKdfIterations} and {MaxKdfIterations}.");

            _passphraseBytes = Encoding.UTF8.GetBytes(passphrase);
            _iterations = kdfIterations;

            using var sha = SHA256.Create();
            _legacyKey = sha.ComputeHash(_passphraseBytes);
            _v2EncKey = sha.ComputeHash(Encoding.UTF8.GetBytes("enc::" + passphrase));
            _v2MacKey = sha.ComputeHash(Encoding.UTF8.GetBytes("mac::" + passphrase));
        }

        public byte[] Encrypt(byte[] plainBytes)
        {
            if (plainBytes == null) throw new ArgumentNullException(nameof(plainBytes));

            KeySet keys = GetActiveKeys();

            byte[] iv;
            byte[] cipherBytes;
            using (var aes = Aes.Create())
            {
                aes.Key = keys.EncKey;
                aes.GenerateIV();
                iv = aes.IV;

                using var ms = new MemoryStream();
                using (var cs = new CryptoStream(ms, aes.CreateEncryptor(), CryptoStreamMode.Write))
                {
                    cs.Write(plainBytes, 0, plainBytes.Length);
                    cs.FlushFinalBlock();
                }
                cipherBytes = ms.ToArray();
            }

            int signedLen = V3HeaderLength + cipherBytes.Length;
            var output = new byte[signedLen + MacLength];
            int offset = 0;
            Buffer.BlockCopy(MagicV3, 0, output, offset, MagicLength);
            offset += MagicLength;
            WriteInt32LittleEndian(output, offset, keys.Iterations);
            offset += IterationsLength;
            Buffer.BlockCopy(keys.Salt, 0, output, offset, SaltLength);
            offset += SaltLength;
            Buffer.BlockCopy(iv, 0, output, offset, IvLength);
            offset += IvLength;
            Buffer.BlockCopy(cipherBytes, 0, output, offset, cipherBytes.Length);

            using (var hmac = new HMACSHA256(keys.MacKey))
            {
                byte[] tag = hmac.ComputeHash(output, 0, signedLen);
                Buffer.BlockCopy(tag, 0, output, signedLen, MacLength);
            }

            return output;
        }

        internal static bool HasHeader(byte[] payload) => HasMagic(payload, MagicV3) || HasMagic(payload, MagicV2);

        public byte[] Decrypt(byte[] payload)
        {
            if (payload == null || payload.Length <= IvLength)
                throw new CryptographicException("Encrypted payload is truncated or invalid.");

            if (HasMagic(payload, MagicV3))
                return DecryptAuthenticatedV3(payload);

            if (HasMagic(payload, MagicV2))
                return DecryptAuthenticatedV2(payload);

            return DecryptLegacyV1(payload);
        }

        private byte[] DecryptAuthenticatedV3(byte[] payload)
        {
            int minLen = V3HeaderLength + MacLength + 1;
            if (payload.Length < minLen)
                throw new CryptographicException("Authenticated save payload is truncated.");

            int iterations = ReadInt32LittleEndian(payload, MagicLength);
            if (iterations < MinKdfIterations || iterations > MaxKdfIterations)
                throw new CryptographicException("Save header is invalid (file was tampered or corrupted).");

            var salt = new byte[SaltLength];
            Buffer.BlockCopy(payload, MagicLength + IterationsLength, salt, 0, SaltLength);

            KeySet keys = GetKeys(salt, iterations);

            int signedLen = payload.Length - MacLength;
            VerifyMac(keys.MacKey, payload, signedLen);

            byte[] plain = DecryptCbc(keys.EncKey, payload, MagicLength + IterationsLength + SaltLength, V3HeaderLength, signedLen - V3HeaderLength);

            // Keep writing with the salt of the save we just authenticated, so a normal session derives keys only once.
            if (iterations == _iterations)
            {
                lock (_keyLock)
                {
                    if (_activeKeys == null)
                        _activeKeys = keys;
                }
            }

            return plain;
        }

        private byte[] DecryptAuthenticatedV2(byte[] payload)
        {
            int minLen = MagicLength + IvLength + MacLength + 1;
            if (payload.Length < minLen)
                throw new CryptographicException("Authenticated save payload is truncated.");

            int signedLen = payload.Length - MacLength;
            VerifyMac(_v2MacKey, payload, signedLen);

            int cipherOffset = MagicLength + IvLength;
            return DecryptCbc(_v2EncKey, payload, MagicLength, cipherOffset, signedLen - cipherOffset);
        }

        private byte[] DecryptLegacyV1(byte[] cipherBytes)
        {
            return DecryptCbc(_legacyKey, cipherBytes, 0, IvLength, cipherBytes.Length - IvLength);
        }

        private KeySet GetActiveKeys()
        {
            lock (_keyLock)
            {
                if (_activeKeys == null)
                {
                    var salt = new byte[SaltLength];
                    using (var rng = RandomNumberGenerator.Create())
                        rng.GetBytes(salt);
                    _activeKeys = GetKeysLocked(salt, _iterations);
                }
                return _activeKeys;
            }
        }

        private KeySet GetKeys(byte[] salt, int iterations)
        {
            lock (_keyLock)
                return GetKeysLocked(salt, iterations);
        }

        private KeySet GetKeysLocked(byte[] salt, int iterations)
        {
            for (int i = 0; i < _keyCache.Count; i++)
            {
                var cached = _keyCache[i];
                if (cached.Iterations == iterations && BytesEqual(cached.Salt, salt))
                    return cached;
            }

            byte[] derived;
            using (var kdf = new Rfc2898DeriveBytes(_passphraseBytes, salt, iterations, HashAlgorithmName.SHA256))
                derived = kdf.GetBytes(64);

            var keys = new KeySet
            {
                Salt = salt,
                Iterations = iterations,
                EncKey = new byte[32],
                MacKey = new byte[32]
            };
            Buffer.BlockCopy(derived, 0, keys.EncKey, 0, 32);
            Buffer.BlockCopy(derived, 32, keys.MacKey, 0, 32);

            if (_keyCache.Count >= MaxCachedKeySets)
                _keyCache.RemoveAt(0);
            _keyCache.Add(keys);
            return keys;
        }

        private static void VerifyMac(byte[] macKey, byte[] payload, int signedLen)
        {
            using var hmac = new HMACSHA256(macKey);
            byte[] expectedMac = hmac.ComputeHash(payload, 0, signedLen);
            if (!ConstantTimeEquals(expectedMac, 0, payload, signedLen, MacLength))
                throw new CryptographicException("Save integrity verification failed (file was tampered or corrupted).");
        }

        private static byte[] DecryptCbc(byte[] key, byte[] payload, int ivOffset, int cipherOffset, int cipherLen)
        {
            var iv = new byte[IvLength];
            Buffer.BlockCopy(payload, ivOffset, iv, 0, IvLength);

            using var aes = Aes.Create();
            aes.Key = key;
            aes.IV = iv;

            using var ms = new MemoryStream(payload, cipherOffset, cipherLen);
            using var cs = new CryptoStream(ms, aes.CreateDecryptor(), CryptoStreamMode.Read);
            using var output = new MemoryStream();
            cs.CopyTo(output);
            return output.ToArray();
        }

        private static bool HasMagic(byte[] data, byte[] magic)
        {
            if (data.Length < magic.Length) return false;
            for (int i = 0; i < magic.Length; i++)
            {
                if (data[i] != magic[i]) return false;
            }
            return true;
        }

        private static bool BytesEqual(byte[] a, byte[] b)
        {
            if (a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i]) return false;
            }
            return true;
        }

        private static void WriteInt32LittleEndian(byte[] buffer, int offset, int value)
        {
            buffer[offset] = (byte)value;
            buffer[offset + 1] = (byte)(value >> 8);
            buffer[offset + 2] = (byte)(value >> 16);
            buffer[offset + 3] = (byte)(value >> 24);
        }

        private static int ReadInt32LittleEndian(byte[] buffer, int offset)
        {
            return buffer[offset] | (buffer[offset + 1] << 8) | (buffer[offset + 2] << 16) | (buffer[offset + 3] << 24);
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
