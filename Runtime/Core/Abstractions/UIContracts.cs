using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Kernel;
using UnityEngine;

namespace GameCore.Abstractions
{
    // ===========================
    // 6. UI (MULTI-CANVAS + MVP)
    // ===========================
    public enum UILayer : byte
    {
        Background = 0,
        Screen = 1,
        Popup = 2,
        Toast = 3,
        Overlay = 4,
        Blocker = 5
    }

    public enum ViewClosePolicy : byte
    {
        HideAndCache = 0,
        CanvasToggle = 1,
        DestroyAndRelease = 2
    }

    [Serializable]
    public struct UIRootConfig
    {
        public RenderMode RenderMode;
        public Camera UICamera;
        public Vector2 ReferenceResolution;
        /// <summary>
        /// Adaptive 0/1 scaling rule (NEVER 0.5): automatically switches between 0 (Match Width) and 1 (Match Height)
        /// based on screen aspect ratio vs reference aspect ratio, including iPad / Tablet 4:3 detection.
        /// </summary>
        public bool AdaptiveMatch01;
        /// <summary>Fallback match when AdaptiveMatch01 is false (strictly 0 or 1).</summary>
        public float FixedMatch01;
        public float PlaneDistance;

        public static UIRootConfig PortraitOverlay => new()
        {
            RenderMode = RenderMode.ScreenSpaceOverlay,
            ReferenceResolution = new Vector2(1080f, 1920f),
            AdaptiveMatch01 = true,
            FixedMatch01 = 0f,
            PlaneDistance = 100f
        };

        public static UIRootConfig LandscapeOverlay => new()
        {
            RenderMode = RenderMode.ScreenSpaceOverlay,
            ReferenceResolution = new Vector2(1920f, 1080f),
            AdaptiveMatch01 = true,
            FixedMatch01 = 1f,
            PlaneDistance = 100f
        };

        /// <summary>
        /// Computes strictly 0f (Match Width) or 1f (Match Height) with iPad / Tablet 4:3 support.
        /// Portrait (ref 9:16): Tall phone -> 0 (Match Width), iPad/Tablet (4:3) -> 1 (Match Height).
        /// Landscape (ref 16:9): Wide phone -> 1 (Match Height), iPad/Tablet (4:3) -> 0 (Match Width).
        /// </summary>
        public float ComputeStrictMatch(int screenWidth, int screenHeight, out bool isTabletOrIPad)
        {
            float w = Mathf.Max(1, screenWidth);
            float h = Mathf.Max(1, screenHeight);
            float screenAspect = w / h;

            Vector2 refRes = ReferenceResolution != Vector2.zero ? ReferenceResolution : new Vector2(1080f, 1920f);
            float refAspect = refRes.x / Mathf.Max(1f, refRes.y);
            bool isPortraitRef = refRes.y >= refRes.x;

            // Detect iPad / Tablet aspect ratios (typically 4:3 = 1.333 or 3:4 = 0.75, or closer to square than 16:10)
            float longOverShort = Mathf.Max(w, h) / Mathf.Min(w, h);
            isTabletOrIPad = longOverShort <= 1.55f;

            if (!AdaptiveMatch01)
                return FixedMatch01 >= 0.5f ? 1f : 0f;

            if (isPortraitRef)
            {
                // Portrait: tall phones (aspect <= refAspect) match Width (0); iPad/tablets (aspect > refAspect) match Height (1)
                return (isTabletOrIPad || screenAspect > refAspect + 0.01f) ? 1f : 0f;
            }
            else
            {
                // Landscape: wide phones (aspect >= refAspect) match Height (1); iPad/tablets (aspect < refAspect) match Width (0)
                return (isTabletOrIPad || screenAspect < refAspect - 0.01f) ? 0f : 1f;
            }
        }
    }

    public struct UIOpenOptions
    {
        public bool HidePreviousOnSameLayer;
        public bool PushToHistory;
        public bool BlockInputDuringTransition;

        public static UIOpenOptions Default => new()
        {
            HidePreviousOnSameLayer = false,
            PushToHistory = true,
            BlockInputDuringTransition = true
        };
    }

