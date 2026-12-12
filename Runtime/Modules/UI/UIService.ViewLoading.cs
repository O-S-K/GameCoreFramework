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
        private async UniTask<ViewInstanceRecord> GetOrLoadViewAsync<TView>(CancellationToken ct)
            where TView : Component, IUIView
        {
            var type = typeof(TView);
            if (_cachedViews.TryGetValue(type, out var cached) && cached.ViewComponent != null)
                return cached;

            // Multi-waiter single-flight deduplication: N concurrent clicks share 1 load without UniTask double-await error
            var waiter = new UniTaskCompletionSource<ViewInstanceRecord>();
            bool startLoad = false;
            if (!_inFlightWaiters.TryGetValue(type, out var waiters))
            {
                waiters = new List<UniTaskCompletionSource<ViewInstanceRecord>>(2);
                _inFlightWaiters[type] = waiters;
                startLoad = true;
            }
            waiters.Add(waiter);

            if (startLoad)
                LoadViewAndNotifyAsync<TView>(type, waiters).Forget();

            return await waiter.Task.AttachExternalCancellation(ct);
        }

        private async UniTaskVoid LoadViewAndNotifyAsync<TView>(
            Type type, List<UniTaskCompletionSource<ViewInstanceRecord>> waiters)
            where TView : Component, IUIView
        {
            ViewInstanceRecord result = null;
            try
            {
                result = await LoadViewInternalAsync<TView>(type, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _log?.Error($"Error loading UI view '{type.Name}': {ex}", "UI");
            }
            finally
            {
                _inFlightWaiters.Remove(type);
                for (int i = 0; i < waiters.Count; i++)
                    waiters[i].TrySetResult(result);
                waiters.Clear();
            }
        }

        private async UniTask<ViewInstanceRecord> LoadViewInternalAsync<TView>(Type type, CancellationToken ct)
            where TView : Component, IUIView
        {
            GameObject instance = null;
            bool loadedFromAssets = false;

            if (_catalog.TryResolveEntry(type, out var entry) && entry.Prefab != null)
            {
                instance = UnityEngine.Object.Instantiate(entry.Prefab, _rootObject.transform);
            }
            else
            {
                string key = _catalog.GetKey(type);
                instance = await _assets.InstantiateAsync(key, _rootObject.transform, ct);
                loadedFromAssets = true;
            }

            if (instance == null)
            {
                _log?.Error($"Failed to instantiate view '{type.Name}'.", "UI");
                return null;
            }

            var view = instance.GetComponent<TView>();
            if (view == null)
            {
                if (loadedFromAssets) _assets.ReleaseInstance(instance);
                else UnityEngine.Object.Destroy(instance);
                _log?.Error($"View prefab for '{type.Name}' is missing component '{type.Name}'.", "UI");
                return null;
            }

            if (view is UIViewBase viewBase)
            {
                viewBase.SetDefaultTransition(_defaultTransition);
                viewBase.SetRenderedVisible(false);
            }
            else
            {
                instance.SetActive(false);
            }

            instance.transform.SetParent(_layerRoots[view.Layer], false);

            var record = new ViewInstanceRecord
            {
                ViewType = type,
                ViewComponent = view,
                View = view,
                LoadedFromAssets = loadedFromAssets
            };
            _cachedViews[type] = record;
            return record;
        }

        private static void ResetViewLifecycle(ViewInstanceRecord record)
        {
            CleanupViewLifecycle(record);
            record.ViewCts = new CancellationTokenSource();
        }

        private static void CleanupViewLifecycle(ViewInstanceRecord record)
        {
            if (record.ViewCts != null)
            {
                record.ViewCts.Cancel();
                record.ViewCts.Dispose();
                record.ViewCts = null;
            }

            record.Presenter?.DetachAndClose();

            if (record.ViewAssetScope != null)
            {
                record.ViewAssetScope.Dispose();
                record.ViewAssetScope = null;
            }
        }

        private void BuildMultiCanvasRoot()
        {
            _activeRoot = _providedSceneRoot;
            if (_activeRoot == null)
                _activeRoot = UnityEngine.Object.FindFirstObjectByType<UIRoot>();

            if (_activeRoot != null)
            {
                _ownsRootObject = false;
                _rootObject = _activeRoot.gameObject;
                _activeRoot.EnsureAllLayersBuilt();
                _activeRoot.ApplyAdaptiveScaler(force: true);
            }
            else
            {
                _ownsRootObject = true;
                _rootObject = new GameObject("[GameCore.UIRoot]");
                _activeRoot = _rootObject.AddComponent<UIRoot>();
                _activeRoot.Configure(_rootConfig, dontDestroyOnLoad: true);
            }

            for (int i = 0; i < s_AllLayers.Length; i++)
            {
                var layer = s_AllLayers[i];
                _layerRoots[layer] = _activeRoot.GetLayerRoot(layer);
                _layerStacks[layer] = new List<ViewInstanceRecord>(8);
            }

            _inputBlocker = _activeRoot.InputBlocker;
            if (_inputBlocker != null)
                _inputBlocker.SetActive(false);

            // Adopt any UIViewBase instances pre-placed inside the Scene UIRoot (visible & editable in EditMode!)
            var prePlacedViews = _rootObject.GetComponentsInChildren<UIViewBase>(includeInactive: true);
            for (int i = 0; i < prePlacedViews.Length; i++)
            {
                var view = prePlacedViews[i];
                if (view == null) continue;
                var type = view.GetType();
                if (_cachedViews.ContainsKey(type)) continue;

                view.SetDefaultTransition(_defaultTransition);
                view.SetRenderedVisible(false);
                _cachedViews[type] = new ViewInstanceRecord
                {
                    ViewType = type,
                    ViewComponent = view,
                    View = view,
                    LoadedFromAssets = false
                };
            }
        }
    }
}
