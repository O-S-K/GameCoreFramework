using System.Collections;
using System.Collections.Generic;
using System.Text;
using GameCore.Abstractions;
using GameCore.Audio;
using GameCore.Editor.Dashboard;
using GameCore.Editor.Dashboard.Tabs;
using GameCore.Editor.Storage;
using GameCore.Pooling;
using GameCore.Storage;
using GameCore.UI;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace GameCore.Tests
{
    public sealed class EditorToolsTests
    {
        private const string Passphrase = "editor-tools-test-key";
        private const string Json = "{\"coins\":42,\"name\":\"Kỳ Lân\"}";

        // ------------------------------------------------------------ save codec

        private static byte[] WriteLikeRuntime(string text, bool encrypt, bool compress)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            if (compress) bytes = new GZipCompressor().Compress(bytes);
            if (encrypt) bytes = new AesEncryptor(Passphrase).Encrypt(bytes);
            return bytes;
        }

        [TestCase(false, false, "JSON")]
        [TestCase(false, true, "GZip → JSON")]
        [TestCase(true, false, "AES-256 (GCA3) → JSON")]
        [TestCase(true, true, "AES-256 (GCA3) → GZip → JSON")]
        public void Decode_ReadsEveryLayerCombinationTheRuntimeWrites(bool encrypt, bool compress, string layers)
        {
            SaveFileContent content = SaveFileCodec.Decode(WriteLikeRuntime(Json, encrypt, compress), Passphrase);

            Assert.IsTrue(content.Ok, content.Error);
            Assert.AreEqual(encrypt, content.Encrypted);
            Assert.AreEqual(compress, content.Compressed);
            Assert.IsTrue(content.IsJson);
            Assert.AreEqual(layers, content.DescribeLayers());
            StringAssert.Contains("\"coins\": 42", content.Text);
            StringAssert.Contains("Kỳ Lân", content.Text);
        }

        [Test]
        public void Decode_EncryptedSave_ReportsMissingAndWrongPassphraseInsteadOfThrowing()
        {
            byte[] raw = WriteLikeRuntime(Json, encrypt: true, compress: true);

            SaveFileContent noKey = SaveFileCodec.Decode(raw, "");
            Assert.IsFalse(noKey.Ok);
            Assert.IsTrue(noKey.Encrypted);
            Assert.IsNull(noKey.Text);

            SaveFileContent wrongKey = SaveFileCodec.Decode(raw, "not-the-key");
            Assert.IsFalse(wrongKey.Ok);
            StringAssert.Contains("wrong passphrase", wrongKey.Error);
        }

        [TestCase(false, false)]
        [TestCase(true, true)]
        public void Encode_ProducesBytesTheRuntimeStorageServiceLoads(bool encrypt, bool compress)
        {
            byte[] edited = SaveFileCodec.Encode("{\"coins\":999}", encrypt, compress, Passphrase);

            // Same pipeline order as StorageService.ApplyPreDeserializePipeline.
            byte[] bytes = edited;
            if (encrypt) bytes = new AesEncryptor(Passphrase).Decrypt(bytes);
            if (compress) bytes = new GZipCompressor().Decompress(bytes);
            Assert.AreEqual("{\"coins\":999}", Encoding.UTF8.GetString(bytes));
        }

        [Test]
        public void Encode_EncryptedWithoutPassphrase_Throws()
        {
            Assert.Throws<System.InvalidOperationException>(() => SaveFileCodec.Encode("{}", true, false, ""));
        }

        [Test]
        public void Decode_BinaryPayload_IsShownAsHexAndFlaggedReadOnly()
        {
            SaveFileContent content = SaveFileCodec.Decode(new byte[] { 0x00, 0x01, 0xFF, 0x10 }, null);

            Assert.IsTrue(content.Ok);
            Assert.IsTrue(content.IsBinary);
            StringAssert.StartsWith("00 01 FF 10", content.Text);
        }

        [Test]
        public void Decode_PlainTextThatIsNotJson_IsReturnedUnchanged()
        {
            SaveFileContent content = SaveFileCodec.Decode(Encoding.UTF8.GetBytes("line one\nline two"), null);

            Assert.IsTrue(content.Ok);
            Assert.IsFalse(content.IsJson);
            Assert.AreEqual("line one\nline two", content.Text);
        }

        [Test]
        public void ValidateJson_ReturnsNullForValidAndMessageForBroken()
        {
            Assert.IsNull(SaveFileCodec.ValidateJson("{\"a\":1}"));
            Assert.IsNotNull(SaveFileCodec.ValidateJson("{\"a\":"));
        }

        [Test]
        public void ResolveFolder_MatchesWhereTheRuntimeBackendWrites()
        {
            var options = new StorageOptions { Format = StorageFormat.Json, Location = StorageLocation.TemporaryCache, SubFolder = "GameCoreEditorToolsTest" };
            var backend = new LocalFileBackend();
            backend.WriteBytes("probe", Encoding.UTF8.GetBytes("{}"), options);
            try
            {
                string folder = SaveFileCodec.ResolveFolder(options.Location, options.SubFolder);
                FileAssert.Exists(System.IO.Path.Combine(folder, "probe.json"));
            }
            finally
            {
                backend.DeleteAll(options);
                string folder = SaveFileCodec.ResolveFolder(options.Location, options.SubFolder);
                if (System.IO.Directory.Exists(folder)) System.IO.Directory.Delete(folder, true);
            }
        }

        public sealed class ProbeSave
        {
            public int Coins;
            public string Name;
        }

        [Test]
        public void EditedSave_RoundTripsThroughTheRealStorageService()
        {
            StorageOptions options = StorageOptions.Secure("GameCoreEditorToolsRoundTrip");
            options.Location = StorageLocation.TemporaryCache;
            string folder = SaveFileCodec.ResolveFolder(options.Location, options.SubFolder);
            string path = System.IO.Path.Combine(folder, "profile.dat");
            try
            {
                // 1. The game saves an encrypted + compressed profile.
                var game = new StorageService(options, new GZipCompressor(), new AesEncryptor(Passphrase));
                Assert.IsTrue(game.Save("profile", new ProbeSave { Coins = 10, Name = "before" }));
                FileAssert.Exists(path);

                // 2. The editor tool reads the file from disk and the developer changes a value.
                SaveFileContent content = SaveFileCodec.Decode(System.IO.File.ReadAllBytes(path), Passphrase);
                Assert.IsTrue(content.Ok, content.Error);
                Assert.IsTrue(content.Encrypted && content.Compressed && content.IsJson);
                string edited = content.Text.Replace("\"Coins\": 10", "\"Coins\": 5000");
                Assert.AreNotEqual(content.Text, edited, "the decoded JSON did not contain the expected field");
                System.IO.File.WriteAllBytes(path, SaveFileCodec.Encode(edited, content.Encrypted, content.Compressed, Passphrase));

                // 3. A fresh game session loads the edited value.
                var nextSession = new StorageService(options, new GZipCompressor(), new AesEncryptor(Passphrase));
                Assert.IsTrue(nextSession.TryLoad("profile", out ProbeSave loaded));
                Assert.AreEqual(5000, loaded.Coins);
                Assert.AreEqual("before", loaded.Name);
            }
            finally
            {
                if (System.IO.Directory.Exists(folder)) System.IO.Directory.Delete(folder, true);
            }
        }

        // ------------------------------------------------------------ catalog checks

        [Test]
        public void AudioProblems_FlagDuplicateIdsMissingClipsAndMissingIds()
        {
            var library = ScriptableObject.CreateInstance<AudioLibrarySO>();
            try
            {
                var clip = AudioClip.Create("beep", 441, 1, 44100, false);
                library.Entries.Add(new AudioClipEntry { Id = "beep", DirectClip = clip });
                library.Entries.Add(new AudioClipEntry { Id = "beep", DirectClip = clip });
                library.Entries.Add(new AudioClipEntry { Id = "silent" });
                library.Entries.Add(new AudioClipEntry { Id = "remote", AddressablesKey = "sfx/remote" });
                library.Entries.Add(new AudioClipEntry { Id = "" });

                List<string> problems = AudioDashboardTab.FindProblems(library);

                Assert.AreEqual(3, problems.Count, string.Join(" | ", problems));
                Assert.IsTrue(problems.Exists(p => p.Contains("Duplicate id 'beep'")));
                Assert.IsTrue(problems.Exists(p => p.Contains("'silent' has no AudioClip")));
                Assert.IsTrue(problems.Exists(p => p.Contains("no id")));
                Object.DestroyImmediate(clip);
            }
            finally
            {
                Object.DestroyImmediate(library);
            }
        }

        [Test]
        public void PoolProblems_FlagDuplicateKeysAndPrewarmAboveMax()
        {
            var catalog = ScriptableObject.CreateInstance<PoolCatalogSO>();
            var prefab = new GameObject("Bullet");
            try
            {
                catalog.Entries.Add(new PoolCatalogEntry { AssetKey = "Bullet", Prefab = prefab, PrewarmCount = 5 });
                catalog.Entries.Add(new PoolCatalogEntry { AssetKey = "Bullet", Prefab = prefab, PrewarmCount = 5 });
                catalog.Entries.Add(new PoolCatalogEntry { AssetKey = "Enemy", Prefab = prefab, PrewarmCount = 20, MaxSize = 10 });
                catalog.Entries.Add(new PoolCatalogEntry { AssetKey = "", Prefab = null });

                List<string> problems = PoolDashboardTab.FindProblems(catalog);

                Assert.AreEqual(3, problems.Count, string.Join(" | ", problems));
                Assert.IsTrue(problems.Exists(p => p.Contains("Duplicate key 'Bullet'")));
                Assert.IsTrue(problems.Exists(p => p.Contains("prewarms 20 but its max size is 10")));
                Assert.IsTrue(problems.Exists(p => p.Contains("neither a prefab nor an asset key")));
            }
            finally
            {
                Object.DestroyImmediate(prefab);
                Object.DestroyImmediate(catalog);
            }
        }

        [Test]
        public void UIProblems_FlagPrefabWithoutViewComponentAndEmptyEntries()
        {
            var catalog = ScriptableObject.CreateInstance<UICatalogSO>();
            var notAView = new GameObject("NotAView");
            try
            {
                catalog.Entries.Add(new UIViewCatalogEntry { ViewTypeName = "ShopView", Prefab = notAView });
                catalog.Entries.Add(new UIViewCatalogEntry { ViewTypeName = "RemoteView", AssetKey = "ui/remote" });
                catalog.Entries.Add(new UIViewCatalogEntry());

                List<string> problems = UIDashboardTab.FindProblems(catalog);

                Assert.AreEqual(2, problems.Count, string.Join(" | ", problems));
                Assert.IsTrue(problems.Exists(p => p.Contains("has no UIViewBase component")));
                Assert.IsTrue(problems.Exists(p => p.Contains("neither a prefab nor an asset key")));
            }
            finally
            {
                Object.DestroyImmediate(notAView);
                Object.DestroyImmediate(catalog);
            }
        }

        // ------------------------------------------------------------ view generator

        [TestCase("Shop", "Shop")]
        [TestCase("ShopView", "Shop")]
        [TestCase("Daily Reward!", "DailyReward")]
        [TestCase("View", "View")]
        public void SanitizeName_StripsViewSuffixAndInvalidCharacters(string raw, string expected)
        {
            Assert.AreEqual(expected, UIDashboardTab.SanitizeName(raw));
        }

        [Test]
        public void ValidateName_RejectsEmptyAndLeadingDigit()
        {
            Assert.IsNotNull(UIDashboardTab.ValidateName(""));
            Assert.IsNotNull(UIDashboardTab.ValidateName("3Stars"));
            Assert.IsNull(UIDashboardTab.ValidateName("Shop"));
        }

        [Test]
        public void GeneratedSources_DeclareMatchingViewAndPresenter()
        {
            string view = UIDashboardTab.BuildViewSource("Shop", "My.Game");
            string presenter = UIDashboardTab.BuildPresenterSource("Shop", "My.Game");

            StringAssert.Contains("namespace My.Game", view);
            StringAssert.Contains("public sealed class ShopView : UIViewBase", view);
            StringAssert.Contains("public sealed class ShopPresenter : UIPresenterBase<ShopView, object>", presenter);
            StringAssert.Contains("_ui.Close<ShopView>()", presenter);
        }

        // ------------------------------------------------------------ setup generators

        [TestCase("score service", "Scoreservice")]
        [TestCase("ScoreService", "ScoreService")]
        [TestCase("3d", null)]
        [TestCase("", null)]
        public void MakeClassName_KeepsIdentifierCharactersOnly(string raw, string expected)
        {
            Assert.AreEqual(expected, SetupDashboardTab.MakeClassName(raw));
        }

        [TestCase("My Cool Game!", "MyCoolGame")]
        [TestCase("2048", "Game")]
        [TestCase("", "Game")]
        public void MakeDefaultNamespace_BuildsAValidNamespace(string product, string expected)
        {
            Assert.AreEqual(expected, SetupDashboardTab.MakeDefaultNamespace(product));
        }

        [Test]
        public void GeneratedBootstrapper_OverridesTheRealHooks()
        {
            string source = SetupDashboardTab.BuildBootstrapperSource("GameBootstrapper", "My.Game");

            StringAssert.Contains("namespace My.Game", source);
            StringAssert.Contains("public sealed class GameBootstrapper : AppBootstrapper", source);
            StringAssert.Contains("protected override void ConfigureRoot(ServiceContainer container)", source);
            StringAssert.Contains("protected override UniTask OnBootCompletedAsync(IServiceScope root, CancellationToken ct)", source);
            Assert.AreEqual(Count(source, '{'), Count(source, '}'), "unbalanced braces");
        }

        [Test]
        public void GeneratedSaveData_AndService_AreWellFormed()
        {
            string save = SetupDashboardTab.BuildSaveDataSource("PlayerSave", "");
            StringAssert.DoesNotContain("namespace", save);
            StringAssert.Contains("public const string Key = \"player_save\";", save);
            Assert.AreEqual(Count(save, '{'), Count(save, '}'));

            string ticking = SetupDashboardTab.BuildServiceSource("ScoreService", "My.Game", ticks: true);
            StringAssert.Contains("public sealed class ScoreService : ITickable", ticking);
            StringAssert.Contains("public void Tick(float deltaTime)", ticking);
            Assert.AreEqual(Count(ticking, '{'), Count(ticking, '}'));

            string plain = SetupDashboardTab.BuildServiceSource("ScoreService", "My.Game", ticks: false);
            StringAssert.DoesNotContain("ITickable", plain);
        }

        private static int Count(string text, char c)
        {
            int n = 0;
            foreach (char x in text) if (x == c) n++;
            return n;
        }

        // ------------------------------------------------------------ dashboard

        [Test]
        public void Dashboard_ModuleTabsAreDiscoverableWithUniqueIds()
        {
            // Same discovery the Hub window uses (TypeCache + parameterless constructor), without opening a window.
            var ids = new List<string>();
            foreach (System.Type type in TypeCache.GetTypesDerivedFrom<IGameCoreDashboardTab>())
            {
                if (type.IsAbstract || type.IsInterface || type.GetConstructor(System.Type.EmptyTypes) == null) continue;
                var tab = (IGameCoreDashboardTab)System.Activator.CreateInstance(type);
                Assert.IsFalse(string.IsNullOrEmpty(tab.Title), type.Name + " has no title");
                ids.Add(tab.Id);
            }

            CollectionAssert.AllItemsAreUnique(ids);
            CollectionAssert.IsSubsetOf(
                new[] { "core.setup", "core.storage", "core.audio", "core.pool", "core.ui", "core.events" }, ids);
        }

        /// <summary>Hosts one tab inside a real IMGUI pass and records whether it drew and what it threw.</summary>
        public sealed class ProbeWindowForTests : EditorWindow
        {
            public IGameCoreDashboardTab Tab;
            public int LayoutPasses;
            public int RepaintPasses;
            public System.Exception Failure;

            private void OnGUI()
            {
                if (Tab == null) return;
                try
                {
                    Tab.OnGUI();
                    if (Event.current.type == EventType.Layout) LayoutPasses++;
                    if (Event.current.type == EventType.Repaint) RepaintPasses++;
                }
                catch (System.Exception ex) when (!(ex is ExitGUIException))
                {
                    Failure = ex;
                }
            }
        }

        /// <summary>
        /// Draws each module tab for a few editor frames against a folder that holds a real encrypted save.
        /// Fails when a tab throws from OnGUI; is skipped when the editor cannot paint windows.
        /// </summary>
        [UnityTest]
        public IEnumerator EveryModuleTab_DrawsInsideARealGuiPass(
            [Values(typeof(SetupDashboardTab), typeof(StorageDashboardTab), typeof(AudioDashboardTab), typeof(AudioEditorTab), typeof(PoolDashboardTab), typeof(UIDashboardTab), typeof(EventsDashboardTab))]
            System.Type tabType)
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                Assert.Ignore("IMGUI windows are not painted with -nographics; run this test with a graphics device.");

            var tab = (IGameCoreDashboardTab)System.Activator.CreateInstance(tabType);
            var window = ScriptableObject.CreateInstance<ProbeWindowForTests>();
            window.Tab = tab;
            tab.OnEnable();
            window.Show();
            try
            {
                for (int i = 0; i < 6 && window.Failure == null; i++)
                {
                    window.Repaint();
                    yield return null;
                }

                if (window.Failure != null)
                    Assert.Fail(tabType.Name + ".OnGUI threw: " + window.Failure);
                if (window.LayoutPasses == 0)
                    Assert.Ignore("The editor did not run a GUI pass for the probe window in this mode.");
                TestContext.WriteLine(tabType.Name + ": layout passes " + window.LayoutPasses + ", repaint passes " + window.RepaintPasses);
            }
            finally
            {
                tab.OnDisable();
                window.Close();
            }
        }
    }
}
