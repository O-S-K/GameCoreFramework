using System.Collections;
using System.Collections.Generic;
using System.IO;
using GameCore.Editor.Dashboard;
using GameCore.Editor.Dashboard.Settings;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace GameCore.Tests
{
    public sealed class SettingsPagesTests
    {
        private static bool InAssets(System.Type type) => true;

        [TestCase("Game/Quest", true, GameCoreDashboardCategory.Game, "Quest", true)]
        [TestCase("ui/Theme", true, GameCoreDashboardCategory.UI, "Theme", true)]
        [TestCase("Package/SaveLoad", true, GameCoreDashboardCategory.Packages, "SaveLoad", true)]
        [TestCase("Quest", true, GameCoreDashboardCategory.Game, "Quest", false)]
        [TestCase("Quest", false, GameCoreDashboardCategory.Packages, "Quest", false)]
        [TestCase("Shop/Offers", true, GameCoreDashboardCategory.Game, "Shop / Offers", false)]
        [TestCase(" Game / Quest / Daily ", true, GameCoreDashboardCategory.Game, "Quest / Daily", true)]
        [TestCase("", true, GameCoreDashboardCategory.Game, "Settings", false)]
        public void ParsePath_SplitsGroupAndPage(string path, bool inAssets, GameCoreDashboardCategory category, string title, bool named)
        {
            bool result = GameCoreSettingsPages.ParsePath(path, inAssets, out GameCoreDashboardCategory actualCategory, out string actualTitle);

            Assert.AreEqual(named, result);
            Assert.AreEqual(category, actualCategory);
            Assert.AreEqual(title, actualTitle);
        }

        [Test]
        public void MakeCardTitle_StripsSuffixesAndHonoursTheAttribute()
        {
            Assert.AreEqual("Test Quest Card", GameCoreSettingsPages.MakeCardTitle(typeof(TestQuestCardSettings)));
            Assert.AreEqual("Test Quest Objective", GameCoreSettingsPages.MakeCardTitle(typeof(TestQuestObjectiveConfig)));
            Assert.AreEqual("Test Save Load", GameCoreSettingsPages.MakeCardTitle(typeof(TestSaveLoadSO)));
            Assert.AreEqual("Objective HUD", GameCoreSettingsPages.MakeCardTitle(typeof(TestQuestObjectiveHudSettings),
                new GameCoreSettingsAttribute("x") { Title = "Objective HUD" }));
        }

        [Test]
        public void BuildPages_MergesTypesThatShareAPathAndSortsCards()
        {
            var types = new[]
            {
                typeof(TestQuestObjectiveConfig), typeof(TestSaveLoadSO), typeof(TestQuestCardSettings),
                typeof(TestQuestObjectiveHudSettings), typeof(TestAbstractSettings), typeof(SettingsPagesTests)
            };

            List<SettingsPageInfo> pages = GameCoreSettingsPages.BuildPages(types, InAssets);

            Assert.AreEqual(2, pages.Count, "abstract and non-ScriptableObject types are skipped");
            SettingsPageInfo quest = pages[0];
            Assert.AreEqual(GameCoreDashboardCategory.Game, quest.Category);
            Assert.AreEqual("Quest", quest.Title);
            Assert.AreEqual("settings.game.quest", quest.Id);
            Assert.AreEqual(10, quest.Order);
            CollectionAssert.AreEqual(
                new[] { typeof(TestQuestCardSettings), typeof(TestQuestObjectiveHudSettings), typeof(TestQuestObjectiveConfig) },
                quest.Types.ConvertAll(t => t.Type), "\"Game/Quest\" and \"Quest\" (declared in Assets) share one page, ordered by Order");

            Assert.AreEqual(GameCoreDashboardCategory.Packages, pages[1].Category);
            Assert.AreEqual("SaveLoad", pages[1].Title);
        }

        [Test]
        public void Provider_IgnoresSettingsTypesDeclaredInTestAssemblies()
        {
            foreach (IGameCoreDashboardTab tab in new GameCoreSettingsTabProvider().CreateTabs())
            {
                var page = (SettingsPageTab)tab;
                foreach (SettingsTypeInfo info in page.Page.Types)
                    Assert.AreNotEqual(typeof(SettingsPagesTests).Assembly, info.Type.Assembly, info.Type.Name);
            }
        }

        [Test]
        public void DefaultAssetPath_UsesTheAttributeOrAGameDataFolder()
        {
            var info = new SettingsTypeInfo { Type = typeof(TestQuestCardSettings), Attribute = new GameCoreSettingsAttribute("Game/Quest") };
            Assert.AreEqual("Assets/_Game/Data/TestQuestCardSettings.asset", SettingsPageTab.DefaultAssetPath(info));

            info.Attribute.DefaultAssetPath = "Assets/Configs/Quest";
            Assert.AreEqual("Assets/Configs/Quest/TestQuestCardSettings.asset", SettingsPageTab.DefaultAssetPath(info));

            info.Attribute.DefaultAssetPath = @"Assets\Configs\Quest\Card.asset";
            Assert.AreEqual("Assets/Configs/Quest/Card.asset", SettingsPageTab.DefaultAssetPath(info));
        }

        [Test]
        public void FindAssets_ReturnsOnlyAssetsOfTheExactType()
        {
            const string folder = "Assets/__GameCoreSettingsPagesTest";
            Directory.CreateDirectory(folder);
            AssetDatabase.Refresh();
            try
            {
                AssetDatabase.CreateAsset(ScriptableObject.CreateInstance<TestQuestCardSettings>(), folder + "/B.asset");
                AssetDatabase.CreateAsset(ScriptableObject.CreateInstance<TestQuestCardSettings>(), folder + "/A.asset");
                AssetDatabase.CreateAsset(ScriptableObject.CreateInstance<TestSaveLoadSO>(), folder + "/Other.asset");

                List<Object> found = SettingsPageTab.FindAssets(typeof(TestQuestCardSettings));

                Assert.AreEqual(2, found.Count);
                Assert.AreEqual(folder + "/A.asset", AssetDatabase.GetAssetPath(found[0]), "sorted by path");
            }
            finally
            {
                AssetDatabase.DeleteAsset(folder);
            }
        }

        /// <summary>Draws a settings page with one existing asset and one missing type inside a real GUI pass.</summary>
        [UnityTest]
        public IEnumerator SettingsPage_DrawsCardsInsideARealGuiPass()
        {
            if (SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
                Assert.Ignore("IMGUI windows are not painted with -nographics; run this test with a graphics device.");

            const string folder = "Assets/__GameCoreSettingsPageDraw";
            Directory.CreateDirectory(folder);
            AssetDatabase.Refresh();
            AssetDatabase.CreateAsset(ScriptableObject.CreateInstance<TestQuestCardSettings>(), folder + "/QuestCard.asset");

            SettingsPageInfo page = GameCoreSettingsPages.BuildPages(new[] { typeof(TestQuestCardSettings), typeof(TestQuestObjectiveHudSettings) }, InAssets)[0];
            var tab = new SettingsPageTab(page);
            var window = ScriptableObject.CreateInstance<EditorToolsTests.ProbeWindowForTests>();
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

                if (window.Failure != null) Assert.Fail("SettingsPageTab.OnGUI threw: " + window.Failure);
                if (window.LayoutPasses == 0) Assert.Ignore("The editor did not run a GUI pass for the probe window in this mode.");
                Assert.AreEqual("WARN 1", tab.BadgeText, "the type without an asset is reported");
            }
            finally
            {
                tab.OnDisable();
                window.Close();
                AssetDatabase.DeleteAsset(folder);
            }
        }
    }
}
