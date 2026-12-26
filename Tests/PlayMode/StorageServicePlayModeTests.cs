using System;
using System.Collections;
using System.IO;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Storage;
using NUnit.Framework;
using UnityEngine.TestTools;

namespace GameCore.Tests.PlayMode
{
    public sealed class StorageServicePlayModeTests
    {
        [Serializable]
        public sealed class ProfileSave
        {
            public string PlayerName;
            public int Coins;
        }

        private string _tempDir;

        [SetUp]
        public void SetUp()
        {
            _tempDir = Path.Combine(UnityEngine.Application.temporaryCachePath, "GameCoreStoragePlayMode_" + Guid.NewGuid().ToString("N"));
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, true);
        }

        private StorageOptions Options => new StorageOptions
        {
            Format = StorageFormat.Json,
            Location = StorageLocation.CustomPath,
            CustomRootPath = _tempDir,
            Encrypt = true,
            Compress = true,
            KeepBackup = true
        };

        private static StorageService NewStorage(string passphrase = "playmode-secret")
        {
            return new StorageService(encryptor: new AesEncryptor(passphrase, 1000), compressor: new GZipCompressor());
        }

        [UnityTest]
        public IEnumerator SaveAsync_ThenTryLoadAsync_RoundTripsThroughGzipAndEncryption() => UniTask.ToCoroutine(async () =>
        {
            var storage = NewStorage();

            Assert.IsTrue(await storage.SaveAsync("profile", new ProfileSave { PlayerName = "Hero", Coins = 250 }, Options));

            // A second service instance simulates the next app launch (no in-memory key or cache state).
            var (found, loaded) = await NewStorage().TryLoadAsync<ProfileSave>("profile", Options);

            Assert.IsTrue(found);
            Assert.AreEqual("Hero", loaded.PlayerName);
            Assert.AreEqual(250, loaded.Coins);
        });

        [UnityTest]
        public IEnumerator TryLoadAsync_ReportsNotFound_ForAMissingKey() => UniTask.ToCoroutine(async () =>
        {
            var (found, loaded) = await NewStorage().TryLoadAsync<ProfileSave>("does-not-exist", Options);

            Assert.IsFalse(found);
            Assert.IsNull(loaded);
        });

        [UnityTest]
        public IEnumerator ConcurrentSaveAsync_OnTheSameKey_LeavesAReadableFile() => UniTask.ToCoroutine(async () =>
        {
            var storage = NewStorage();

            var saves = new UniTask<bool>[8];
            for (int i = 0; i < saves.Length; i++)
                saves[i] = storage.SaveAsync("profile", new ProfileSave { PlayerName = "Hero", Coins = i }, Options);
            bool[] results = await UniTask.WhenAll(saves);

            CollectionAssert.DoesNotContain(results, false);

            var (found, loaded) = await storage.TryLoadAsync<ProfileSave>("profile", Options);
            Assert.IsTrue(found, "Overlapping writes must never leave a corrupt or half-written save behind.");
            Assert.AreEqual("Hero", loaded.PlayerName);
            Assert.AreEqual(saves.Length - 1, loaded.Coins, "The save requested last must win.");
        });

        private sealed class HeldCompressor : ICompressor
        {
            private readonly GZipCompressor _gzip = new();
            public readonly System.Threading.ManualResetEventSlim Release = new(false);
            private int _calls;

            public byte[] Compress(byte[] rawBytes)
            {
                if (System.Threading.Interlocked.Increment(ref _calls) == 1) Release.Wait(5000);
                return _gzip.Compress(rawBytes);
            }

            public byte[] Decompress(byte[] compressedBytes) => _gzip.Decompress(compressedBytes);
        }

        [UnityTest]
        public IEnumerator SlowSaveAsync_NeverOverwritesALaterSaveOrDelete() => UniTask.ToCoroutine(async () =>
        {
            var options = Options;
            options.Encrypt = false;

            var compressor = new HeldCompressor();
            var storage = new StorageService(compressor: compressor);
            var slow = storage.SaveAsync("profile", new ProfileSave { Coins = 1 }, options);
            await UniTask.Delay(100, ignoreTimeScale: true); // let the background save reach the compressor
            Assert.IsTrue(storage.Save("profile", new ProfileSave { Coins = 2 }, options));
            compressor.Release.Set();
            Assert.IsTrue(await slow);
            Assert.AreEqual(2, storage.Load<ProfileSave>("profile", options: options).Coins);

            compressor = new HeldCompressor();
            storage = new StorageService(compressor: compressor);
            slow = storage.SaveAsync("profile", new ProfileSave { Coins = 3 }, options);
            await UniTask.Delay(100, ignoreTimeScale: true);
            storage.DeleteAll(options);
            compressor.Release.Set();
            await slow;
            Assert.IsFalse(storage.Exists("profile", options), "A save from before the wipe must not come back.");
        });
    }
}