    public interface IUITransition
    {
        UniTask PlayShowAsync(GameObject viewObject, CancellationToken ct);
        UniTask PlayHideAsync(GameObject viewObject, CancellationToken ct);
    }

    public interface IBackHandler
    {
        /// <summary>Return true if this view consumed the back action.</summary>
        bool HandleBack();
    }

    public interface IUIView
    {
        UILayer Layer { get; }
        ViewClosePolicy ClosePolicy { get; }
        bool IsSceneBound { get; }
        bool IsVisible { get; }
        bool UseBackdrop { get; }
        bool CloseOnBackdropClick { get; }
        Color BackdropColor { get; }
        IUITransition CustomTransition { get; }
        UniTask ShowAsync(object model, CancellationToken ct);
        UniTask HideAsync(CancellationToken ct);
    }

    /// <summary>Optional on a view: what keyboard / gamepad focus starts on. Without it, the first usable Selectable.</summary>
    public interface IUIFocusTarget
    {
        GameObject DefaultFocus { get; }
    }

    public enum UIFocusMode : byte
    {
        /// <summary>The UI service leaves the EventSystem selection alone (default).</summary>
        Off = 0,
        /// <summary>Mouse or touch: nothing stays selected, except a text field or an open dropdown list.</summary>
        Pointer = 1,
        /// <summary>Keyboard or gamepad: something in the top popup (or screen) is always selected.</summary>
        Navigation = 2
    }

    /// <summary>Keyboard / gamepad focus of the UI service. com.gamecore.input drives it; set FocusMode yourself without it.</summary>
    public interface IUIFocusService
    {
        UIFocusMode FocusMode { get; set; }
        /// <summary>True while a view transition (or SetInputBlocked) blocks input.</summary>
        bool IsInputBlocked { get; }
        bool HasOpenPopup { get; }
    }

    public interface IUIPresenter : IDisposable
    {
        UniTask AttachAndOpenAsync(IUIView view, object model, IAssetScope viewAssets, CancellationToken viewToken);
        void DetachAndClose();
    }

    public interface IUIService : IDisposable
    {
        int PendingPopupCount { get; }

        /// <summary>One-line auto-wired MVP Presenter binding (resolves constructor dependencies automatically).</summary>
        void BindPresenter<TView, TPresenter>()
            where TView : Component, IUIView
            where TPresenter : class, IUIPresenter;

        void RegisterPresenterFactory<TView>(Func<IServiceScope, IUIPresenter> factory) where TView : Component, IUIView;

        // Fire-and-forget shorthands (no .Forget() boilerplate needed for UI button callbacks)
        void Open<TView>(object model = null, UIOpenOptions? options = null) where TView : Component, IUIView;
        void Close<TView>() where TView : Component, IUIView;
        void CloseTop(UILayer layer = UILayer.Popup);

        // Async navigation & popup queue
        UniTask PreloadAsync<TView>(CancellationToken ct = default) where TView : Component, IUIView;
        UniTask<TView> OpenAsync<TView>(object model = null, UIOpenOptions? options = null, CancellationToken ct = default)
            where TView : Component, IUIView;

        UniTask EnqueueAsync<TView>(object model = null, int priority = 0, UIOpenOptions? options = null, CancellationToken ct = default)
            where TView : Component, IUIView;

        UniTask CloseAsync<TView>(CancellationToken ct = default) where TView : Component, IUIView;
        UniTask CloseTopAsync(UILayer layer = UILayer.Popup, CancellationToken ct = default);
        UniTask CloseAllAsync(UILayer? layer = null, CancellationToken ct = default);
        UniTask<bool> GoBackAsync(CancellationToken ct = default);
        void ClearPopupQueue();

        TView Get<TView>() where TView : Component, IUIView;
        bool TryGet<TView>(out TView view) where TView : Component, IUIView;
        bool IsOpen<TView>() where TView : Component, IUIView;
        IReadOnlyDictionary<Type, bool> GetOpenViewsSnapshot();
        void SetInputBlocked(bool blocked);
    }
}
