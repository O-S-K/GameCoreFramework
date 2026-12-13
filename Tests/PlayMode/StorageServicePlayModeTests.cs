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
            Assert.That(loaded.Coins, Is.InRange(0, saves.Length - 1));
        });
    }
}
