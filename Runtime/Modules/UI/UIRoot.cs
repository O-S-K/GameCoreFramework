using System;
using System.Collections.Generic;
using GameCore.Abstractions;
using UnityEngine;
using UnityEngine.UI;

namespace GameCore.UI
{
    /// <summary>
    /// Scene-visible Multi-Canvas UI Root with strict 0/1 Adaptive CanvasScaler (with iPad/Tablet 4:3 detection).
    /// Place this directly in your Scene so all Layer Canvases and pre-placed Views are visible & editable in EditMode!
    /// </summary>
    [ExecuteAlways]
    public sealed class UIRoot : MonoBehaviour
    {
        [Header("Adaptive Scaler Config (Strictly 0 or 1, with iPad/Tablet Detection)")]
        [SerializeField] private UIRootConfig _config = new UIRootConfig
        {
            RenderMode = RenderMode.ScreenSpaceOverlay,
            ReferenceResolution = new Vector2(1080f, 1920f),
            AdaptiveMatch01 = true,
            FixedMatch01 = 0f,
            PlaneDistance = 100f
        };
        [SerializeField] private bool _dontDestroyOnLoad = false;

        [Header("Layer Canvases (Auto-wired or Editor-built)")]
        [SerializeField] private Canvas _backgroundCanvas;
        [SerializeField] private Canvas _screenCanvas;
        [SerializeField] private Canvas _popupCanvas;
        [SerializeField] private Canvas _toastCanvas;
        [SerializeField] private Canvas _overlayCanvas;
        [SerializeField] private Canvas _blockerCanvas;
        [SerializeField] private GameObject _inputBlocker;

        [Header("Live Diagnostics (Read-Only)")]
        [SerializeField] private float _appliedMatch01;
        [SerializeField] private bool _detectedTabletOrIPad;

        private readonly List<CanvasScaler> _scalers = new(6);
        private int _lastScreenW;
        private int _lastScreenH;

        public UIRootConfig Config => _config;
        public float AppliedMatch01 => _appliedMatch01;
        public bool IsTabletOrIPad => _detectedTabletOrIPad;
        public GameObject InputBlocker => _inputBlocker;

        public void Configure(UIRootConfig config, bool dontDestroyOnLoad = false)
        {
            _config = config;
            _dontDestroyOnLoad = dontDestroyOnLoad;
            EnsureAllLayersBuilt();
            ApplyAdaptiveScaler(force: true);
        }

        public RectTransform GetLayerRoot(UILayer layer)
        {
            var canvas = GetLayerCanvas(layer);
            return canvas != null ? canvas.GetComponent<RectTransform>() : null;
        }

        public Canvas GetLayerCanvas(UILayer layer)
        {
            return layer switch
            {
                UILayer.Background => _backgroundCanvas,
                UILayer.Screen => _screenCanvas,
                UILayer.Popup => _popupCanvas,
                UILayer.Toast => _toastCanvas,
                UILayer.Overlay => _overlayCanvas,
                UILayer.Blocker => _blockerCanvas,
                _ => _screenCanvas
            };
        }

        public void EnsureAllLayersBuilt()
        {
            _backgroundCanvas = EnsureLayerCanvas(_backgroundCanvas, UILayer.Background);
            _screenCanvas = EnsureLayerCanvas(_screenCanvas, UILayer.Screen);
            _popupCanvas = EnsureLayerCanvas(_popupCanvas, UILayer.Popup);
            _toastCanvas = EnsureLayerCanvas(_toastCanvas, UILayer.Toast);
            _overlayCanvas = EnsureLayerCanvas(_overlayCanvas, UILayer.Overlay);
            _blockerCanvas = EnsureLayerCanvas(_blockerCanvas, UILayer.Blocker);

            if (_inputBlocker == null)
            {
                var existing = _blockerCanvas.transform.Find("InputBlocker");
                if (existing != null)
                {
                    _inputBlocker = existing.gameObject;
                }
                else
                {
                    _inputBlocker = new GameObject("InputBlocker");
                    _inputBlocker.transform.SetParent(_blockerCanvas.transform, false);
                    var img = _inputBlocker.AddComponent<Image>();
                    img.color = Color.clear;
                    img.raycastTarget = true;
                    var rect = _inputBlocker.GetComponent<RectTransform>();
                    rect.anchorMin = Vector2.zero;
                    rect.anchorMax = Vector2.one;
                    rect.offsetMin = Vector2.zero;
                    rect.offsetMax = Vector2.zero;
                    _inputBlocker.SetActive(false);
                }
            }

            RebuildScalerCache();
        }

