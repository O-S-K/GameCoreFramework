using System;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using UnityEngine;
using UnityEngine.UI;

namespace GameCore.UI
{
    public sealed class InstantUITransition : IUITransition
    {
        public UniTask PlayShowAsync(GameObject viewObject, CancellationToken ct) => UniTask.CompletedTask;
        public UniTask PlayHideAsync(GameObject viewObject, CancellationToken ct) => UniTask.CompletedTask;
    }

    public sealed class CanvasGroupFadeTransition : IUITransition
    {
        private readonly float _duration;

        public CanvasGroupFadeTransition(float duration = 0.2f) => _duration = Mathf.Max(0.01f, duration);

        public UniTask PlayShowAsync(GameObject viewObject, CancellationToken ct) => FadeAsync(viewObject, 0f, 1f, enableInteractionAtEnd: true, ct);
        public UniTask PlayHideAsync(GameObject viewObject, CancellationToken ct) => FadeAsync(viewObject, 1f, 0f, enableInteractionAtEnd: false, ct);

        private async UniTask FadeAsync(GameObject go, float from, float to, bool enableInteractionAtEnd, CancellationToken ct)
        {
            if (go == null) return;
            var group = go.GetComponent<CanvasGroup>();
            if (group == null) group = go.AddComponent<CanvasGroup>();

            // Block stray clicks during fade-out (and while fading in) so closing popups can never be double-clicked
            group.interactable = false;
            group.blocksRaycasts = false;

            float elapsed = 0f;
            group.alpha = from;
            while (elapsed < _duration)
            {
                ct.ThrowIfCancellationRequested();
                if (go == null || group == null) return;
                elapsed += Time.unscaledDeltaTime;
                group.alpha = Mathf.Lerp(from, to, Mathf.Clamp01(elapsed / _duration));
                await UniTask.Yield(PlayerLoopTiming.Update, ct);
            }
            if (ct.IsCancellationRequested || go == null || group == null) return;
            group.alpha = to;
            group.interactable = enableInteractionAtEnd;
            group.blocksRaycasts = enableInteractionAtEnd;
        }
    }

    /// <summary>
    /// Dumb View base class. Supports HideAndCache, CanvasToggle (zero LayoutRebuild on reopen), and DestroyAndRelease.
    /// </summary>
    public abstract class UIViewBase : MonoBehaviour, IUIView, IUIFocusTarget
    {
        [SerializeField] private UILayer _layer = UILayer.Popup;
        [SerializeField] private ViewClosePolicy _closePolicy = ViewClosePolicy.HideAndCache;
        [SerializeField] private bool _isSceneBound = false;

        [Header("Optional Popup Backdrop")]
        [SerializeField] private bool _useBackdrop = false;
        [SerializeField] private bool _closeOnBackdropClick = false;
        [SerializeField] private Color _backdropColor = new Color(0f, 0f, 0f, 0.62f);

        [Header("Keyboard / Gamepad")]
        [Tooltip("Selected first when the view opens. Empty: the first usable button, toggle, slider...")]
        [SerializeField] private Selectable _defaultFocus;

        private IUITransition _defaultTransition;
        private Canvas _selfCanvas;
        private GraphicRaycaster _selfRaycaster;
        private int _transitionVersion;
        private CancellationTokenSource _transitionCts;

        public UILayer Layer => _layer;
        public ViewClosePolicy ClosePolicy => _closePolicy;
        public bool IsSceneBound => _isSceneBound;
        public bool IsVisible { get; private set; }
        public virtual bool UseBackdrop => _useBackdrop;
        public virtual bool CloseOnBackdropClick => _closeOnBackdropClick;
        public virtual Color BackdropColor => _backdropColor;
        public virtual IUITransition CustomTransition => null;
        public virtual GameObject DefaultFocus => _defaultFocus != null ? _defaultFocus.gameObject : null;

        internal void SetDefaultTransition(IUITransition transition) => _defaultTransition = transition;

        protected virtual void OnDestroy()
        {
            CancelActiveTransition();
        }

        private void BeginTransition(CancellationToken externalCt, out int version, out CancellationToken token)
        {
            // Increment version BEFORE cancelling previous CTS so synchronous cancellation continuations
            // immediately observe version != _transitionVersion!
            version = ++_transitionVersion;
            CancelActiveTransition();
            _transitionCts = externalCt.CanBeCanceled
                ? CancellationTokenSource.CreateLinkedTokenSource(externalCt)
                : new CancellationTokenSource();
            token = _transitionCts.Token;
        }

        private void CancelActiveTransition()
        {
            if (_transitionCts != null)
            {
                _transitionCts.Cancel();
                _transitionCts.Dispose();
                _transitionCts = null;
            }
        }

        public async UniTask ShowAsync(object model, CancellationToken ct)
        {
            BeginTransition(ct, out int version, out var token);
            SetRenderedVisible(true);
            IsVisible = true;
            try
            {
                await OnWillShowAsync(model, token);
                if (version != _transitionVersion || token.IsCancellationRequested) return;

                var transition = CustomTransition ?? _defaultTransition;
                if (transition != null)
                    await transition.PlayShowAsync(gameObject, token);

                if (version != _transitionVersion || token.IsCancellationRequested) return;
                OnShown();
            }
            catch (OperationCanceledException) when (version != _transitionVersion)
            {
                // Superseded by a newer ShowAsync or HideAsync on this view; leave visibility to the newer transition.
            }
        }

