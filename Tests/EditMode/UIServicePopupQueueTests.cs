using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Assets;
using GameCore.Kernel;
using GameCore.UI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace GameCore.Tests
{
    public sealed class UIServicePopupQueueTests
    {
        private sealed class ControllableTransition : IUITransition
        {
            public bool HoldShow;
            public bool HoldHide;
            public readonly Queue<UniTaskCompletionSource> PendingShows = new();
            public readonly Queue<UniTaskCompletionSource> PendingHides = new();

            public async UniTask PlayShowAsync(GameObject viewObject, CancellationToken ct)
            {
                if (!HoldShow) return;
                var tcs = new UniTaskCompletionSource();
                PendingShows.Enqueue(tcs);
                using (ct.Register(() => tcs.TrySetCanceled(ct)))
                {
                    await tcs.Task;
                }
            }

            public async UniTask PlayHideAsync(GameObject viewObject, CancellationToken ct)
            {
                if (!HoldHide) return;
                var tcs = new UniTaskCompletionSource();
                PendingHides.Enqueue(tcs);
                using (ct.Register(() => tcs.TrySetCanceled(ct)))
                {
                    await tcs.Task;
                }
            }

            public void CompleteNextShow()
            {
                if (PendingShows.Count > 0) PendingShows.Dequeue().TrySetResult();
            }

            public void CompleteNextHide()
            {
                if (PendingHides.Count > 0) PendingHides.Dequeue().TrySetResult();
            }
        }

        private sealed class TestUpgradePopupView : UIViewBase { }
        private sealed class TestBannerPopupView : UIViewBase { }
        private sealed class TestThirdPopupView : UIViewBase { }

        private sealed class TestHomeScreenView : UIViewBase
        {
            public object ShownModel;
            protected override UniTask OnWillShowAsync(object model, CancellationToken ct)
            {
                ShownModel = model;
                return UniTask.CompletedTask;
            }
        }
        private sealed class TestShopScreenView : UIViewBase { }

        private sealed class TestUpgradeModel
        {
            public readonly int Level;
            public readonly Action OnClosed;
            public TestUpgradeModel(int level, Action onClosed = null) { Level = level; OnClosed = onClosed; }
        }

        private sealed class TestUpgradePresenter : UIPresenterBase<TestUpgradePopupView, TestUpgradeModel>
        {
            public readonly List<int> OpenedLevels = new();
            public int ClosedCount;

            protected override UniTask OnOpenAsync(TestUpgradeModel model, CancellationToken ct)
            {
                OpenedLevels.Add(model?.Level ?? -1);
                return UniTask.CompletedTask;
            }

            protected override void OnClose()
            {
                ClosedCount++;
                Model?.OnClosed?.Invoke();
            }
        }

        private static (ServiceContainer container, UIService ui, List<GameObject> prefabs) CreateTestUi(IUITransition transition, IEventBus eventBus = null)
        {
            var prefabs = new List<GameObject>();
            var catalog = new DictionaryUIViewCatalog();

            GameObject MakePrefab<T>(string name) where T : UIViewBase
            {
                var go = new GameObject(name);
                go.AddComponent<RectTransform>();
                var view = go.AddComponent<T>();
                go.SetActive(false);
                prefabs.Add(go);
                catalog.MapPrefab(view);
                return go;
            }

            void MakeScreenPrefab<T>(string name) where T : UIViewBase
            {
                var view = MakePrefab<T>(name).GetComponent<T>();
                using var so = new UnityEditor.SerializedObject(view);
                so.FindProperty("_layer").intValue = (int)UILayer.Screen;
                so.FindProperty("_closePolicy").intValue = (int)ViewClosePolicy.DestroyAndRelease;
                so.ApplyModifiedPropertiesWithoutUndo();
            }

            MakePrefab<TestUpgradePopupView>("PF_TestUpgrade");
            MakePrefab<TestBannerPopupView>("PF_TestBanner");
            MakePrefab<TestThirdPopupView>("PF_TestThird");
            MakeScreenPrefab<TestHomeScreenView>("PF_TestHome");
            MakeScreenPrefab<TestShopScreenView>("PF_TestShop");

            var container = new ServiceContainer();
            var assets = new ResourcesAssetProvider();
            var ui = new UIService(container, assets, catalog, UIRootConfig.LandscapeOverlay, transition, eventBus);
            ui.Initialize();
            return (container, ui, prefabs);
        }

        private static void Cleanup(ServiceContainer container, UIService ui, List<GameObject> prefabs)
        {
            ui.Dispose();
            container.Dispose();
            for (int i = 0; i < prefabs.Count; i++)
            {
                if (prefabs[i] != null) UnityEngine.Object.DestroyImmediate(prefabs[i]);
            }
        }

        [UnityTest]
        public IEnumerator EnqueueSamePopupDuringInFlightHide_NeverDeadlocksOrHidesNextPopup() => UniTask.ToCoroutine(async () =>
        {
            // Reproduces the exact Demo2_SurvivorIO 10x Horde freeze:
            // Lv14 popup starts HideAsync -> during fade-out, Lv15 & Lv16 enqueue the same popup type!
            var transition = new ControllableTransition { HoldHide = true };
            var (container, ui, prefabs) = CreateTestUi(transition);
            var presenter = new TestUpgradePresenter();
            ui.RegisterPresenterFactory<TestUpgradePopupView>(_ => presenter);

            try
            {
                await ui.EnqueueAsync<TestUpgradePopupView>(new TestUpgradeModel(14), priority: 100);
                Assert.IsTrue(ui.IsOpen<TestUpgradePopupView>());
                Assert.AreEqual(new[] { 14 }, presenter.OpenedLevels);

                // Begin closing Lv14 (paused mid-HideAsync)
                var close14 = ui.CloseAsync<TestUpgradePopupView>();
                Assert.AreEqual(1, transition.PendingHides.Count, "Lv14 should be mid-HideAsync.");

                // While Lv14 is STILL fading out, Lv15 and Lv16 trigger!
                await ui.EnqueueAsync<TestUpgradePopupView>(new TestUpgradeModel(15), priority: 100);
                await ui.EnqueueAsync<TestUpgradePopupView>(new TestUpgradeModel(16), priority: 100);

                // Both Lv15 and Lv16 must wait safely in queue until Lv14 finishes HideAsync
                Assert.AreEqual(2, ui.PendingPopupCount);
                Assert.AreEqual(new[] { 14 }, presenter.OpenedLevels);

                // Finish Lv14's HideAsync -> Lv15 must immediately pump and be visibly open!
                transition.CompleteNextHide();
                await close14;

                Assert.IsTrue(ui.IsOpen<TestUpgradePopupView>(), "Lv15 must be visible after Lv14 finishes hiding.");
                Assert.IsTrue(ui.Get<TestUpgradePopupView>().gameObject.activeSelf, "Lv15 GameObject must be active.");
                Assert.AreEqual(1, ui.PendingPopupCount, "Lv16 should remain queued.");
                Assert.AreEqual(new[] { 14, 15 }, presenter.OpenedLevels);
                Assert.AreEqual(1, presenter.ClosedCount);

                // Close Lv15 -> Lv16 pumps and opens cleanly
                var close15 = ui.CloseAsync<TestUpgradePopupView>();
                transition.CompleteNextHide();
                await close15;

                Assert.IsTrue(ui.IsOpen<TestUpgradePopupView>(), "Lv16 must be visible.");
                Assert.AreEqual(0, ui.PendingPopupCount);
                Assert.AreEqual(new[] { 14, 15, 16 }, presenter.OpenedLevels);

                // Close Lv16 -> completely clean
                var close16 = ui.CloseAsync<TestUpgradePopupView>();
                transition.CompleteNextHide();
                await close16;

                Assert.IsFalse(ui.IsOpen<TestUpgradePopupView>());
                Assert.AreEqual(0, ui.PendingPopupCount);
                Assert.AreEqual(3, presenter.ClosedCount);
            }
            finally
            {
                Cleanup(container, ui, prefabs);
            }
        });

        [UnityTest]
        public IEnumerator DirectOpenSupersedingInFlightHide_KeepsViewVisibleAndAttached() => UniTask.ToCoroutine(async () =>
        {
            var transition = new ControllableTransition { HoldHide = true };
            var (container, ui, prefabs) = CreateTestUi(transition);
            var presenter = new TestUpgradePresenter();
            ui.RegisterPresenterFactory<TestUpgradePopupView>(_ => presenter);

            try
            {
                await ui.OpenAsync<TestUpgradePopupView>(new TestUpgradeModel(1));
                Assert.IsTrue(ui.IsOpen<TestUpgradePopupView>());

                var closeTask = ui.CloseAsync<TestUpgradePopupView>();
                Assert.AreEqual(1, transition.PendingHides.Count);

                // Direct reopen while previous HideAsync is still running
                await ui.OpenAsync<TestUpgradePopupView>(new TestUpgradeModel(2));
                transition.CompleteNextHide();
                await closeTask;

                Assert.IsTrue(ui.IsOpen<TestUpgradePopupView>(), "Superseded HideAsync must NOT hide the reopened view.");
                Assert.IsTrue(ui.Get<TestUpgradePopupView>().gameObject.activeSelf);
                Assert.AreEqual(new[] { 1, 2 }, presenter.OpenedLevels);
                Assert.AreEqual(1, presenter.ClosedCount, "Old HideAsync must NOT detach the new Presenter.");
            }
            finally
            {
                Cleanup(container, ui, prefabs);
            }
        });

        [UnityTest]
        public IEnumerator HidePreviousOnPopupLayer_DoesNotLeaveZombieBlockingQueue() => UniTask.ToCoroutine(async () =>
        {
            var transition = new ControllableTransition();
            var (container, ui, prefabs) = CreateTestUi(transition);

            try
            {
                await ui.OpenAsync<TestBannerPopupView>();
                Assert.IsTrue(ui.IsOpen<TestBannerPopupView>());

                await ui.OpenAsync<TestUpgradePopupView>(
                    options: new UIOpenOptions { HidePreviousOnSameLayer = true, PushToHistory = false, BlockInputDuringTransition = false });
                Assert.IsFalse(ui.IsOpen<TestBannerPopupView>());
                Assert.IsTrue(ui.IsOpen<TestUpgradePopupView>());

                await ui.EnqueueAsync<TestThirdPopupView>(priority: 10);
                Assert.AreEqual(1, ui.PendingPopupCount);

                await ui.CloseAsync<TestUpgradePopupView>();

                Assert.IsTrue(ui.IsOpen<TestThirdPopupView>(), "Queued popup must pump after replacing popup closes (no zombie on Popup stack).");
                Assert.AreEqual(0, ui.PendingPopupCount);
            }
            finally
            {
                Cleanup(container, ui, prefabs);
            }
        });

        [UnityTest]
        public IEnumerator GoBack_ReloadsAPreviousScreenThatWasDestroyedOnHide() => UniTask.ToCoroutine(async () =>
        {
            var (container, ui, prefabs) = CreateTestUi(new ControllableTransition());
            try
            {
                var replace = UIOpenOptions.Default;
                replace.HidePreviousOnSameLayer = true;
                await ui.OpenAsync<TestHomeScreenView>("home model");
                await ui.OpenAsync<TestShopScreenView>(options: replace);
                Assert.IsFalse(ui.TryGet<TestHomeScreenView>(out _), "DestroyAndRelease removes the hidden screen.");

                bool cancelled = false;
                try { await ui.GoBackAsync(new CancellationToken(true)); }
                catch (OperationCanceledException) { cancelled = true; }
                Assert.IsTrue(cancelled);
                Assert.IsTrue(ui.IsOpen<TestShopScreenView>(), "A cancelled back stays on the current screen.");

                Assert.IsTrue(await ui.GoBackAsync(), "The cancelled back must not use up a history step.");

                Assert.IsTrue(ui.IsOpen<TestHomeScreenView>());
                Assert.AreEqual("home model", ui.Get<TestHomeScreenView>().ShownModel);
                Assert.IsFalse(ui.IsOpen<TestShopScreenView>());
                Assert.IsFalse(await ui.GoBackAsync(), "Home is the first screen.");
            }
            finally
            {
                Cleanup(container, ui, prefabs);
            }
        });

        [UnityTest]
        public IEnumerator SceneUnload_ClosesSceneBoundPopup_AndOpensTheQueuedOne() => UniTask.ToCoroutine(async () =>
        {
            var bus = new EventBus();
            var (container, ui, prefabs) = CreateTestUi(new ControllableTransition(), bus);
            try
            {
                await ui.OpenAsync<TestBannerPopupView>();
                using (var so = new UnityEditor.SerializedObject(ui.Get<TestBannerPopupView>()))
                {
                    so.FindProperty("_isSceneBound").boolValue = true;
                    so.ApplyModifiedPropertiesWithoutUndo();
                }
                await ui.EnqueueAsync<TestUpgradePopupView>();
                Assert.AreEqual(1, ui.PendingPopupCount);

                bus.Publish(new SceneUnloadingEvent("Battle"));

                Assert.IsFalse(ui.IsOpen<TestBannerPopupView>());
                Assert.IsTrue(ui.IsOpen<TestUpgradePopupView>());
            }
            finally
            {
                Cleanup(container, ui, prefabs);
            }
        });

        [UnityTest]
        public IEnumerator CloseDuringShowAsync_StillPumpsNextQueuedPopup() => UniTask.ToCoroutine(async () =>
        {
            var transition = new ControllableTransition { HoldShow = true, HoldHide = false };
            var (container, ui, prefabs) = CreateTestUi(transition);

            try
            {
                // Enqueue PopupA (blocked inside ShowAsync) and PopupB (waiting in queue)
                await ui.EnqueueAsync<TestBannerPopupView>(priority: 50);
                await ui.EnqueueAsync<TestUpgradePopupView>(priority: 100);
                Assert.AreEqual(1, transition.PendingShows.Count);
                Assert.AreEqual(1, ui.PendingPopupCount);

                // Close PopupA while ProcessQueueAsync is STILL awaiting PopupA's ShowAsync!
                await ui.CloseAsync<TestBannerPopupView>();

                // ProcessQueueAsync's finally must re-pump PopupB immediately!
                Assert.AreEqual(0, ui.PendingPopupCount, "PopupB should have been dequeued by ProcessQueueAsync finally.");
                Assert.IsTrue(ui.IsOpen<TestUpgradePopupView>(), "PopupB should now be opening/visible.");

                transition.CompleteNextShow();
                Assert.IsTrue(ui.IsOpen<TestUpgradePopupView>());
            }
            finally
            {
                Cleanup(container, ui, prefabs);
            }
        });
    }
}
