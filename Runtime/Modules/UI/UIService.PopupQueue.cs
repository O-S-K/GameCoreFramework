using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;
using UnityEngine.UI;

namespace GameCore.UI
{
    public sealed partial class UIService
    {
        private void RefreshPopupBackdrop()
        {
            if (!_layerStacks.TryGetValue(UILayer.Popup, out var popups) || !_layerRoots.TryGetValue(UILayer.Popup, out var popupRoot) || popupRoot == null)
                return;

            ViewInstanceRecord topBackdropRecord = null;
            for (int i = popups.Count - 1; i >= 0; i--)
            {
                var rec = popups[i];
                if (rec?.View != null && rec.ViewComponent != null && rec.View.UseBackdrop && (rec.View.IsVisible || rec.IsOpening))
                {
                    topBackdropRecord = rec;
                    break;
                }
            }

            if (topBackdropRecord == null)
            {
                if (_popupBackdrop != null && _popupBackdrop.activeSelf)
                    _popupBackdrop.SetActive(false);
                return;
            }

            EnsurePopupBackdrop(popupRoot);
            _popupBackdropImage.color = topBackdropRecord.View.BackdropColor;
            _popupBackdrop.SetActive(true);

            // Place backdrop right behind the topmost popup requesting a backdrop
            int targetIndex = topBackdropRecord.ViewComponent.transform.GetSiblingIndex();
            int currentIndex = _popupBackdrop.transform.GetSiblingIndex();
            if (currentIndex < targetIndex)
                _popupBackdrop.transform.SetSiblingIndex(Mathf.Max(0, targetIndex - 1));
            else
                _popupBackdrop.transform.SetSiblingIndex(targetIndex);
        }

        private void EnsurePopupBackdrop(RectTransform popupRoot)
        {
            if (_popupBackdrop != null) return;

            _popupBackdrop = new GameObject("[PopupBackdrop]");
            _popupBackdrop.transform.SetParent(popupRoot, false);
            _popupBackdropImage = _popupBackdrop.AddComponent<Image>();
            _popupBackdropImage.color = new Color(0f, 0f, 0f, 0.62f);
            _popupBackdropImage.raycastTarget = true;

            var rt = _popupBackdrop.GetComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;

            var btn = _popupBackdrop.AddComponent<Button>();
            btn.transition = Selectable.Transition.None;
            btn.navigation = new Navigation { mode = Navigation.Mode.None };
            btn.onClick.AddListener(HandleBackdropClicked);
        }

        private void HandleBackdropClicked()
        {
            PruneStalePopupRecords();
            var popups = _layerStacks[UILayer.Popup];
            if (popups.Count == 0) return;

            var top = popups[popups.Count - 1];
            if (top?.View != null && !top.IsHiding && top.View.CloseOnBackdropClick)
                GoBackAsync().Forget();
        }

        private void PruneStalePopupRecords()
        {
            if (!_layerStacks.TryGetValue(UILayer.Popup, out var popups) || popups.Count == 0)
                return;

            for (int i = popups.Count - 1; i >= 0; i--)
            {
                var rec = popups[i];
                bool alive = rec != null && rec.View != null && rec.ViewComponent != null;
                if (!alive || (!rec.IsOpening && !rec.IsHiding && !rec.View.IsVisible))
                    popups.RemoveAt(i);
            }
        }

        private bool IsPopupLayerBusy()
        {
            PruneStalePopupRecords();
            if (_layerStacks[UILayer.Popup].Count > 0)
                return true;

            foreach (var rec in _cachedViews.Values)
            {
                if (rec.View != null && rec.View.Layer == UILayer.Popup && (rec.IsOpening || rec.IsHiding))
                    return true;
            }
            return false;
        }

        private void TryPumpPopupQueue()
        {
            if (!_isProcessingQueue && _popupQueue.Count > 0 && !IsPopupLayerBusy())
                ProcessQueueAsync(CancellationToken.None).Forget();
        }

        private async UniTaskVoid ProcessQueueAsync(CancellationToken ct)
        {
            if (_isProcessingQueue || _popupQueue.Count == 0) return;
            _isProcessingQueue = true;
            try
            {
                var next = _popupQueue[0];
                _popupQueue.RemoveAt(0);
                await next.ExecuteOpen(ct);
            }
            catch (Exception ex)
            {
                _log?.Error($"Popup queue error: {ex}", "UI");
            }
            finally
            {
                _isProcessingQueue = false;
                // Re-pump immediately if the opened popup closed during ShowAsync, failed to load, or was cancelled.
                TryPumpPopupQueue();
            }
        }
    }
}