        public async UniTask HideAsync(CancellationToken ct)
        {
            if (!IsVisible) return;

            BeginTransition(ct, out int version, out var token);
            OnWillHide();
            try
            {
                var transition = CustomTransition ?? _defaultTransition;
                if (transition != null)
                    await transition.PlayHideAsync(gameObject, token);

                if (version != _transitionVersion || token.IsCancellationRequested) return;
                IsVisible = false;
                SetRenderedVisible(false);
                OnHidden();
            }
            catch (OperationCanceledException) when (version != _transitionVersion)
            {
                // Superseded by a newer ShowAsync on this view; MUST NOT clear IsVisible or deactivate GameObject!
            }
        }

        internal void SetRenderedVisible(bool visible)
        {
            if (_closePolicy == ViewClosePolicy.CanvasToggle)
            {
                if (!gameObject.activeSelf) gameObject.SetActive(true);
                if (_selfCanvas == null)
                {
                    _selfCanvas = GetComponent<Canvas>();
                    if (_selfCanvas == null) _selfCanvas = gameObject.AddComponent<Canvas>();
                }
                if (_selfRaycaster == null)
                {
                    _selfRaycaster = GetComponent<GraphicRaycaster>();
                    if (_selfRaycaster == null) _selfRaycaster = gameObject.AddComponent<GraphicRaycaster>();
                }
                _selfCanvas.enabled = visible;
                _selfRaycaster.enabled = visible;
            }
            else
            {
                if (gameObject.activeSelf != visible)
                    gameObject.SetActive(visible);
            }
        }

        protected virtual UniTask OnWillShowAsync(object model, CancellationToken ct) => UniTask.CompletedTask;
        protected virtual void OnShown() { }
        protected virtual void OnWillHide() { }
        protected virtual void OnHidden() { }

        /// <summary>
        /// Isolates a high-frequency moving/fading UI container (damage numbers, floating bars, spinners)
        /// onto its own nested Canvas without a GraphicRaycaster, preventing full parent HUD Canvas rebuilds every frame.
        /// </summary>
        protected static Canvas IsolateDynamicContainer(RectTransform container, bool overrideSorting = false, int sortingOrder = 0)
        {
            if (container == null) return null;
            var sub = container.GetComponent<Canvas>();
            if (sub == null) sub = container.gameObject.AddComponent<Canvas>();
            sub.overrideSorting = overrideSorting;
            if (overrideSorting) sub.sortingOrder = sortingOrder;
            sub.additionalShaderChannels = AdditionalCanvasShaderChannels.None;
            return sub;
        }
    }

    /// <summary>
    /// Convenience View base for simple popups/alerts that don't require a separate Presenter class.
    /// </summary>
    public abstract class UIViewBase<TModel> : UIViewBase
    {
        protected TModel Model { get; private set; }

        protected sealed override UniTask OnWillShowAsync(object model, CancellationToken ct)
        {
            Model = model is TModel typed ? typed : default;
            return OnBindAsync(Model, ct);
        }

        protected virtual UniTask OnBindAsync(TModel model, CancellationToken ct) => UniTask.CompletedTask;
    }

    /// <summary>
    /// Pure-C# MVP Presenter base class with automatic SubscriptionBag, ViewCancellationToken, and AssetScope lifecycle.
    /// </summary>
    public abstract class UIPresenterBase<TView, TModel> : IUIPresenter
        where TView : class, IUIView
    {
        private bool _isAttached;
        private bool _isDirty;
        private bool _isDirtyImmediate;
        private float _dirtyElapsed;

        protected TView View { get; private set; }
        protected TModel Model { get; private set; }
        protected IAssetScope Assets { get; private set; }
        protected SubscriptionBag Subscriptions { get; } = new();
        protected CancellationToken ViewToken { get; private set; }

        /// <summary>Marks this presenter's view dirty for coalesced refresh (prevents 60-120x/frame UI rebuilds).</summary>
        protected void MarkDirty(bool immediate = false)
        {
            _isDirty = true;
            if (immediate) _isDirtyImmediate = true;
        }

        /// <summary>
        /// Call from a Tick/LateTick handler to flush coalesced UI updates at most once per <paramref name="minIntervalSeconds"/>
        /// (or immediately if <see cref="MarkDirty"/> was called with immediate: true). Zero GC allocations.
        /// </summary>
        protected bool ConsumeDirty(float dt, float minIntervalSeconds = 0.08f)
        {
            _dirtyElapsed += dt;
            if (!_isDirty) return false;
            if (!_isDirtyImmediate && _dirtyElapsed < minIntervalSeconds) return false;

            _isDirty = false;
            _isDirtyImmediate = false;
            _dirtyElapsed = 0f;
            return true;
        }

        public async UniTask AttachAndOpenAsync(IUIView view, object model, IAssetScope viewAssets, CancellationToken viewToken)
        {
            if (_isAttached) DetachAndClose();
            View = (TView)view;
            Model = model is TModel typed ? typed : default;
            Assets = viewAssets;
            ViewToken = viewToken;
            _isAttached = true;
            _isDirty = false;
            _isDirtyImmediate = false;
            _dirtyElapsed = 0f;
            await OnOpenAsync(Model, viewToken);
        }

        public void DetachAndClose()
        {
            if (!_isAttached) return;
            _isAttached = false;
            _isDirty = false;
            _isDirtyImmediate = false;
            _dirtyElapsed = 0f;
            OnClose();
            Subscriptions.Clear();
            View = null;
            Model = default;
            Assets = null;
        }

        protected abstract UniTask OnOpenAsync(TModel model, CancellationToken ct);
        protected virtual void OnClose() { }

        public virtual void Dispose()
        {
            Subscriptions.Dispose();
        }
    }
}