        public void ApplyAdaptiveScaler(bool force = false)
        {
            int w = Screen.width;
            int h = Screen.height;
            if (!force && w == _lastScreenW && h == _lastScreenH) return;
            _lastScreenW = w;
            _lastScreenH = h;

            if (_scalers.Count == 0)
                RebuildScalerCache();

            float match = _config.ComputeStrictMatch(w, h, out bool isTablet);
            _appliedMatch01 = match;
            _detectedTabletOrIPad = isTablet;

            Vector2 refRes = _config.ReferenceResolution != Vector2.zero
                ? _config.ReferenceResolution
                : new Vector2(1080f, 1920f);

            for (int i = 0; i < _scalers.Count; i++)
            {
                var scaler = _scalers[i];
                if (scaler == null) continue;
                scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
                scaler.referenceResolution = refRes;
                scaler.matchWidthOrHeight = match; // Strictly 0f or 1f — NEVER 0.5f!
            }
        }

        private void Awake()
        {
            if (Application.isPlaying && _dontDestroyOnLoad)
                DontDestroyOnLoad(gameObject);

            EnsureAllLayersBuilt();
            ApplyAdaptiveScaler(force: true);
        }

        private void Update()
        {
            if (Screen.width != _lastScreenW || Screen.height != _lastScreenH)
                ApplyAdaptiveScaler(force: false);
        }

        private void OnValidate()
        {
            if (!gameObject.scene.IsValid()) return;
            RebuildScalerCache();
            if (_scalers.Count > 0)
                ApplyAdaptiveScaler(force: true);
        }

        private Canvas EnsureLayerCanvas(Canvas current, UILayer layer)
        {
            string expectedName = $"Canvas_{layer}";
            if (current == null)
            {
                var child = transform.Find(expectedName);
                if (child != null) current = child.GetComponent<Canvas>();
            }

            if (current == null)
            {
                var go = new GameObject(expectedName);
                go.transform.SetParent(transform, false);
                current = go.AddComponent<Canvas>();
                go.AddComponent<CanvasScaler>();
                go.AddComponent<GraphicRaycaster>();
            }

            current.renderMode = _config.RenderMode;
            if (_config.RenderMode == RenderMode.ScreenSpaceCamera && _config.UICamera != null)
            {
                current.worldCamera = _config.UICamera;
                current.planeDistance = _config.PlaneDistance > 0f ? _config.PlaneDistance : 100f;
            }
            current.sortingOrder = (int)layer * 100;

            var scaler = current.GetComponent<CanvasScaler>();
            if (scaler == null) scaler = current.gameObject.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = _config.ReferenceResolution != Vector2.zero
                ? _config.ReferenceResolution
                : new Vector2(1080f, 1920f);

            if (current.GetComponent<GraphicRaycaster>() == null)
                current.gameObject.AddComponent<GraphicRaycaster>();

            return current;
        }

        private void RebuildScalerCache()
        {
            _scalers.Clear();
            foreach (UILayer layer in Enum.GetValues(typeof(UILayer)))
            {
                var c = GetLayerCanvas(layer);
                if (c != null)
                {
                    var s = c.GetComponent<CanvasScaler>();
                    if (s != null) _scalers.Add(s);
                }
            }
        }
    }
}
