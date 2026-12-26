using System.Collections.Generic;
using GameCore.Abstractions;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace GameCore.UI
{
    // Keyboard / gamepad focus: keeps the EventSystem selection inside the top popup (or screen), restores it when views
    // open and close, and scrolls lists to it. Does nothing until something sets FocusMode (com.gamecore.input does).
    public sealed partial class UIService
    {
        private const float ScrollSpeed = 18f;

        private static readonly Vector3[] s_Corners = new Vector3[4];

        private readonly List<Selectable> _selectableBuffer = new(32);
        private readonly List<(Selectable Item, Navigation Original)> _silenced = new(32);
        private UIFocusMode _focusMode;
        private ViewInstanceRecord _focusScope;
        private bool _skipFocusTick;
        private bool _scrollToFocus;

        public UIFocusMode FocusMode
        {
            get => _focusMode;
            set
            {
                if (_focusMode == value) return;
                _focusMode = value;
                if (value != UIFocusMode.Navigation) SetFocusScope(null);
                // The press that switched to navigation must only show the focus, not also move or click it.
                else _skipFocusTick = true;
            }
        }

        public bool IsInputBlocked => _inputBlockCount > 0;
        public bool HasOpenPopup => FindTopOpen(UILayer.Popup) != null;

        public void UnscaledTick(float unscaledDeltaTime)
        {
            if (_focusMode == UIFocusMode.Off || _rootObject == null) return;
            var events = EventSystem.current;
            if (events == null || events.alreadySelecting) return;

            if (_focusMode == UIFocusMode.Navigation)
                SetFocusScope(FindTopOpen(UILayer.Popup) ?? FindTopOpen(UILayer.Screen));

            var selected = events.currentSelectedGameObject;
            bool isOurs = selected != null && selected.transform.IsChildOf(_rootObject.transform);
            if (selected != null && !isOurs && selected.activeInHierarchy) return; // another canvas (tutorial, debug) has the focus

            if (_focusMode == UIFocusMode.Pointer)
            {
                if (isOurs && !IsBeingUsed(selected)) events.SetSelectedGameObject(null);
                return;
            }

            if (_skipFocusTick)
            {
                _skipFocusTick = false;
                return;
            }

            // The input blocker only stops raycasts; without a selection, Submit does nothing either.
            if (_focusScope == null || IsInputBlocked)
            {
                if (isOurs) events.SetSelectedGameObject(null);
                return;
            }

            if (isOurs && IsUsable(selected) && IsInScope(selected))
            {
                if (_focusScope.LastFocus != selected)
                {
                    _focusScope.LastFocus = selected;
                    _scrollToFocus = true;
                }
                if (_scrollToFocus) _scrollToFocus = !ScrollIntoView(selected, unscaledDeltaTime);
                return;
            }

            var next = PickFocus(_focusScope);
            if (next != selected) events.SetSelectedGameObject(next);
        }

        private ViewInstanceRecord FindTopOpen(UILayer layer)
        {
            if (!_layerStacks.TryGetValue(layer, out var stack)) return null;
            for (int i = stack.Count - 1; i >= 0; i--)
            {
                var rec = stack[i];
                if (rec.ViewComponent != null && !rec.IsHiding && (rec.IsOpening || rec.View.IsVisible)) return rec;
            }
            return null;
        }

        private GameObject PickFocus(ViewInstanceRecord scope)
        {
            if (IsUsable(scope.LastFocus)) return scope.LastFocus;
            if (scope.View is IUIFocusTarget target && IsUsable(target.DefaultFocus)) return target.DefaultFocus;

            scope.ViewComponent.GetComponentsInChildren(false, _selectableBuffer);
            for (int i = 0; i < _selectableBuffer.Count; i++)
            {
                var item = _selectableBuffer[i];
                if (item.navigation.mode != Navigation.Mode.None && IsUsable(item.gameObject)) return item.gameObject;
            }
            return null;
        }

        // Automatic navigation looks at every Selectable on screen, so the ones outside the scope are switched off meanwhile.
        private void SetFocusScope(ViewInstanceRecord scope)
        {
            if (_focusScope == scope) return;
            _focusScope = scope;

            for (int i = 0; i < _silenced.Count; i++)
            {
                var (item, original) = _silenced[i];
                if (item != null && item.navigation.mode == Navigation.Mode.None) item.navigation = original;
            }
            _silenced.Clear();
            if (scope == null) return;

            var all = Selectable.allSelectablesArray;
            for (int i = 0; i < all.Length; i++)
            {
                var item = all[i];
                if (item.navigation.mode == Navigation.Mode.None || IsInScope(item.gameObject)
                    || !item.transform.IsChildOf(_rootObject.transform)) continue;
                _silenced.Add((item, item.navigation));
                item.navigation = new Navigation { mode = Navigation.Mode.None };
            }
        }

        private bool IsInScope(GameObject go) => go.transform.IsChildOf(_focusScope.ViewComponent.transform);

        private static bool IsUsable(GameObject go) =>
            go != null && go.activeInHierarchy && (!go.TryGetComponent<Selectable>(out var s) || (s.enabled && s.IsInteractable()));

        // A text field, or an item of an open dropdown list, which needs the selection to close on Cancel. Buttons are neither.
        private static bool IsBeingUsed(GameObject go) =>
            go.TryGetComponent<IUpdateSelectedHandler>(out _)
            || (go.TryGetComponent<ICancelHandler>(out _) && go.transform.parent.GetComponentInParent<ICancelHandler>() != null);

        /// <summary>Moves the parent ScrollRect a step towards the selected item. Returns true once the item is fully visible.</summary>
        private static bool ScrollIntoView(GameObject selected, float dt)
        {
            var scroll = selected.GetComponentInParent<ScrollRect>();
            if (scroll == null || scroll.content == null || !selected.transform.IsChildOf(scroll.content)) return true;
            if (selected.transform is not RectTransform item) return true;

            var viewport = scroll.viewport != null ? scroll.viewport : (RectTransform)scroll.transform;
            item.GetWorldCorners(s_Corners);
            Vector2 min = viewport.InverseTransformPoint(s_Corners[0]);
            Vector2 max = viewport.InverseTransformPoint(s_Corners[2]);
            Rect view = viewport.rect;

            var delta = Vector2.zero;
            if (scroll.vertical)
            {
                if (max.y > view.yMax || max.y - min.y > view.height) delta.y = view.yMax - max.y;
                else if (min.y < view.yMin) delta.y = view.yMin - min.y;
            }
            if (scroll.horizontal)
            {
                if (min.x < view.xMin || max.x - min.x > view.width) delta.x = view.xMin - min.x;
                else if (max.x > view.xMax) delta.x = view.xMax - max.x;
            }

            bool done = delta.sqrMagnitude < 1f;
            if (delta != Vector2.zero)
            {
                scroll.StopMovement();
                scroll.content.anchoredPosition += done ? delta : delta * (1f - Mathf.Exp(-ScrollSpeed * dt));
            }
            return done;
        }
    }
}
