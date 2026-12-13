using System.Collections.Generic;
using GameCore.Abstractions;
using GameCore.Editor.AudioTools;
using GameCore.Editor.Dashboard.Tabs;
using GameCore.Editor.Storage;
using GameCore.Editor.UITools;
using GameCore.Kernel;
using NUnit.Framework;

namespace GameCore.Tests
{
    /// <summary>GUI-free logic behind the module editor tools (save browser, audio ids, pool tuning, events, view scaffolding).</summary>
    public sealed class EditorToolLogicTests
    {
        // ------------------------------------------------------------ save browser

        [TestCase("profile.dat", SaveFileKind.Save)]
        [TestCase("profile.dat.bak", SaveFileKind.Backup)]
        [TestCase("profile.dat.CORRUPT", SaveFileKind.Corrupt)]
        [TestCase("profile.dat.0123456789abcdef0123456789abcdef.tmp", SaveFileKind.Temp)]
        [TestCase(null, SaveFileKind.Save)]
        public void ClassifyFileName_RecognisesBackendSuffixes(string name, SaveFileKind expected)
        {
            Assert.AreEqual(expected, SaveBrowserLogic.ClassifyFileName(name));
        }

        [TestCase("a.dat.bak", "a.dat")]
        [TestCase("a.dat.0123456789abcdef0123456789abcdef.tmp", "a.dat")]
        [TestCase("a.json", "a.json")]
        public void GetPrimaryFileName_StripsBackupAndTempSuffixes(string name, string expected)
        {
            Assert.AreEqual(expected, SaveBrowserLogic.GetPrimaryFileName(name));
        }

        [Test]
        public void DetectLayers_ReadsAesAndGZipHeaders()
        {
            Assert.AreEqual(SaveFileLayers.Aes, SaveBrowserLogic.DetectLayers(new[] { (byte)'G', (byte)'C', (byte)'A', (byte)'3' }));
            Assert.AreEqual(SaveFileLayers.Aes, SaveBrowserLogic.DetectLayers(new[] { (byte)'G', (byte)'C', (byte)'A', (byte)'2' }));
            Assert.AreEqual(SaveFileLayers.GZip, SaveBrowserLogic.DetectLayers(new byte[] { 0x1F, 0x8B, 0x08, 0x00 }));
            Assert.AreEqual(SaveFileLayers.None, SaveBrowserLogic.DetectLayers(new[] { (byte)'{', (byte)'"', (byte)'a', (byte)'"' }));
            Assert.AreEqual(SaveFileLayers.None, SaveBrowserLogic.DetectLayers(null));
        }

        [Test]
        public void MatchesFilter_UsesThePrimaryExtensionAndTheSearchText()
        {
            Assert.IsTrue(SaveBrowserLogic.MatchesFilter("a.json", SaveFileFilter.Json));
            Assert.IsTrue(SaveBrowserLogic.MatchesFilter("a.json.bak", SaveFileFilter.Json), "a backup belongs to its save's type");
            Assert.IsFalse(SaveBrowserLogic.MatchesFilter("a.dat", SaveFileFilter.Json));
            Assert.IsTrue(SaveBrowserLogic.MatchesFilter("a.dat", SaveFileFilter.Dat));
            Assert.IsTrue(SaveBrowserLogic.MatchesFilter("notes.txt", SaveFileFilter.Other));
            Assert.IsTrue(SaveBrowserLogic.MatchesFilter("Profile.dat", SaveFileFilter.All, "prof"));
            Assert.IsFalse(SaveBrowserLogic.MatchesFilter("Profile.dat", SaveFileFilter.All, "settings"));
        }

        [Test]
        public void FindMatches_ReturnsOneLineIndexPerOccurrence()
        {
            List<int> hits = SaveBrowserLogic.FindMatches("coins: 1\nname: x\nCoins: 2 coins", "coins");
            CollectionAssert.AreEqual(new[] { 0, 2, 2 }, hits);
            CollectionAssert.IsEmpty(SaveBrowserLogic.FindMatches("abc", ""));
        }

        [Test]
        public void MinifyAndValidateJson_Work()
        {
            Assert.AreEqual("{\"a\":1,\"b\":[1,2]}", SaveBrowserLogic.MinifyJson("{\n  \"a\": 1,\n  \"b\": [1, 2]\n}"));
            Assert.IsNull(SaveBrowserLogic.ValidateJson("{\"a\":1}", out _, out _));

            string error = SaveBrowserLogic.ValidateJson("{\n\"a\":\n}", out int line, out _);
            Assert.IsNotNull(error);
            Assert.GreaterOrEqual(line, 2, "the parser error should point at the broken line");
        }

