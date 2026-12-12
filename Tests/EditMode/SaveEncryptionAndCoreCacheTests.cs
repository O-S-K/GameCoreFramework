using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using GameCore.Abstractions;
using GameCore.Kernel;
using GameCore.Storage;
using NUnit.Framework;

namespace GameCore.Tests
{
    public sealed class SaveEncryptionAndCoreCacheTests
    {
        private const int FastIterations = 1000; // minimum allowed; keeps the suite quick
        private const int SaltOffset = 8;        // [4B magic][4B iterations][16B salt]...
        private const int SaltLength = 16;

        private static byte[] Sample => Encoding.UTF8.GetBytes("{\"coins\":250,\"name\":\"Hero\"}");

        // ---------------------------------------------------------------- AesEncryptor (GCA3)

        [Test]
        public void AesEncryptor_V3_RoundTrips_AndWritesGca3Header()
        {
            var enc = new AesEncryptor("unit-test-secret", FastIterations);

            byte[] cipher = enc.Encrypt(Sample);

            Assert.AreEqual("GCA3", Encoding.ASCII.GetString(cipher, 0, 4));
            Assert.AreEqual(FastIterations, BitConverter.ToInt32(cipher, 4));
            CollectionAssert.AreEqual(Sample, enc.Decrypt(cipher));
        }

        [Test]
        public void AesEncryptor_V3_DecryptsOnAnotherInstance_ButNotWithWrongPassphrase()
        {
            byte[] cipher = new AesEncryptor("unit-test-secret", FastIterations).Encrypt(Sample);

            // A fresh instance has no knowledge of the salt: it must come from the payload (cloud-save portability).
            CollectionAssert.AreEqual(Sample, new AesEncryptor("unit-test-secret", FastIterations).Decrypt(cipher));

            Assert.Throws<CryptographicException>(() => new AesEncryptor("other-secret", FastIterations).Decrypt(cipher));
        }

        [Test]
        public void AesEncryptor_V3_DecryptsPayloadWrittenWithDifferentIterationCount()
        {
            byte[] cipher = new AesEncryptor("unit-test-secret", 1500).Encrypt(Sample);

            // Raising the default later must not orphan existing saves: the count is read from the header.
            CollectionAssert.AreEqual(Sample, new AesEncryptor("unit-test-secret", FastIterations).Decrypt(cipher));
        }

        [Test]
        public void AesEncryptor_V3_DetectsTampering_InHeaderBodyAndTag()
        {
            var enc = new AesEncryptor("unit-test-secret", FastIterations);
            byte[] cipher = enc.Encrypt(Sample);

            foreach (int index in new[] { SaltOffset + 1, 30, cipher.Length - 40, cipher.Length - 1 })
            {
                byte[] tampered = (byte[])cipher.Clone();
                tampered[index] ^= 0x01;
                Assert.Throws<CryptographicException>(() => enc.Decrypt(tampered), $"Flipped bit at byte {index} was not detected.");
            }
        }

        [Test]
        public void AesEncryptor_V3_RejectsAbsurdIterationHeader_WithoutDerivingKeys()
        {
            var enc = new AesEncryptor("unit-test-secret", FastIterations);
            byte[] cipher = enc.Encrypt(Sample);

            byte[] huge = BitConverter.GetBytes(int.MaxValue);
            Buffer.BlockCopy(huge, 0, cipher, 4, 4);

            // Would take minutes if the bogus count were honoured.
            Assert.Throws<CryptographicException>(() => enc.Decrypt(cipher));
        }

        [Test]
        public void AesEncryptor_ReusesSaltOfLoadedSave_SoASessionDerivesKeysOnce()
        {
            byte[] firstSession = new AesEncryptor("unit-test-secret", FastIterations).Encrypt(Sample);

            var secondSession = new AesEncryptor("unit-test-secret", FastIterations);
            secondSession.Decrypt(firstSession);
            byte[] rewritten = secondSession.Encrypt(Sample);

            CollectionAssert.AreEqual(Slice(firstSession, SaltOffset, SaltLength), Slice(rewritten, SaltOffset, SaltLength));
            // ...while the IV (and therefore the ciphertext) is still fresh for every write.
            CollectionAssert.AreNotEqual(firstSession, rewritten);
        }

        [Test]
        public void AesEncryptor_StillReadsLegacyV2Saves()
        {
            const string passphrase = "unit-test-secret";
            byte[] v2 = BuildLegacyV2Payload(passphrase, Sample);

            CollectionAssert.AreEqual(Sample, new AesEncryptor(passphrase, FastIterations).Decrypt(v2));
        }

