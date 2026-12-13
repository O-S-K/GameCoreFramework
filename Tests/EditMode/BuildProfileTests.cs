using System.IO;
using GameCore.Editor.Build;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace GameCore.Tests
{
    public sealed class BuildProfileTests
    {
        private const string Folder = "Assets/__BuildProfileTests";

        [TearDown]
        public void TearDown()
        {
            if (AssetDatabase.IsValidFolder(Folder)) AssetDatabase.DeleteAsset(Folder);
        }

        [Test]
        public void Presets_FollowTheReleaseLanes()
        {
            var p = ScriptableObject.CreateInstance<GameCoreBuildProfileSO>();
            try
            {
                GameCoreBuildProfileSO.ApplyPreset(p, BuildEnvironmentKind.Dev);
                Assert.IsTrue(p.DevelopmentBuild);
                CollectionAssert.Contains(p.DefinesToAdd, "GAMECORE_DEBUG");

                GameCoreBuildProfileSO.ApplyPreset(p, BuildEnvironmentKind.Prod);
                Assert.AreEqual("Prod", p.ProfileName);
                Assert.IsFalse(p.DevelopmentBuild);
                Assert.IsFalse(p.AllowDebugging);
                Assert.AreEqual(ScriptingImplementation.IL2CPP, p.ScriptingBackend);
                Assert.IsTrue(p.BuildAppBundle);
                CollectionAssert.Contains(p.ForbiddenDefines, "GAMECORE_DEBUG");
                Assert.IsTrue(p.RequireCustomKeystoreOnProd);
            }
            finally { Object.DestroyImmediate(p); }
        }

        [Test]
        public void CreateDefaultProfiles_MakesThreeAssets_AndReusesThem()
        {
            var first = GameCoreBuildRunner.CreateDefaultProfiles(Folder);
            Assert.AreEqual(3, first.Length);
            Assert.AreEqual(BuildEnvironmentKind.Dev, first[0].Environment);
            Assert.AreEqual(BuildEnvironmentKind.Prod, first[2].Environment);
            Assert.IsTrue(File.Exists(Folder + "/BuildProfile_Prod.asset"));

            first[2].OutputDirectory = "CustomOut";
            var second = GameCoreBuildRunner.CreateDefaultProfiles(Folder);
            Assert.AreSame(first[2], second[2], "existing profiles are loaded, not overwritten");
            Assert.AreEqual("CustomOut", second[2].OutputDirectory);
            Assert.AreSame(second[1], GameCoreBuildRunner.FindProfile("staging"));
        }

        [Test]
        public void OutputPath_ReplacesTokens_AndPicksTheExtension()
        {
            var p = ScriptableObject.CreateInstance<GameCoreBuildProfileSO>();
            try
            {
                GameCoreBuildProfileSO.ApplyPreset(p, BuildEnvironmentKind.Prod);
                p.TargetPlatform = BuildTarget.Android;
                p.OutputDirectory = "Out";
                p.OutputFileNamePattern = "{product}_{profile}_v{version}_{code}.{ext}";
                string path = GameCoreBuildRunner.ResolveOutputPath(p);
                StringAssert.StartsWith("Out/Android/", path);
                StringAssert.Contains("_Prod_v" + PlayerSettings.bundleVersion.Replace(' ', '_'), path);
                StringAssert.EndsWith(".aab", path);
                p.BuildAppBundle = false;
                StringAssert.EndsWith(".apk", GameCoreBuildRunner.ResolveOutputPath(p));
                p.TargetPlatform = BuildTarget.iOS;
                Assert.IsFalse(GameCoreBuildRunner.ResolveOutputPath(p).EndsWith("."), "iOS builds into a folder");
            }
            finally { Object.DestroyImmediate(p); }
        }

        [Test]
        public void ProdWithDevelopmentFlags_IsBlocked()
        {
            var p = ScriptableObject.CreateInstance<GameCoreBuildProfileSO>();
            try
            {
                GameCoreBuildProfileSO.ApplyPreset(p, BuildEnvironmentKind.Prod);
                p.RunSecurityAuditIfInstalled = false;
                p.DevelopmentBuild = true;
                var r = GameCoreBuildRunner.ValidateProfile(p, new string[0]);
                Assert.IsTrue(r.Has("PROD_DEVELOPMENT"), r.ToString());
                Assert.IsFalse(r.CanBuild);
            }
            finally { Object.DestroyImmediate(p); }
        }
    }
}