        [Test]
        public void HexDump_ShowsOffsetHexAndAscii()
        {
            string dump = SaveBrowserLogic.HexDump(new byte[] { 0x47, 0x43, 0x41, 0x33, 0x00 });
            StringAssert.Contains("47 43 41 33 00", dump);
            StringAssert.Contains("GCA3", dump);
            Assert.AreEqual("", SaveBrowserLogic.HexDump(null));
        }

        [Test]
        public void ShortenPathLeft_KeepsTheTailAndCutsAtSeparators()
        {
            const string path = @"C:\Users\me\AppData\LocalLow\Company\Game\Saves";
            System.Func<string, float> oneUnitPerChar = text => text.Length;

            Assert.AreEqual(path, SaveBrowserLogic.ShortenPathLeft(path, oneUnitPerChar, 200f), "fits: unchanged");
            Assert.AreEqual(@"…\Company\Game\Saves", SaveBrowserLogic.ShortenPathLeft(path, oneUnitPerChar, 22f));
            Assert.AreEqual(@"…\Saves", SaveBrowserLogic.ShortenPathLeft(path, oneUnitPerChar, 3f), "the last folder is always kept");
            Assert.AreEqual("", SaveBrowserLogic.ShortenPathLeft(null, oneUnitPerChar, 10f));
        }

        // ------------------------------------------------------------ audio id constants

        [TestCase("ui_click", "UiClick")]
        [TestCase("sfx-big explosion", "SfxBigExplosion")]
        [TestCase("3d_whoosh", "_3dWhoosh")]
        [TestCase("", "_Unknown")]
        public void MakeIdentifier_BuildsPascalCaseIdentifiers(string id, string expected)
        {
            Assert.AreEqual(expected, AudioIdGenerator.MakeIdentifier(id));
        }

        [Test]
        public void BuildSource_DeduplicatesIdsAndResolvesCollisions()
        {
            string source = AudioIdGenerator.BuildSource(new[] { "ui_click", "ui-click", "ui_click", "", "music_menu" }, "My.Game", "SoundId");

            StringAssert.Contains("namespace My.Game", source);
            StringAssert.Contains("public static class SoundId", source);
            StringAssert.Contains("public const string UiClick = \"ui_click\";", source);
            StringAssert.Contains("public const string UiClick_2 = \"ui-click\";", source);
            StringAssert.Contains("public const string MusicMenu = \"music_menu\";", source);
            Assert.AreEqual(1, CountOccurrences(source, "\"ui_click\""), "a repeated id is emitted once");

            StringAssert.DoesNotContain("namespace", AudioIdGenerator.BuildSource(new[] { "a" }, "", "SoundId"));
            Assert.AreEqual(1, AudioIdGenerator.FindIdentifierCollisions(new[] { "ui_click", "ui-click", "music" }).Count);
        }

        // ------------------------------------------------------------ pool tuning

        [Test]
        public void PoolTuning_SuggestsRaisingAndLoweringPrewarm()
        {
            Assert.AreEqual(40, PoolDashboardTab.RoundUpToMultiple(37, 4));
            Assert.AreEqual(40, PoolDashboardTab.SuggestPrewarm(5, 37), "peak above prewarm: raise to the rounded peak");
            Assert.AreEqual(12, PoolDashboardTab.SuggestPrewarm(200, 12), "peak far below prewarm: lower");
            Assert.AreEqual(16, PoolDashboardTab.SuggestPrewarm(16, 14), "close enough: keep");
            Assert.AreEqual(8, PoolDashboardTab.SuggestPrewarm(8, 0), "never used yet: keep");

            StringAssert.Contains("raise prewarm", PoolDashboardTab.BuildTuningHint(5, 37));
            StringAssert.Contains("lower prewarm", PoolDashboardTab.BuildTuningHint(200, 12));
            Assert.AreEqual("", PoolDashboardTab.BuildTuningHint(16, 14));
        }

        [Test]
        public void PoolCsv_HasHeaderAndQuotesCommas()
        {
            var entries = new List<PoolDebugEntry>
            {
                new PoolDebugEntry("Bullet", "Combat", null, 3, 5, 7, 0),
                new PoolDebugEntry("Big, Boss", "Combat", null, 1, 0, 1, 4)
            };

            string csv = PoolDashboardTab.BuildCsv(entries);
            string[] lines = csv.Replace("\r", "").TrimEnd('\n').Split('\n');

            Assert.AreEqual("name,group,active,inactive,total,peak,max,memory", lines[0]);
            StringAssert.StartsWith("Bullet,Combat,3,5,8,7,", lines[1]);
            StringAssert.StartsWith("\"Big, Boss\",Combat,1,0,1,1,4", lines[2]);
        }

        // ------------------------------------------------------------ events

        public readonly struct ProbeEvent : IEvent
        {
            public readonly int Amount;
            public readonly string Source;
            public ProbeEvent(int amount, string source) { Amount = amount; Source = source; }
        }

