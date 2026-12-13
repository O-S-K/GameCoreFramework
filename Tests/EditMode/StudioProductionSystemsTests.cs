using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Data;
using GameCore.Editor.Build;
using GameCore.Editor.Data;
using GameCore.Kernel;
using GameCore.Performance;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace GameCore.Tests
{
    public sealed class StudioProductionSystemsTests
    {
        [Serializable]
        private sealed class SampleEnemyRow : IDataRow<string>, IDataRowValidatable
        {
            [DataColumn("Id", Required = true)] public string IdField;
            [DataColumn("Variant", Required = false)] public string VariantField;
            [DataColumn("Hp", Required = true)] public int Hp;
            [DataColumn("Speed", Required = true)] public float Speed;
            [DataColumn("Tags", Required = false)] public string[] Tags;

            public string Id => IdField;
            public string Variant => VariantField;

            public void ValidateRow(List<string> errors)
            {
                if (Hp <= 0) errors.Add($"Enemy '{IdField}' Hp must be > 0 (was {Hp}).");
                if (Speed < 0f) errors.Add($"Enemy '{IdField}' Speed must be >= 0 (was {Speed}).");
            }
        }

        private sealed class SampleEnemyTableSO : DataTableSO<string, SampleEnemyRow> { }

        [UnityTest]
        public IEnumerator AsyncBootPipeline_OptionalStepTimeout_ContinuesAndRecordsReport() => UniTask.ToCoroutine(async () =>
        {
            var pipeline = new AsyncBootPipeline();
            bool finalStepRan = false;

            pipeline
                .AddStep("FastCritical", (_, __) => UniTask.CompletedTask)
                .AddStep(
                    "SlowOptionalSdk",
                    async (_, ct) => await Task.Delay(5000, ct),
                    timeoutSeconds: 0.05f,
                    isOptional: true)
                .AddStep("AfterOptional", (_, __) =>
                {
                    finalStepRan = true;
                    return UniTask.CompletedTask;
                });

            var report = await pipeline.RunWithReportAsync();

            Assert.IsTrue(finalStepRan, "Pipeline should continue after optional step timeout.");
            Assert.IsTrue(report.Succeeded);
            Assert.IsTrue(report.HasWarnings);
            Assert.AreEqual(3, report.Steps.Count);
            Assert.AreEqual(BootStepStatus.Succeeded, report.Steps[0].Status);
            Assert.AreEqual(BootStepStatus.TimedOut, report.Steps[1].Status);
            Assert.AreEqual(BootStepStatus.Succeeded, report.Steps[2].Status);
        });

        [UnityTest]
        public IEnumerator AsyncBootPipeline_CriticalStepTimeout_ThrowsTimeoutException() => UniTask.ToCoroutine(async () =>
        {
            var pipeline = new AsyncBootPipeline();
            pipeline.AddStep(
                "HangingCritical",
                async (_, ct) => await Task.Delay(5000, ct),
                timeoutSeconds: 0.05f,
                isOptional: false);

            bool threwTimeout = false;
            try
            {
                await pipeline.RunWithReportAsync();
            }
            catch (TimeoutException)
            {
                threwTimeout = true;
            }

            Assert.IsTrue(threwTimeout, "Critical boot step timeout must throw TimeoutException.");
            Assert.IsFalse(pipeline.LastReport.Succeeded);
            Assert.AreEqual(BootStepStatus.FailedCritical, pipeline.LastReport.Steps[0].Status);
        });

        [Test]
        public void AsyncBootPipeline_ParallelOptionalFailure_DoesNotBlockOtherSteps()
        {
            bool siblingDone = false;
            var pipeline = new AsyncBootPipeline();
            pipeline.AddParallel(
                "ParallelInit",
                new DelegateBootStep("OptionalFail", (_, __) => throw new InvalidOperationException("offline"), isOptional: true),
                new DelegateBootStep("SiblingOk", (_, __) =>
                {
                    siblingDone = true;
                    return UniTask.CompletedTask;
                }));

            var report = pipeline.RunWithReportAsync().GetAwaiter().GetResult();

            Assert.IsTrue(siblingDone);
            Assert.IsTrue(report.Succeeded);
            Assert.IsTrue(report.HasWarnings);
            Assert.AreEqual(2, report.Steps.Count);
        }

        [Test]
        public void DeviceTierClassifier_ClassifiesMobileAndDesktopHardwareAccurately()
        {
            var lowPhone = new DeviceHardwareSpecs(3072, 512, 4, "Mali-G52 MC2", isMobilePlatform: true);
            var midPhone = new DeviceHardwareSpecs(4096, 1024, 8, "Adreno (TM) 640", isMobilePlatform: true);
            var flagshipPhone = new DeviceHardwareSpecs(8192, 2048, 8, "Apple A17 Pro GPU", isMobilePlatform: true);
            var highPc = new DeviceHardwareSpecs(32768, 12288, 16, "NVIDIA GeForce RTX 4070", isMobilePlatform: false);

            Assert.AreEqual(DeviceTier.Low, DeviceTierClassifier.Classify(in lowPhone));
            Assert.AreEqual(DeviceTier.Medium, DeviceTierClassifier.Classify(in midPhone));
            Assert.AreEqual(DeviceTier.Ultra, DeviceTierClassifier.Classify(in flagshipPhone));
            Assert.AreEqual(DeviceTier.Ultra, DeviceTierClassifier.Classify(in highPc));
        }

        [Test]
        public void PerformanceService_AdaptiveThermalGuard_StepsDownOnSustainedLowFps()
        {
            var profile = ScriptableObject.CreateInstance<PerformanceProfileSO>();
            profile.SampleWindowSeconds = 1f;
            profile.StepDownFpsRatio = 0.75f;
            profile.ConsecutiveWindowsToStepDown = 2;
            profile.OverrideTierInEditor = false;

            var bus = new EventBus();
            PerformanceTierChangedEvent lastEvent = default;
            int eventCount = 0;
            bus.Subscribe<PerformanceTierChangedEvent>(e =>
            {
                lastEvent = e;
                eventCount++;
            });

            var flagship = new DeviceHardwareSpecs(16384, 8192, 8, "Apple A18 Pro", isMobilePlatform: true);
            using var service = new PerformanceService(profile, bus, null, null, specsOverride: flagship, applyUnitySettings: false);

            Assert.AreEqual(DeviceTier.Ultra, service.ActiveTier);

            // Simulate 2 consecutive 1-second windows at ~20 FPS (dt = 0.05s -> 20 frames = 1.0s)
            for (int i = 0; i < 40; i++)
                service.UnscaledTick(0.05f);

            Assert.AreEqual(DeviceTier.High, service.ActiveTier);
            Assert.AreEqual(1, eventCount);
            Assert.IsTrue(lastEvent.TriggeredByThermalGuard);
            Assert.AreEqual(DeviceTier.Ultra, lastEvent.PreviousTier);
            Assert.AreEqual(DeviceTier.High, lastEvent.NewTier);

            UnityEngine.Object.DestroyImmediate(profile);
        }

        [Test]
        public void DataTableBaker_BakesValidCsvWithABVariantsAndZeroGcQuery()
        {
            string csv =
                "# Comment row ignored\n" +
                "Id,Variant,Hp,Speed,Tags\n" +
                "goblin,,100,3.5,melee|fast\n" +
                "goblin,exp_hard,160,4.2,melee|fast|buffed\n" +
                "orc,,250,2.1,tank\n";

            var table = ScriptableObject.CreateInstance<SampleEnemyTableSO>();
            try
            {
                DataBakeReport report = DataTableBaker.BakeFromCsvText(table, csv, saveAsset: false);
                Assert.IsTrue(report.Success, string.Join("\n", report.Errors));
                Assert.AreEqual(3, report.RowCount);

                Assert.IsTrue(table.TryGet("goblin", out var baseGoblin));
                Assert.AreEqual(100, baseGoblin.Hp);
                Assert.AreEqual(2, baseGoblin.Tags.Length);

                // A/B variant override hit
                Assert.IsTrue(table.TryGet("goblin", out var hardGoblin, abVariant: "exp_hard"));
                Assert.AreEqual(160, hardGoblin.Hp);

                // A/B variant fallback to base row when variant has no override
                Assert.IsTrue(table.TryGet("orc", out var hardOrc, abVariant: "exp_hard"));
                Assert.AreEqual(250, hardOrc.Hp);

                // Service-level ActiveVariant query
                var service = new DataTableService();
                service.Register(table);
                service.SetActiveVariant("exp_hard");
                Assert.IsTrue(service.TryGetRow<SampleEnemyTableSO, string, SampleEnemyRow>("goblin", out var viaService));
                Assert.AreEqual(160, viaService.Hp);

                // Zero-GC reusable buffer query
                var buffer = new List<SampleEnemyRow>(4);
                int count = table.FillWhere(r => r.Hp >= 150, buffer, abVariant: "exp_hard");
                Assert.AreEqual(2, count);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(table);
            }
        }

        [Test]
        public void DataTableBaker_ReportsAllSchemaParseDuplicateAndInvariantErrorsInOnePass()
        {
            string badCsv =
                "Id,Variant,Hp,Speed\n" +
                "goblin,,not_an_int,3.5\n" +
                "goblin,,-10,-2.0\n";

            var table = ScriptableObject.CreateInstance<SampleEnemyTableSO>();
            try
            {
                DataBakeReport report = DataTableBaker.BakeFromCsvText(table, badCsv, saveAsset: false);
                Assert.IsFalse(report.Success);
                // Must report parse error, duplicate key, Hp <= 0, and Speed < 0 ALL in one pass!
                Assert.GreaterOrEqual(report.Errors.Count, 4, string.Join("\n", report.Errors));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(table);
            }
        }

        [Test]
        public void BuildProfileValidator_BlocksForbiddenDebugDefineInProdProfile()
        {
            var prod = ScriptableObject.CreateInstance<GameCoreBuildProfileSO>();
            try
            {
                GameCoreBuildProfileSO.ApplyPreset(prod, BuildEnvironmentKind.Prod);
                prod.RunSecurityAuditIfInstalled = false;
                // Simulate accidental DefinesToAdd leaving GAMECORE_DEBUG active while ForbiddenDefines bans it
                prod.DefinesToAdd = new[] { "GAMECORE_DEBUG" };

                var report = GameCoreBuildRunner.ValidateProfile(prod, activeDefinesOverride: new[] { "GAMECORE_DEBUG" });
                Assert.IsFalse(report.CanBuild, "Prod profile must reject active forbidden GAMECORE_DEBUG define.");
                Assert.IsTrue(report.Has("FORBIDDEN_DEFINE"), report.ToString());

                // Without the stray define the forbidden-define check passes (other checks depend on the project).
                prod.DefinesToAdd = new string[0];
                var clean = GameCoreBuildRunner.ValidateProfile(prod, activeDefinesOverride: new[] { "GAMECORE_DEBUG", "MY_GAME" });
                Assert.IsFalse(clean.Has("FORBIDDEN_DEFINE"), clean.ToString());
                CollectionAssert.AreEquivalent(new[] { "MY_GAME" }, GameCoreBuildRunner.EffectiveDefines(prod, new[] { "GAMECORE_DEBUG", "MY_GAME" }));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(prod);
            }
        }
    }
}
