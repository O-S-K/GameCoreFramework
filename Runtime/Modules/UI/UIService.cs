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
    /// <summary>
    /// Production-grade Multi-Canvas UI Service:
    /// - 6 isolated Canvas layers (strict 0/1 Adaptive CanvasScaler + iPad 4:3 detection via UIRoot)
    /// - Multi-waiter in-flight deduplication (zero UniTask double-await errors on rapid clicks)
    /// - Auto-wired MVP Presenter binding (BindPresenter) with automatic CancellationToken, SubscriptionBag, and IAssetScope
    /// - Priority Popup Queue (EnqueueAsync, ClearPopupQueue, PendingPopupCount)
    /// - Optional automatic Popup Backdrop with tap-outside-to-close support
    /// - History Stack + GoBackAsync (re-attaches Presenter & LastModel on Screen restore + IBackHandler interception)
    /// - Shorthands (Open/Close/CloseTop), Get/TryGet, PreloadAsync, ViewClosePolicy, and SceneBound auto-close
    /// </summary>
    public sealed partial class UIService : IUIService, IUIFocusService, IInitializable, IUnscaledTickable
    {
        private sealed class ViewInstanceRecord
        {
            public Type ViewType;
            public Component ViewComponent;
            public IUIView View;
            public bool LoadedFromAssets;
            public object LastModel;
            public GameObject LastFocus;
            public IUIPresenter Presenter;
            public IAssetScope ViewAssetScope;
            public CancellationTokenSource ViewCts;
            public int LifecycleVersion;
            public bool IsOpening;
            public bool IsHiding;
            public bool RemoveFromStackOnHideComplete;
            public List<UniTaskCompletionSource> HideWaiters;
        }

        private sealed class QueuedPopupRequest
        {
            public int Priority;
            public long Sequence;
            public Func<CancellationToken, UniTask> ExecuteOpen;
            public Type ViewType;
        }

        private sealed class HistoryEntry
        {
            public Type ViewType;
            public object Model;
            public Func<CancellationToken, UniTask<ViewInstanceRecord>> Load;
        }

        private static readonly UILayer[] s_AllLayers = (UILayer[])Enum.GetValues(typeof(UILayer));

        private readonly IServiceScope _serviceScope;
        private readonly IAssetProvider _assets;
        private readonly IUIViewCatalog _catalog;
        private readonly UIRootConfig _rootConfig;
        private readonly IUITransition _defaultTransition;
        private readonly IEventBus _eventBus;
        private readonly ILogService _log;
        private readonly UIRoot _providedSceneRoot;

        private readonly Dictionary<UILayer, RectTransform> _layerRoots = new(6);
        private readonly Dictionary<UILayer, List<ViewInstanceRecord>> _layerStacks = new(6);
        private readonly Dictionary<Type, ViewInstanceRecord> _cachedViews = new(16);
        private readonly Dictionary<Type, List<UniTaskCompletionSource<ViewInstanceRecord>>> _inFlightWaiters = new(8);
        private readonly Dictionary<Type, Func<IServiceScope, IUIPresenter>> _presenterFactories = new(16);
        private readonly List<HistoryEntry> _screenHistory = new(16);
        private readonly List<QueuedPopupRequest> _popupQueue = new(8);

        private UIRoot _activeRoot;
        private GameObject _rootObject;
        private GameObject _inputBlocker;
        private GameObject _popupBackdrop;
        private Image _popupBackdropImage;
        private bool _ownsRootObject;
        private IDisposable _sceneUnloadSub;
        private int _inputBlockCount;
        private long _queueSeq;
        private bool _isProcessingQueue;

        public UIRoot ActiveRoot => _activeRoot;
        public int PendingPopupCount => _popupQueue.Count;

        public IReadOnlyDictionary<Type, bool> GetOpenViewsSnapshot()
        {
            var dict = new Dictionary<Type, bool>(_cachedViews.Count);
            foreach (var kv in _cachedViews)
                dict[kv.Key] = kv.Value.View != null && kv.Value.View.IsVisible;
            return dict;
        }

        public UIService(
            IServiceScope serviceScope,
            IAssetProvider assets,
            IUIViewCatalog catalog = null,
            UIRootConfig? rootConfig = null,
            IUITransition defaultTransition = null,
            IEventBus eventBus = null,
            ILogService log = null,
            UIRoot sceneRoot = null)
        {
            _serviceScope = serviceScope ?? throw new ArgumentNullException(nameof(serviceScope));
            _assets = assets ?? throw new ArgumentNullException(nameof(assets));
            _catalog = catalog ?? new DictionaryUIViewCatalog();
            _rootConfig = rootConfig ?? UIRootConfig.PortraitOverlay;
            _defaultTransition = defaultTransition ?? new CanvasGroupFadeTransition(0.15f);
            _eventBus = eventBus;
            _log = log;
            _providedSceneRoot = sceneRoot;
        }

        public void Initialize()
        {
            BuildMultiCanvasRoot();
            if (_eventBus != null)
            {
                _sceneUnloadSub = _eventBus.Subscribe<SceneUnloadingEvent>(_ => CloseSceneBoundViewsAsync().Forget());
            }
        }

        public void BindPresenter<TView, TPresenter>()
            where TView : Component, IUIView
            where TPresenter : class, IUIPresenter
        {
            _presenterFactories[typeof(TView)] = scope => scope.Create<TPresenter>();
        }

        public void RegisterPresenterFactory<TView>(Func<IServiceScope, IUIPresenter> factory)
            where TView : Component, IUIView
        {
            if (factory == null) throw new ArgumentNullException(nameof(factory));
            _presenterFactories[typeof(TView)] = factory;
        }

        // ===========================
        // FIRE-AND-FORGET SHORTHANDS
        // ===========================
        public void Open<TView>(object model = null, UIOpenOptions? options = null)
            where TView : Component, IUIView
        {
            OpenAsync<TView>(model, options).Forget();
        }

        public void Close<TView>() where TView : Component, IUIView
        {
            CloseAsync<TView>().Forget();
        }

        public void CloseTop(UILayer layer = UILayer.Popup)
        {
            CloseTopAsync(layer).Forget();
        }

        public async UniTask PreloadAsync<TView>(CancellationToken ct = default)
            where TView : Component, IUIView
        {
            await GetOrLoadViewAsync<TView>(ct);
        }

        // ===========================
        // OPEN, QUEUE & NAVIGATION
        // ===========================
        public async UniTask<TView> OpenAsync<TView>(
            object model = null,
            UIOpenOptions? options = null,
            CancellationToken ct = default)
            where TView : Component, IUIView
        {
            var opt = options ?? UIOpenOptions.Default;
            var record = await GetOrLoadViewAsync<TView>(ct);
            if (record == null) return null;

            if (opt.BlockInputDuringTransition) PushInputBlock();
            try
            {
                var layer = record.View.Layer;
                var stack = _layerStacks[layer];

                if (opt.HidePreviousOnSameLayer && stack.Count > 0)
                {
                    var prev = stack[stack.Count - 1];
                    if (prev != record)
                        await HideRecordInternalAsync(prev, removeFromStack: layer == UILayer.Popup, ct);
                }

                // Track Screen navigation history
                if (layer == UILayer.Screen && opt.PushToHistory)
                {
                    if (_screenHistory.Count == 0 || _screenHistory[_screenHistory.Count - 1].ViewType != typeof(TView))
                        _screenHistory.Add(new HistoryEntry { ViewType = typeof(TView), Load = GetOrLoadViewAsync<TView> });
                    _screenHistory[_screenHistory.Count - 1].Model = model;
                }

                await AttachAndShowRecordAsync(record, model, ct);
                return (TView)record.ViewComponent;
            }
            finally
            {
                if (opt.BlockInputDuringTransition) PopInputBlock();
            }
        }

        public UniTask EnqueueAsync<TView>(
            object model = null,
            int priority = 0,
            UIOpenOptions? options = null,
            CancellationToken ct = default)
            where TView : Component, IUIView
        {
            var req = new QueuedPopupRequest
            {
                Priority = priority,
                Sequence = ++_queueSeq,
                ViewType = typeof(TView),
                ExecuteOpen = token => OpenAsync<TView>(model, options, token).AsUniTask()
            };

            _popupQueue.Add(req);
            _popupQueue.Sort((a, b) =>
            {
                int cmp = b.Priority.CompareTo(a.Priority); // Higher priority first
                return cmp != 0 ? cmp : a.Sequence.CompareTo(b.Sequence);
            });

            if (!_isProcessingQueue && !IsPopupLayerBusy())
                ProcessQueueAsync(ct).Forget();

            return UniTask.CompletedTask;
        }

        public void ClearPopupQueue() => _popupQueue.Clear();

        public async UniTask CloseAsync<TView>(CancellationToken ct = default)
            where TView : Component, IUIView
        {
            if (!_cachedViews.TryGetValue(typeof(TView), out var record)) return;
            await HideRecordInternalAsync(record, removeFromStack: true, ct);
            RefreshPopupBackdrop();
            TryPumpPopupQueue();
        }

        public async UniTask CloseTopAsync(UILayer layer = UILayer.Popup, CancellationToken ct = default)
        {
            if (layer == UILayer.Popup) PruneStalePopupRecords();
            var stack = _layerStacks[layer];
            if (stack.Count == 0) return;

            var top = stack[stack.Count - 1];
            await HideRecordInternalAsync(top, removeFromStack: true, ct);
            RefreshPopupBackdrop();
            TryPumpPopupQueue();
        }

        public async UniTask CloseAllAsync(UILayer? layer = null, CancellationToken ct = default)
        {
            if (layer.HasValue)
            {
                if (layer.Value == UILayer.Popup)
                    _popupQueue.Clear();
                await CloseLayerAsync(layer.Value, ct);
                RefreshPopupBackdrop();
                return;
            }

            _popupQueue.Clear();
            for (int i = 0; i < s_AllLayers.Length; i++)
                await CloseLayerAsync(s_AllLayers[i], ct);
            RefreshPopupBackdrop();
        }

        public async UniTask<bool> GoBackAsync(CancellationToken ct = default)
        {
            // 1. Check Popup stack first
            PruneStalePopupRecords();
            var popups = _layerStacks[UILayer.Popup];
            if (popups.Count > 0)
            {
                var top = popups[popups.Count - 1];
                if (top.View is IBackHandler handler && handler.HandleBack())
                    return true;

                await HideRecordInternalAsync(top, removeFromStack: true, ct);
                RefreshPopupBackdrop();
                TryPumpPopupQueue();
                return true;
            }

            // 2. Check Screen stack & history (properly re-attaching Presenter & LastModel!)
            var screens = _layerStacks[UILayer.Screen];
            if (screens.Count > 0)
            {
                var topScreen = screens[screens.Count - 1];
                if (topScreen.View is IBackHandler handler && handler.HandleBack())
                    return true;

                if (_screenHistory.Count > 1)
                {
                    var current = _screenHistory[_screenHistory.Count - 1];
                    _screenHistory.RemoveAt(_screenHistory.Count - 1);
                    var previous = _screenHistory[_screenHistory.Count - 1];

                    // A DestroyAndRelease screen is gone by now: load it again before closing the one the player is looking at.
                    object model = previous.Model;
                    if (_cachedViews.TryGetValue(previous.ViewType, out var prevRecord) && prevRecord.ViewComponent != null)
                    {
                        model = prevRecord.LastModel ?? previous.Model; // loaded but not shown yet: it has no LastModel
                    }
                    else
                    {
                        prevRecord = null;
                        try
                        {
                            prevRecord = await previous.Load(ct);
                        }
                        finally
                        {
                            // Failed (already logged) or cancelled: the player stays on the current screen, so its history entry stays too.
                            if (prevRecord == null)
                                _screenHistory.Insert(_screenHistory.IndexOf(previous) + 1, current);
                        }
                        if (prevRecord == null) return true;
                    }

                    await HideRecordInternalAsync(topScreen, removeFromStack: true, ct);
                    await AttachAndShowRecordAsync(prevRecord, model, ct);
                    return true;
                }
            }

            return false;
        }

        public TView Get<TView>() where TView : Component, IUIView
        {
            return TryGet<TView>(out var view) ? view : null;
        }

        public bool TryGet<TView>(out TView view) where TView : Component, IUIView
        {
            if (_cachedViews.TryGetValue(typeof(TView), out var rec) && rec.ViewComponent is TView typed && typed != null)
            {
                view = typed;
                return true;
            }
            view = null;
            return false;
        }

        public bool IsOpen<TView>() where TView : Component, IUIView
        {
            return _cachedViews.TryGetValue(typeof(TView), out var rec) && rec.View != null && rec.View.IsVisible;
        }

        public void SetInputBlocked(bool blocked)
        {
            _inputBlockCount = blocked ? Math.Max(1, _inputBlockCount + 1) : Math.Max(0, _inputBlockCount - 1);
            if (_inputBlocker != null)
                _inputBlocker.SetActive(_inputBlockCount > 0);
        }

        public void Dispose()
        {
            _sceneUnloadSub?.Dispose();
            _sceneUnloadSub = null;
            FocusMode = UIFocusMode.Off;
            _popupQueue.Clear();

            foreach (var waiters in _inFlightWaiters.Values)
            {
                for (int i = 0; i < waiters.Count; i++)
                    waiters[i].TrySetResult(null);
            }
            _inFlightWaiters.Clear();

            foreach (var rec in _cachedViews.Values)
            {
                rec.LifecycleVersion++;
                rec.IsOpening = false;
                rec.IsHiding = false;
                CompleteHideWaiters(rec);
                CleanupViewLifecycle(rec);
                rec.Presenter?.Dispose();
                if (rec.ViewComponent != null)
                {
                    if (rec.LoadedFromAssets) _assets.ReleaseInstance(rec.ViewComponent.gameObject);
                    else DestroyUnityObject(rec.ViewComponent.gameObject);
                }
            }
            _cachedViews.Clear();
            _screenHistory.Clear();

            foreach (var stack in _layerStacks.Values)
                stack.Clear();

            if (_popupBackdrop != null)
            {
                DestroyUnityObject(_popupBackdrop);
                _popupBackdrop = null;
                _popupBackdropImage = null;
            }

            if (_ownsRootObject && _rootObject != null)
            {
                _rootObject.SetActive(false); // Destroy waits for the end of the frame; a service started before that must not adopt it
                DestroyUnityObject(_rootObject);
            }
            _rootObject = null;
            _activeRoot = null;
        }

        private static void DestroyUnityObject(UnityEngine.Object obj)
        {
            if (obj == null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(obj);
            else UnityEngine.Object.DestroyImmediate(obj);
        }

        // ===========================
        // INTERNAL LIFECYCLE & BACKDROP
        // ===========================
        private async UniTask AttachAndShowRecordAsync(ViewInstanceRecord record, object model, CancellationToken ct)
        {
            var layer = record.View.Layer;
            var stack = _layerStacks[layer];
            int version = ++record.LifecycleVersion;
            record.IsOpening = true;
            record.IsHiding = false;
            record.RemoveFromStackOnHideComplete = false;
            CompleteHideWaiters(record);

            CancellationTokenSource linkedShowCts = null;
            try
            {
                record.LastModel = model;
                ResetViewLifecycle(record);

                if (_presenterFactories.TryGetValue(record.ViewType, out var factory))
                {
                    record.Presenter ??= factory(_serviceScope);
                    _serviceScope.TryResolve<IAssetScope>(out var viewAssetScope);
                    record.ViewAssetScope = viewAssetScope;
                    await record.Presenter.AttachAndOpenAsync(record.View, model, record.ViewAssetScope, record.ViewCts.Token);
                    if (record.LifecycleVersion != version) return;
                }

                stack.Remove(record);
                stack.Add(record);
                record.ViewComponent.transform.SetAsLastSibling();

                if (layer == UILayer.Popup)
                    RefreshPopupBackdrop();

                var showToken = record.ViewCts != null ? record.ViewCts.Token : ct;
                if (ct.CanBeCanceled && record.ViewCts != null)
                {
                    linkedShowCts = CancellationTokenSource.CreateLinkedTokenSource(ct, record.ViewCts.Token);
                    showToken = linkedShowCts.Token;
                }

                await record.View.ShowAsync(model, showToken);
            }
            catch (OperationCanceledException) when (record.LifecycleVersion != version)
            {
                // Superseded by a CloseAsync or newer OpenAsync while opening.
            }
            finally
            {
                linkedShowCts?.Dispose();
                if (record.LifecycleVersion == version)
                    record.IsOpening = false;
            }
        }

        private async UniTask HideRecordInternalAsync(ViewInstanceRecord record, bool removeFromStack, CancellationToken ct)
        {
            if (record == null || record.View == null) return;

            // Deduplicate concurrent closes on the same view: await the in-flight HideAsync instead of restarting it.
            if (record.IsHiding)
            {
                if (removeFromStack) record.RemoveFromStackOnHideComplete = true;
                var waiter = new UniTaskCompletionSource();
                record.HideWaiters ??= new List<UniTaskCompletionSource>(2);
                record.HideWaiters.Add(waiter);
                await waiter.Task.AttachExternalCancellation(ct);
                return;
            }

            var stack = _layerStacks[record.View.Layer];
            int version = ++record.LifecycleVersion;
            record.IsHiding = true;
            record.IsOpening = false;
            record.RemoveFromStackOnHideComplete = removeFromStack;
            if (removeFromStack) record.LastFocus = null; // reopened views start on their default focus

            // Cancel any in-flight ShowAsync / Presenter async tasks immediately while keeping record on stack
            // until HideAsync finishes, so PopupQueue never overlaps a new ShowAsync with an active HideAsync!
            if (record.ViewCts != null)
            {
                record.ViewCts.Cancel();
                record.ViewCts.Dispose();
                record.ViewCts = null;
            }

            try
            {
                if (record.View.IsVisible)
                    await record.View.HideAsync(ct);

                // If a newer OpenAsync superseded this HideAsync mid-animation, never clobber its Presenter/stack/GO!
                if (record.LifecycleVersion != version)
                    return;

                if (record.RemoveFromStackOnHideComplete)
                    stack.Remove(record);

                CleanupViewLifecycle(record);

                if (record.View.ClosePolicy == ViewClosePolicy.DestroyAndRelease)
                {
                    _cachedViews.Remove(record.ViewType);
                    stack.Remove(record);
                    record.Presenter?.Dispose();
                    record.Presenter = null;

                    if (record.ViewComponent != null)
                    {
                        if (record.LoadedFromAssets) _assets.ReleaseInstance(record.ViewComponent.gameObject);
                        else DestroyUnityObject(record.ViewComponent.gameObject);
                    }
                }
            }
            catch (OperationCanceledException) when (record.LifecycleVersion != version)
            {
                // Superseded by a newer OpenAsync while hiding.
            }
            finally
            {
                if (record.LifecycleVersion == version)
                {
                    if (record.RemoveFromStackOnHideComplete)
                        stack.Remove(record);
                    record.IsHiding = false;
                    record.RemoveFromStackOnHideComplete = false;
                }
                CompleteHideWaiters(record);
            }
        }

        private static void CompleteHideWaiters(ViewInstanceRecord record)
        {
            if (record.HideWaiters == null || record.HideWaiters.Count == 0) return;
            var waiters = record.HideWaiters;
            record.HideWaiters = null;
            for (int i = 0; i < waiters.Count; i++)
                waiters[i].TrySetResult();
        }

        private async UniTask CloseLayerAsync(UILayer layer, CancellationToken ct)
        {
            var stack = _layerStacks[layer];
            if (stack.Count == 0) return;
            var snapshot = new List<ViewInstanceRecord>(stack);
            for (int i = snapshot.Count - 1; i >= 0; i--)
                await HideRecordInternalAsync(snapshot[i], removeFromStack: true, ct);
            stack.Clear();
        }

        private async UniTaskVoid CloseSceneBoundViewsAsync()
        {
            var toClose = new List<ViewInstanceRecord>();
            foreach (var rec in _cachedViews.Values)
            {
                if (rec.View != null && rec.View.IsSceneBound && rec.View.IsVisible)
                    toClose.Add(rec);
            }

            for (int i = 0; i < toClose.Count; i++)
                await HideRecordInternalAsync(toClose[i], removeFromStack: true, CancellationToken.None);

            RefreshPopupBackdrop();
            TryPumpPopupQueue();
        }

        private void PushInputBlock() => SetInputBlocked(true);
        private void PopInputBlock() => SetInputBlocked(false);
    }
}