        [Test]
        public void CreateEvent_SetsReadonlyFieldsAndIgnoresUnknownNames()
        {
            object boxed = EventsDashboardTab.CreateEvent(typeof(ProbeEvent),
                new Dictionary<string, object> { { "Amount", 42 }, { "Source", "editor" }, { "DoesNotExist", 1 } });

            Assert.IsInstanceOf<ProbeEvent>(boxed);
            var evt = (ProbeEvent)boxed;
            Assert.AreEqual(42, evt.Amount);
            Assert.AreEqual("editor", evt.Source);
        }

        [Test]
        public void PublishBoxed_DeliversTheEventThroughTheRealBus()
        {
            var bus = new EventBus();
            int received = 0;
            using (bus.Subscribe<ProbeEvent>(e => received = e.Amount))
                EventsDashboardTab.PublishBoxed(bus, new ProbeEvent(7, "test"), false);

            Assert.AreEqual(7, received);
        }

        [Test]
        public void EventBusDebugSnapshot_ListsSubscribersAndStickyValue()
        {
            var bus = new EventBus();
            var snapshot = new List<EventChannelDebugInfo>();
            using (bus.Subscribe<ProbeEvent>(e => { }))
            {
                bus.Publish(new ProbeEvent(5, "sticky"), sticky: true);
                bus.GetDebugSnapshot(snapshot);

                Assert.AreEqual(1, snapshot.Count);
                Assert.AreEqual(typeof(ProbeEvent), snapshot[0].EventType);
                Assert.AreEqual(1, snapshot[0].SyncCount);
                Assert.AreEqual(0, snapshot[0].AsyncCount);
                Assert.IsTrue(snapshot[0].HasLast);
                Assert.AreEqual(5, ((ProbeEvent)snapshot[0].LastEvent).Amount);
            }

            bus.GetDebugSnapshot(snapshot);
            Assert.AreEqual(0, snapshot[0].Handlers.Length, "disposing the subscription removes the handler");
        }

        [Test]
        public void BuildEventSource_WritesAReadonlyStructThatImplementsIEvent()
        {
            Assert.AreEqual("GoldChangedEvent", EventsDashboardTab.SanitizeEventName("Gold Changed"));
            Assert.AreEqual("GoldChangedEvent", EventsDashboardTab.SanitizeEventName("GoldChangedEvent"));

            string source = EventsDashboardTab.BuildEventSource("GoldChangedEvent", "My.Game",
                new List<(string type, string name)> { ("int", "Total"), ("Vector3", "Position") });

            StringAssert.Contains("namespace My.Game", source);
            StringAssert.Contains("public readonly struct GoldChangedEvent : IEvent", source);
            StringAssert.Contains("public readonly int Total;", source);
            StringAssert.Contains("public readonly Vector3 Position;", source);
            StringAssert.Contains("using UnityEngine;", source);
            Assert.AreEqual(CountOccurrences(source, "{"), CountOccurrences(source, "}"));
        }

        // ------------------------------------------------------------ view scaffolding

        [Test]
        public void ViewScaffold_ListsExactlyTheFilesItWillCreate()
        {
            var options = new ViewScaffoldOptions { Name = "Shop", Namespace = "My.Game", CreatePresenter = true, CreateModel = true };

            Assert.IsNull(UIViewScaffolder.Validate(options));
            List<string> scripts = UIViewScaffolder.ListScriptFiles(options);
            Assert.AreEqual(3, scripts.Count);
            Assert.IsTrue(scripts.Exists(p => p.EndsWith("/ShopView.cs")));
            Assert.IsTrue(scripts.Exists(p => p.EndsWith("/ShopPresenter.cs")));
            Assert.IsTrue(scripts.Exists(p => p.EndsWith("/ShopModel.cs")));
            Assert.IsTrue(UIViewScaffolder.ListOutputFiles(options).Exists(p => p.EndsWith("Shop.prefab") || p.EndsWith("ShopView.prefab")));

            string presenter = UIViewScaffolder.BuildPresenterSource(options);
            StringAssert.Contains("UIPresenterBase<ShopView, ShopModel>", presenter);
            StringAssert.Contains("protected override UniTask OnOpenAsync(ShopModel model, CancellationToken ct)", presenter);
            StringAssert.Contains("class ShopModel", UIViewScaffolder.BuildModelSource(options));

            options.Name = "";
            Assert.IsNotNull(UIViewScaffolder.Validate(options));
        }

        private static int CountOccurrences(string text, string token)
        {
            int count = 0, index = 0;
            while ((index = text.IndexOf(token, index, System.StringComparison.Ordinal)) >= 0)
            {
                count++;
                index += token.Length;
            }
            return count;
        }
    }
}