        [Test]
        public void AesEncryptor_RejectsOutOfRangeIterations()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new AesEncryptor("unit-test-secret", 10));
        }

        // ---------------------------------------------------------------- ISaveKeyProvider

        private sealed class FixedKeyProvider : ISaveKeyProvider
        {
            public string GetSaveKey() => "key-from-provider";
        }

        [Test]
        public void StorageModuleInstaller_PrefersRegisteredSaveKeyProvider_OverConstructorPassphrase()
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "GameCoreKeyProviderTest_" + Guid.NewGuid().ToString("N"));
            try
            {
                using var root = new ServiceContainer();
                root.RegisterInstance<ISaveKeyProvider>(new FixedKeyProvider());
                root.Install(new StorageModuleInstaller("key-from-inspector", kdfIterations: FastIterations));

                var storage = root.Resolve<IStorageService>();
                var opt = new StorageOptions
                {
                    Format = StorageFormat.RawText,
                    Location = StorageLocation.CustomPath,
                    CustomRootPath = tempDir,
                    Encrypt = true,
                    Compress = false,
                    KeepBackup = false
                };

                Assert.IsTrue(storage.Save("note", "hello", opt));
                byte[] raw = storage.ExportRawBytes("note", opt);
                Assert.IsNotNull(raw);

                Assert.DoesNotThrow(() => new AesEncryptor("key-from-provider", FastIterations).Decrypt(raw));
                Assert.Throws<CryptographicException>(() => new AesEncryptor("key-from-inspector", FastIterations).Decrypt(raw));
            }
            finally
            {
                if (Directory.Exists(tempDir))
                    Directory.Delete(tempDir, true);
            }
        }

        // ---------------------------------------------------------------- Core facade cache

        private interface IGreeter { string Name { get; } }

        private sealed class Greeter : IGreeter
        {
            public string Name { get; }
            public Greeter(string name) => Name = name;
        }

        private sealed class Ticket { }

        [Test]
        public void Core_ReturnsSameSingleton_AndPicksUpReRegistration()
        {
            using var root = new ServiceContainer();
            root.RegisterInstance<IGreeter>(new Greeter("first"));
            Core.OverrideForTest(root);
            try
            {
                Assert.AreEqual("first", Core.Get<IGreeter>().Name);
                Assert.AreSame(Core.Get<IGreeter>(), Core.Get<IGreeter>());

                // Replacing a registration after the first resolve must not leave a stale cached instance behind.
                root.RegisterInstance<IGreeter>(new Greeter("second"));
                Assert.AreEqual("second", Core.Get<IGreeter>().Name);
            }
            finally
            {
                Core.OverrideForTest(null);
            }
        }

        [Test]
        public void Core_NeverCachesTransients()
        {
            using var root = new ServiceContainer();
            root.RegisterTransient(_ => new Ticket());
            Core.OverrideForTest(root);
            try
            {
                Assert.AreNotSame(Core.Get<Ticket>(), Core.Get<Ticket>());
            }
            finally
            {
                Core.OverrideForTest(null);
            }
        }

        [Test]
        public void Core_SwitchingContainer_DoesNotLeakServicesFromThePreviousOne()
        {
            using var first = new ServiceContainer();
            first.RegisterInstance<IGreeter>(new Greeter("first"));
            using var second = new ServiceContainer();
            second.RegisterInstance<IGreeter>(new Greeter("second"));

            try
            {
                Core.OverrideForTest(first);
                Assert.AreEqual("first", Core.Get<IGreeter>().Name);

                Core.OverrideForTest(second);
                Assert.AreEqual("second", Core.Get<IGreeter>().Name);
            }
            finally
            {
                Core.OverrideForTest(null);
            }
        }

        [Test]
        public void Core_ThrowsAfterContainerDisposed_InsteadOfServingCachedInstance()
        {
            var root = new ServiceContainer();
            root.RegisterInstance<IGreeter>(new Greeter("first"));
            Core.OverrideForTest(root);
            try
            {
                Assert.IsNotNull(Core.Get<IGreeter>());
                root.Dispose();
                Assert.Throws<ObjectDisposedException>(() => Core.Get<IGreeter>());
            }
            finally
            {
                Core.OverrideForTest(null);
            }
        }

        [Test]
        public void Core_Get_ThrowsForUnregisteredService()
        {
            using var root = new ServiceContainer();
            Core.OverrideForTest(root);
            try
            {
                Assert.Throws<InvalidOperationException>(() => Core.Get<IGreeter>());
                Assert.IsFalse(Core.TryGet<IGreeter>(out _));
            }
            finally
            {
                Core.OverrideForTest(null);
            }
        }

        // ---------------------------------------------------------------- helpers

        private static byte[] Slice(byte[] source, int offset, int length)
        {
            var result = new byte[length];
            Buffer.BlockCopy(source, offset, result, 0, length);
            return result;
        }

        /// <summary>Re-creates the pre-PBKDF2 "GCA2" format byte for byte: [magic][IV][cipher][HMAC], keys = SHA-256(prefix + passphrase).</summary>
        private static byte[] BuildLegacyV2Payload(string passphrase, byte[] plain)
        {
            byte[] encKey, macKey;
            using (var sha = SHA256.Create())
            {
                encKey = sha.ComputeHash(Encoding.UTF8.GetBytes("enc::" + passphrase));
                macKey = sha.ComputeHash(Encoding.UTF8.GetBytes("mac::" + passphrase));
            }

            using var aes = Aes.Create();
            aes.Key = encKey;
            aes.GenerateIV();

            byte[] cipher;
            using (var ms = new MemoryStream())
            {
                using (var cs = new CryptoStream(ms, aes.CreateEncryptor(), CryptoStreamMode.Write))
                {
                    cs.Write(plain, 0, plain.Length);
                    cs.FlushFinalBlock();
                }
                cipher = ms.ToArray();
            }

            int signedLen = 4 + 16 + cipher.Length;
            var output = new byte[signedLen + 32];
            Buffer.BlockCopy(Encoding.ASCII.GetBytes("GCA2"), 0, output, 0, 4);
            Buffer.BlockCopy(aes.IV, 0, output, 4, 16);
            Buffer.BlockCopy(cipher, 0, output, 20, cipher.Length);
            using (var hmac = new HMACSHA256(macKey))
                Buffer.BlockCopy(hmac.ComputeHash(output, 0, signedLen), 0, output, signedLen, 32);
            return output;
        }
    }
}
