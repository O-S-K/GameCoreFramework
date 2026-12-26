using System.Collections;
using System.Collections.Generic;
using GameCore.Abstractions;
using GameCore.Assets;
using GameCore.Kernel;
using GameCore.UI;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.TestTools;
using UnityEngine.UI;

namespace GameCore.Tests.PlayMode
{
    /// <summary>Focus without any input package. Real devices are covered by com.gamecore.input.</summary>
    public sealed class UIFocusPlayModeTests
    {
        private sealed class ListScreen : UIViewBase { }
        private sealed class InfoPopup : UIViewBase { }

        private sealed class Row : MonoBehaviour, IVirtualScrollItem<int>
        {
            public int Index;
            public void Bind(int index, int model) => Index = index;
            public void OnRecycled() { }
        }

        private sealed class RowList : VirtualScrollView<int, Row> { }

        private readonly List<GameObject> _owned = new();
        private ServiceContainer _container;
        private EventSystem _events;
        private UIService _ui;

        [SetUp]
        public void SetUp()
        {
            _events = Own(new GameObject("EventSystem")).AddComponent<EventSystem>();
            EventSystem.current = _events; // GameCore Debug may have made its own
            var catalog = new DictionaryUIViewCatalog();
            catalog.MapPrefab(MakeView<ListScreen>(UILayer.Screen));
            catalog.MapPrefab(MakeView<InfoPopup>(UILayer.Popup));
            _container = new ServiceContainer();
            _ui = new UIService(_container, new ResourcesAssetProvider(), catalog, UIRootConfig.LandscapeOverlay, new InstantUITransition());
            _ui.Initialize();
        }

        [TearDown]
        public void TearDown()
        {
            _ui.Dispose();
            _container.Dispose();
            foreach (var go in _owned) Object.DestroyImmediate(go);
            _owned.Clear();
        }

        private GameObject Own(GameObject go) { _owned.Add(go); return go; }

        private T MakeView<T>(UILayer layer) where T : UIViewBase
        {
            var go = Own(new GameObject(typeof(T).Name, typeof(RectTransform)));
            go.SetActive(false);
            var view = go.AddComponent<T>();
            typeof(UIViewBase).GetField("_layer", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).SetValue(view, layer);
            return view;
        }

        private static Button AddButton(Transform parent)
        {
            var go = new GameObject("Button", typeof(RectTransform), typeof(Image), typeof(Button));
            go.transform.SetParent(parent, false);
            return go.GetComponent<Button>();
        }

        private void Ticks(int count = 3)
        {
            for (int i = 0; i < count; i++) _ui.UnscaledTick(0.05f);
        }

        [UnityTest]
        public IEnumerator Games_that_do_not_use_focus_keep_their_own_selection()
        {
            _ui.Open<ListScreen>();
            var button = AddButton(_ui.Get<ListScreen>().transform);
            yield return null;
            Ticks();
            Assert.IsNull(_events.currentSelectedGameObject);
            _events.SetSelectedGameObject(button.gameObject);
            Ticks();
            Assert.AreSame(button.gameObject, _events.currentSelectedGameObject);
        }

        [UnityTest]
        public IEnumerator Popup_without_buttons_blocks_the_screen_behind_and_navigation_settings_come_back()
        {
            _ui.Open<ListScreen>();
            var button = AddButton(_ui.Get<ListScreen>().transform);
            var original = new Navigation { mode = Navigation.Mode.Horizontal };
            button.navigation = original;
            _ui.FocusMode = UIFocusMode.Navigation;
            Ticks();
            Assert.AreSame(button.gameObject, _events.currentSelectedGameObject);

            _ui.Open<InfoPopup>();
            Ticks();
            Assert.IsTrue(_ui.HasOpenPopup);
            Assert.IsNull(_events.currentSelectedGameObject);
            Assert.AreEqual(Navigation.Mode.None, button.navigation.mode);

            _ui.Close<InfoPopup>();
            Ticks();
            Assert.AreSame(button.gameObject, _events.currentSelectedGameObject);
            Assert.AreEqual(original, button.navigation);

            _ui.Open<InfoPopup>();
            Ticks();
            _ui.FocusMode = UIFocusMode.Pointer;
            Assert.AreEqual(original, button.navigation);
            yield return null;
        }

        [UnityTest]
        public IEnumerator Long_list_scrolls_with_the_focus_and_keeps_it_when_the_data_changes()
        {
            _ui.Open<ListScreen>();
            var screen = _ui.Get<ListScreen>();
            Assert.IsNotNull(screen);
            var rowPrefab = Own(new GameObject("Row", typeof(RectTransform), typeof(Image), typeof(Button), typeof(Row)));
            var list = new GameObject("List", typeof(RectTransform), typeof(ScrollRect));
            list.transform.SetParent(screen.transform, false);
            ((RectTransform)list.transform).sizeDelta = new Vector2(200f, 300f);
            var content = new GameObject("Content", typeof(RectTransform));
            content.transform.SetParent(list.transform, false);
            var scroll = list.GetComponent<ScrollRect>();
            scroll.content = (RectTransform)content.transform;
            var rows = list.AddComponent<RowList>();
            rows.ConfigureRuntime(rowPrefab.GetComponent<Row>(), itemSize: new Vector2(200f, 100f), spacing: Vector2.zero);
            var data = new int[100];
            rows.SetData(data);
            _ui.FocusMode = UIFocusMode.Navigation;
            yield return null;
            Ticks();
            Row Focused() => _events.currentSelectedGameObject.GetComponent<Row>();
            Assert.AreEqual(0, Focused().Index);

            for (int i = 1; i <= 20; i++)
            {
                ExecuteEvents.Execute(_events.currentSelectedGameObject,
                    new AxisEventData(_events) { moveDir = MoveDirection.Down }, ExecuteEvents.moveHandler);
                for (int f = 0; f < 12; f++) { Ticks(1); yield return null; }
                Assert.AreEqual(i, Focused().Index);
            }
            Assert.AreEqual(21 * 100f - 300f, scroll.content.anchoredPosition.y, 1f, "Row 20 is the last visible one.");

            rows.SetData(data, resetPosition: false);
            Ticks();
            Assert.AreEqual(20, Focused().Index);
        }
    }
}
