using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Kernel;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace GameCore.UI
{
    public enum ScrollAxis : byte
    {
        Vertical = 0,
        Horizontal = 1
    }

    public enum ScrollAlignment : byte
    {
        Start = 0,
        Center = 1,
        End = 2
    }

    public interface IVirtualScrollItem<in TModel>
    {
        void Bind(int index, TModel model);
        void OnRecycled();
    }

    /// <summary>
    /// High-performance virtualized ScrollView (List + Grid + Snap + Infinite Loop + JumpToIndexAsync).
    /// Zero Odin, zero DOTween, zero LayoutGroup rebuild spikes. Handles 10,000+ items with O(visible) GameObjects.
    /// </summary>
    [RequireComponent(typeof(ScrollRect))]
    public abstract class VirtualScrollView<TModel, TItemView> : MonoBehaviour, IBeginDragHandler, IEndDragHandler
        where TItemView : Component, IVirtualScrollItem<TModel>
    {
        [Header("Prefab & Layout")]
        [SerializeField] private TItemView _itemPrefab;
        [SerializeField] private ScrollAxis _axis = ScrollAxis.Vertical;
        [SerializeField, Min(1)] private int _crossAxisCount = 1;
        [SerializeField] private Vector2 _itemSize = new(200f, 100f);
        [SerializeField] private Vector2 _spacing = new(8f, 8f);
        [SerializeField] private Vector2 _paddingStart = Vector2.zero;
        [SerializeField] private Vector2 _paddingEnd = Vector2.zero;

        [Header("Virtualization")]
        [SerializeField, Min(0)] private int _bufferLines = 2;
        [SerializeField, Min(0)] private int _prewarmCount = 0;

        [Header("Snap & Infinite")]
        [SerializeField] private bool _enableSnap = false;
        [SerializeField, Min(0.05f)] private float _snapDuration = 0.2f;
        [SerializeField] private ScrollAlignment _snapAlignment = ScrollAlignment.Center;
        [SerializeField] private bool _isInfinite = false;

        private ScrollRect _scrollRect;
        private RectTransform _viewport;
        private RectTransform _content;

        private IReadOnlyList<TModel> _data = Array.Empty<TModel>();
        private readonly Stack<TItemView> _pool = new(16);
        private readonly Dictionary<int, TItemView> _activeItems = new(32);
        private readonly List<int> _recycleBuffer = new(16);

        private CancellationTokenSource _scrollAnimCts;
        private bool _isDragging;
        private bool _isInitialized;
        private int _lastFirstIndex = int.MinValue;
        private int _lastEndIndex = int.MinValue;

        public int ItemCount => _data?.Count ?? 0;

        /// <summary>
        /// Allows configuring layout parameters from code (useful for procedural or runtime-built UI).
        /// </summary>
        public void ConfigureRuntime(
            TItemView itemPrefab,
            ScrollAxis axis = ScrollAxis.Vertical,
            int crossAxisCount = 1,
            Vector2? itemSize = null,
            Vector2? spacing = null,
            Vector2? paddingStart = null,
            Vector2? paddingEnd = null,
            int bufferLines = 2)
        {
            _itemPrefab = itemPrefab;
            _axis = axis;
            _crossAxisCount = Mathf.Max(1, crossAxisCount);
            if (itemSize.HasValue) _itemSize = itemSize.Value;
            if (spacing.HasValue) _spacing = spacing.Value;
            if (paddingStart.HasValue) _paddingStart = paddingStart.Value;
            if (paddingEnd.HasValue) _paddingEnd = paddingEnd.Value;
            _bufferLines = Mathf.Max(0, bufferLines);
        }

        protected virtual void Awake() => EnsureInitialized();

        protected virtual void OnDestroy()
        {
            CancelScrollAnimation();
            if (_scrollRect != null)
                _scrollRect.onValueChanged.RemoveListener(OnScrollValueChanged);
        }

        public void SetData(IReadOnlyList<TModel> data, bool resetPosition = true)
        {
            EnsureInitialized();
            _data = data ?? Array.Empty<TModel>();
            var focus = CaptureFocus();
            RecycleAllActive();
            RebuildContentSize();

            if (resetPosition)
            {
                _content.anchoredPosition = _isInfinite && ItemCount > 0
                    ? GetPositionForVirtualIndex(ItemCount * 500)
                    : Vector2.zero;
            }

            _lastFirstIndex = int.MinValue;
            _lastEndIndex = int.MinValue;
            RefreshVisibleItems(forceRebind: true);
            RestoreFocus(focus);
        }

        // Items change GameObjects when they are recycled, so the selection has to follow the index, not the object.
        private (int Index, int Child) CaptureFocus()
        {
            var selected = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
            if (selected == null || !selected.transform.IsChildOf(_content)) return (-1, 0);
            foreach (var kv in _activeItems)
            {
                if (!selected.transform.IsChildOf(kv.Value.transform)) continue;
                var children = kv.Value.GetComponentsInChildren<Selectable>(true);
                return (kv.Key, Mathf.Max(0, Array.FindIndex(children, c => c.gameObject == selected)));
            }
            return (-1, 0);
        }

        private void RestoreFocus((int Index, int Child) focus)
        {
            if (focus.Index < 0 || !_activeItems.TryGetValue(focus.Index, out var item)) return;
            var children = item.GetComponentsInChildren<Selectable>(true);
            if (focus.Child < children.Length) EventSystem.current.SetSelectedGameObject(children[focus.Child].gameObject);
        }

        /// <summary>
        /// Binds directly to a ReactiveList&lt;TModel&gt; (zero reflection, returns IDisposable for SubscriptionBag).
        /// </summary>
        public IDisposable Bind(ReactiveList<TModel> reactiveList, bool resetPosition = true)
        {
            if (reactiveList == null) throw new ArgumentNullException(nameof(reactiveList));
            SetData(reactiveList, resetPosition);
            return reactiveList.Subscribe(_ => RefreshDataInPlace());
        }

        public void RefreshDataInPlace()
        {
            EnsureInitialized();
            RebuildContentSize();
            RefreshVisibleItems(forceRebind: true);
        }

        public async UniTask JumpToIndexAsync(
            int index,
            float duration = 0.3f,
            ScrollAlignment alignment = ScrollAlignment.Start,
            bool useUnscaledTime = true,
            CancellationToken ct = default)
        {
            EnsureInitialized();
            if (ItemCount == 0) return;

            int clamped = _isInfinite ? index : Mathf.Clamp(index, 0, ItemCount - 1);
            Vector2 targetPos = ClampContentPosition(ComputeAlignedPosition(clamped, alignment));

            CancelScrollAnimation();
            _scrollRect.StopMovement();

            if (duration <= 0f)
            {
                _content.anchoredPosition = targetPos;
                RefreshVisibleItems(forceRebind: false);
                return;
            }

            _scrollAnimCts = CancellationTokenSource.CreateLinkedTokenSource(ct, this.GetCancellationTokenOnDestroy());
            var linkedCt = _scrollAnimCts.Token;

            Vector2 startPos = _content.anchoredPosition;
            float elapsed = 0f;
            while (elapsed < duration)
            {
                linkedCt.ThrowIfCancellationRequested();
                elapsed += useUnscaledTime ? Time.unscaledDeltaTime : Time.deltaTime;
                float t = Mathf.Clamp01(elapsed / duration);
                float eased = 1f - Mathf.Pow(1f - t, 3f); // EaseOutCubic
                _content.anchoredPosition = Vector2.LerpUnclamped(startPos, targetPos, eased);
                RefreshVisibleItems(forceRebind: false);
                await UniTask.Yield(PlayerLoopTiming.Update, linkedCt);
            }

            _content.anchoredPosition = targetPos;
            RefreshVisibleItems(forceRebind: false);
        }

        public void OnBeginDrag(PointerEventData eventData)
        {
            _isDragging = true;
            CancelScrollAnimation();
        }

        public void OnEndDrag(PointerEventData eventData)
        {
            _isDragging = false;
            if (_enableSnap && ItemCount > 0)
                SnapToNearestAsync().Forget();
        }

        private async UniTaskVoid SnapToNearestAsync()
        {
            // Wait briefly for inertia to settle slightly before snapping
            await UniTask.Yield(PlayerLoopTiming.Update);
            if (_isDragging || ItemCount == 0) return;

            int nearest = FindNearestIndex(_snapAlignment);
            await JumpToIndexAsync(nearest, _snapDuration, _snapAlignment, useUnscaledTime: true);
        }

        private void EnsureInitialized()
        {
            if (_isInitialized) return;
            _isInitialized = true;

            _scrollRect = GetComponent<ScrollRect>();
            _viewport = _scrollRect.viewport != null ? _scrollRect.viewport : (RectTransform)_scrollRect.transform;
            _content = _scrollRect.content;

            _scrollRect.vertical = _axis == ScrollAxis.Vertical;
            _scrollRect.horizontal = _axis == ScrollAxis.Horizontal;
            _scrollRect.onValueChanged.AddListener(OnScrollValueChanged);

            // Enforce top-left anchor/pivot on content for predictable virtualization math
            _content.anchorMin = new Vector2(0f, 1f);
            _content.anchorMax = new Vector2(0f, 1f);
            _content.pivot = new Vector2(0f, 1f);

            if (_itemPrefab != null && _prewarmCount > 0)
            {
                for (int i = 0; i < _prewarmCount; i++)
                    _pool.Push(CreatePoolItem());
            }
        }

        private void OnScrollValueChanged(Vector2 _) => RefreshVisibleItems(forceRebind: false);

        private void RebuildContentSize()
        {
            int virtualCount = _isInfinite && ItemCount > 0 ? ItemCount * 1000 : ItemCount;
            int totalLines = virtualCount > 0 ? Mathf.CeilToInt((float)virtualCount / _crossAxisCount) : 0;

            if (_axis == ScrollAxis.Vertical)
            {
                float height = _paddingStart.y + _paddingEnd.y + totalLines * _itemSize.y + Mathf.Max(0, totalLines - 1) * _spacing.y;
                _content.sizeDelta = new Vector2(_viewport.rect.width, Mathf.Max(height, _viewport.rect.height));
            }
            else
            {
                float width = _paddingStart.x + _paddingEnd.x + totalLines * _itemSize.x + Mathf.Max(0, totalLines - 1) * _spacing.x;
                _content.sizeDelta = new Vector2(Mathf.Max(width, _viewport.rect.width), _viewport.rect.height);
            }
        }

        private void RefreshVisibleItems(bool forceRebind)
        {
            if (_itemPrefab == null || ItemCount == 0)
            {
                RecycleAllActive();
                return;
            }

            int virtualCount = _isInfinite ? ItemCount * 1000 : ItemCount;
            int totalLines = Mathf.CeilToInt((float)virtualCount / _crossAxisCount);

            float scrollOffset = _axis == ScrollAxis.Vertical
                ? Mathf.Max(0f, _content.anchoredPosition.y - _paddingStart.y)
                : Mathf.Max(0f, -_content.anchoredPosition.x - _paddingStart.x);

            float viewportSpan = _axis == ScrollAxis.Vertical ? _viewport.rect.height : _viewport.rect.width;
            float lineStride = _axis == ScrollAxis.Vertical ? (_itemSize.y + _spacing.y) : (_itemSize.x + _spacing.x);
            if (lineStride <= 0.01f) return;

            int firstLine = Mathf.Max(0, Mathf.FloorToInt(scrollOffset / lineStride) - _bufferLines);
            int lastLine = Mathf.Min(totalLines - 1, Mathf.CeilToInt((scrollOffset + viewportSpan) / lineStride) + _bufferLines);

            int firstIdx = firstLine * _crossAxisCount;
            int endIdx = Mathf.Min(virtualCount - 1, (lastLine + 1) * _crossAxisCount - 1);

            if (!forceRebind && firstIdx == _lastFirstIndex && endIdx == _lastEndIndex)
                return;

            _lastFirstIndex = firstIdx;
            _lastEndIndex = endIdx;

            // 1. Recycle items outside visible window
            _recycleBuffer.Clear();
            foreach (var kv in _activeItems)
            {
                if (kv.Key < firstIdx || kv.Key > endIdx)
                    _recycleBuffer.Add(kv.Key);
            }

            for (int i = 0; i < _recycleBuffer.Count; i++)
            {
                int key = _recycleBuffer[i];
                var item = _activeItems[key];
                _activeItems.Remove(key);
                RecycleItem(item);
            }

            // 2. Spawn / rebind items inside visible window
            for (int vIdx = firstIdx; vIdx <= endIdx; vIdx++)
            {
                int dataIdx = _isInfinite ? ((vIdx % ItemCount) + ItemCount) % ItemCount : vIdx;

                if (_activeItems.TryGetValue(vIdx, out var existing))
                {
                    if (forceRebind)
                    {
                        PositionItem((RectTransform)existing.transform, vIdx);
                        existing.Bind(dataIdx, _data[dataIdx]);
                    }
                    continue;
                }

                var item = RentItem();
                PositionItem((RectTransform)item.transform, vIdx);
                item.Bind(dataIdx, _data[dataIdx]);
                _activeItems[vIdx] = item;
            }
        }

        private void PositionItem(RectTransform rect, int virtualIndex)
        {
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(0f, 1f);
            rect.pivot = new Vector2(0f, 1f);
            rect.sizeDelta = _itemSize;

            int line = virtualIndex / _crossAxisCount;
            int cross = virtualIndex % _crossAxisCount;

            if (_axis == ScrollAxis.Vertical)
            {
                float x = _paddingStart.x + cross * (_itemSize.x + _spacing.x);
                float y = -(_paddingStart.y + line * (_itemSize.y + _spacing.y));
                rect.anchoredPosition = new Vector2(x, y);
            }
            else
            {
                float x = _paddingStart.x + line * (_itemSize.x + _spacing.x);
                float y = -(_paddingStart.y + cross * (_itemSize.y + _spacing.y));
                rect.anchoredPosition = new Vector2(x, y);
            }
        }

        private Vector2 GetPositionForVirtualIndex(int virtualIndex)
        {
            int line = virtualIndex / _crossAxisCount;
            if (_axis == ScrollAxis.Vertical)
                return new Vector2(_content.anchoredPosition.x, _paddingStart.y + line * (_itemSize.y + _spacing.y));
            return new Vector2(-(_paddingStart.x + line * (_itemSize.x + _spacing.x)), _content.anchoredPosition.y);
        }

        private Vector2 ComputeAlignedPosition(int index, ScrollAlignment alignment)
        {
            int line = index / _crossAxisCount;
            if (_axis == ScrollAxis.Vertical)
            {
                float itemTop = _paddingStart.y + line * (_itemSize.y + _spacing.y);
                float offset = alignment switch
                {
                    ScrollAlignment.Center => itemTop - (_viewport.rect.height - _itemSize.y) * 0.5f,
                    ScrollAlignment.End => itemTop - (_viewport.rect.height - _itemSize.y),
                    _ => itemTop
                };
                return new Vector2(_content.anchoredPosition.x, offset);
            }
            else
            {
                float itemLeft = _paddingStart.x + line * (_itemSize.x + _spacing.x);
                float offset = alignment switch
                {
                    ScrollAlignment.Center => itemLeft - (_viewport.rect.width - _itemSize.x) * 0.5f,
                    ScrollAlignment.End => itemLeft - (_viewport.rect.width - _itemSize.x),
                    _ => itemLeft
                };
                return new Vector2(-offset, _content.anchoredPosition.y);
            }
        }

        private Vector2 ClampContentPosition(Vector2 pos)
        {
            if (_axis == ScrollAxis.Vertical)
            {
                float maxScroll = Mathf.Max(0f, _content.sizeDelta.y - _viewport.rect.height);
                pos.y = Mathf.Clamp(pos.y, 0f, maxScroll);
            }
            else
            {
                float maxScroll = Mathf.Max(0f, _content.sizeDelta.x - _viewport.rect.width);
                pos.x = Mathf.Clamp(pos.x, -maxScroll, 0f);
            }
            return pos;
        }

        private int FindNearestIndex(ScrollAlignment alignment)
        {
            float stride = _axis == ScrollAxis.Vertical ? (_itemSize.y + _spacing.y) : (_itemSize.x + _spacing.x);
            if (stride <= 0.01f) return 0;

            float viewportSpan = _axis == ScrollAxis.Vertical ? _viewport.rect.height : _viewport.rect.width;
            float itemSpan = _axis == ScrollAxis.Vertical ? _itemSize.y : _itemSize.x;
            float alignOffset = alignment switch
            {
                ScrollAlignment.Center => (viewportSpan - itemSpan) * 0.5f,
                ScrollAlignment.End => viewportSpan - itemSpan,
                _ => 0f
            };

            float current = _axis == ScrollAxis.Vertical
                ? _content.anchoredPosition.y + alignOffset - _paddingStart.y
                : -_content.anchoredPosition.x + alignOffset - _paddingStart.x;

            int nearestLine = Mathf.Max(0, Mathf.RoundToInt(current / stride));
            int virtualCount = _isInfinite ? ItemCount * 1000 : ItemCount;
            return Mathf.Clamp(nearestLine * _crossAxisCount, 0, virtualCount - 1);
        }

        private TItemView RentItem()
        {
            var item = _pool.Count > 0 ? _pool.Pop() : CreatePoolItem();
            item.gameObject.SetActive(true);
            return item;
        }

        private TItemView CreatePoolItem()
        {
            var item = Instantiate(_itemPrefab, _content);
            item.gameObject.SetActive(false);
            return item;
        }

        private void RecycleItem(TItemView item)
        {
            if (item == null) return;
            item.OnRecycled();
            item.gameObject.SetActive(false);
            _pool.Push(item);
        }

        private void RecycleAllActive()
        {
            foreach (var item in _activeItems.Values)
                RecycleItem(item);
            _activeItems.Clear();
        }

        private void CancelScrollAnimation()
        {
            if (_scrollAnimCts != null)
            {
                _scrollAnimCts.Cancel();
                _scrollAnimCts.Dispose();
                _scrollAnimCts = null;
            }
        }
    }
}
