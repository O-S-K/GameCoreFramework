using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using GameCore.UI;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace GameCore.Demo.MatchPuzzle
{
    // ===========================
    // 2. MAIN MATCH-3 BOARD VIEW + PRESENTER
    // ===========================
    public sealed class PuzzleBoardView : UIViewBase, IUnscaledTickable
    {
        private const int MaxGridDim = 8;
        private const int MaxTileSlots = MaxGridDim * MaxGridDim;

        private static readonly Color[] FallbackGemColors =
        {
            new(0.94f, 0.26f, 0.30f, 1f), // 0 Ruby
            new(0.22f, 0.72f, 0.96f, 1f), // 1 Sapphire
            new(0.30f, 0.84f, 0.42f, 1f), // 2 Emerald
            new(0.98f, 0.80f, 0.20f, 1f), // 3 Topaz
            new(0.75f, 0.35f, 0.94f, 1f), // 4 Amethyst
            new(0.98f, 0.52f, 0.16f, 1f)  // 5 Amber
        };

        private static readonly string[] FallbackGemGlyphs = { "◆", "⬡", "■", "▲", "★", "●" };

        [Header("Art Assets")]
        [SerializeField] private Sprite[] _gemSprites = new Sprite[6];
        [SerializeField] private Sprite _iceSprite;
        [SerializeField] private Sprite _panelSprite;

        [Header("Top HUD")]
        [SerializeField] private Text _levelText;
        [SerializeField] private Text _chapterText;
        [SerializeField] private Text _scoreText;
        [SerializeField] private Text _movesText;
        [SerializeField] private Text _iceObjectiveText;
        [SerializeField] private Text _coinsText;
        [SerializeField] private Text _statusText;
        [SerializeField] private Image _starBarFill;
        [SerializeField] private Text[] _starMarkers = new Text[3];
        [SerializeField] private Button _settingsBtn;
        [SerializeField] private Button _levelsBtn;
        [SerializeField] private Button _exportXmlBtn;
        [SerializeField] private Button _importXmlBtn;

        [Header("Bottom Boosters")]
        [SerializeField] private Button _hammerBtn;
        [SerializeField] private Text _hammerCountText;
        [SerializeField] private Image _hammerGlow;
        [SerializeField] private Button _shuffleBtn;
        [SerializeField] private Text _shuffleCountText;
        [SerializeField] private Button _extraMovesBtn;
        [SerializeField] private Text _extraMovesCountText;

        [Header("Board & VFX Containers")]
        [SerializeField] private RectTransform _boardFrame;
        [SerializeField] private RectTransform _boardContainer;
        [SerializeField] private RectTransform _floatingBannerRoot;

        [Header("Tile Pool Slots (64 max for 7x7 & 8x8)")]
        [SerializeField] private RectTransform[] _tileRoots = new RectTransform[MaxTileSlots];
        [SerializeField] private Image[] _tileSlotBgs = new Image[MaxTileSlots];
        [SerializeField] private Image[] _gemImages = new Image[MaxTileSlots];
        [SerializeField] private Text[] _gemGlyphs = new Text[MaxTileSlots];
        [SerializeField] private Image[] _specialOverlays = new Image[MaxTileSlots];
        [SerializeField] private Text[] _specialLabels = new Text[MaxTileSlots];
        [SerializeField] private Image[] _iceOverlays = new Image[MaxTileSlots];
        [SerializeField] private Text[] _iceLabels = new Text[MaxTileSlots];
        [SerializeField] private Image[] _selectHighlights = new Image[MaxTileSlots];
        [SerializeField] private PuzzleTilePointerHandler[] _pointerHandlers = new PuzzleTilePointerHandler[MaxTileSlots];

        private readonly Vector2[] _slotBasePos = new Vector2[MaxTileSlots];
        private readonly SpecialTileType[] _slotSpecialTypes = new SpecialTileType[MaxTileSlots];

        private int _activeSize = 7;
        private float _activeCellSize = 114f;
        private float _activeStride = 122f;
        private Vector2 _boardFrameBasePos;

        private bool _hintActive;
        private int _hintIdx1 = -1;
        private int _hintIdx2 = -1;
        private int _selectedIdx = -1;
        private bool _lowMovesWarning;

        private IPrefabPoolService _pool;
        private GameObject _burstVfxPrefab;
        private GameObject _floatingBannerPrefab;
        private RectTransform _comboFxRoot;
        private PuzzleComboFxSystem _comboFx;
        private CancellationTokenSource _shakeCts;

        private Button _endlessBtn;
        private Image _endlessBtnImg;
        private Text _endlessBtnText;
        private Button _autoPlayBtn;
        private Image _autoPlayBtnImg;
        private Text _autoPlayBtnText;
        private Button _novaBtn;

        public PuzzleComboFxSystem ComboFx => _comboFx;

        public event Action<int, int> OnTileClicked;
        public event Action<int, int, int, int> OnTileSwiped;
        public event Action OnLevelsClicked;
        public event Action OnExportXmlClicked;
        public event Action OnImportXmlClicked;
        public event Action OnSettingsClicked;
        public event Action OnHammerClicked;
        public event Action OnShuffleClicked;
        public event Action OnExtraMovesClicked;
        public event Action OnSupernovaHotkeyPressed;
        public event Action OnEndlessModeToggled;
        public event Action OnAutoPlayToggled;

        public void InjectRuntimeDependencies(IPrefabPoolService pool, GameObject burstVfxPrefab, GameObject floatingBannerPrefab)
        {
            _pool = pool;
            _burstVfxPrefab = burstVfxPrefab;
            _floatingBannerPrefab = floatingBannerPrefab;
        }

        public void ApplyArtAssets(Sprite[] gemSprites, Sprite iceSprite, Sprite panelSprite)
        {
            if (gemSprites != null && gemSprites.Length > 0)
            {
                _gemSprites = new Sprite[6];
                for (int i = 0; i < 6 && i < gemSprites.Length; i++)
                    _gemSprites[i] = gemSprites[i];
            }
            if (iceSprite != null) _iceSprite = iceSprite;
            if (panelSprite != null) _panelSprite = panelSprite;
        }

        private void Awake()
        {
            if (_boardFrame != null) _boardFrameBasePos = _boardFrame.anchoredPosition;

            if (_levelsBtn != null) _levelsBtn.onClick.AddListener(() => OnLevelsClicked?.Invoke());
            if (_exportXmlBtn != null) _exportXmlBtn.onClick.AddListener(() => OnExportXmlClicked?.Invoke());
            if (_importXmlBtn != null) _importXmlBtn.onClick.AddListener(() => OnImportXmlClicked?.Invoke());
            if (_settingsBtn != null) _settingsBtn.onClick.AddListener(() => OnSettingsClicked?.Invoke());
            if (_hammerBtn != null) _hammerBtn.onClick.AddListener(() => OnHammerClicked?.Invoke());
            if (_shuffleBtn != null) _shuffleBtn.onClick.AddListener(() => OnShuffleClicked?.Invoke());
            if (_extraMovesBtn != null) _extraMovesBtn.onClick.AddListener(() => OnExtraMovesClicked?.Invoke());

            for (int i = 0; i < _pointerHandlers.Length; i++)
            {
                if (_pointerHandlers[i] == null) continue;
                _pointerHandlers[i].Clicked = (r, c) => OnTileClicked?.Invoke(r, c);
                _pointerHandlers[i].Swiped = (r1, c1, r2, c2) => OnTileSwiped?.Invoke(r1, c1, r2, c2);
            }

            ConfigureBoardGrid(_activeSize);
            EnsureComboFxLayer();
            EnsureSandboxControlBar();
        }

        private void EnsureSandboxControlBar()
        {
            if (_endlessBtn != null) return;

            var font = PuzzleUiHelper.LoadFont();
            var barGo = new GameObject("SandboxControlBar");
            barGo.transform.SetParent(transform, false);
            var barRt = PuzzleUiHelper.EnsureRectTransform(barGo);
            barRt.anchoredPosition = new Vector2(0f, 504f);
            barRt.sizeDelta = new Vector2(944f, 60f);

            _endlessBtn = PuzzleUiHelper.CreateStyledButton(
                barGo.transform, "FreeModeBtn", font, "FREE MODE: OFF [E]", 19,
                new Vector2(-318f, 0f), new Vector2(300f, 56f),
                new Color(0.22f, 0.28f, 0.42f, 0.96f), _panelSprite, out _endlessBtnText);
            _endlessBtnImg = _endlessBtn.GetComponent<Image>();
            _endlessBtn.onClick.AddListener(() => OnEndlessModeToggled?.Invoke());

            _autoPlayBtn = PuzzleUiHelper.CreateStyledButton(
                barGo.transform, "AutoPlayBtn", font, "AUTO PLAY: OFF [A]", 19,
                new Vector2(0f, 0f), new Vector2(300f, 56f),
                new Color(0.20f, 0.30f, 0.44f, 0.96f), _panelSprite, out _autoPlayBtnText);
            _autoPlayBtnImg = _autoPlayBtn.GetComponent<Image>();
            _autoPlayBtn.onClick.AddListener(() => OnAutoPlayToggled?.Invoke());

            _novaBtn = PuzzleUiHelper.CreateStyledButton(
                barGo.transform, "NovaBlastBtn", font, "NOVA BLAST [SPACE]", 19,
                new Vector2(318f, 0f), new Vector2(300f, 56f),
                new Color(0.86f, 0.30f, 0.14f, 0.98f), _panelSprite, out _);
            _novaBtn.onClick.AddListener(() => OnSupernovaHotkeyPressed?.Invoke());
        }

        public void RenderSandboxControls(bool endlessMode, bool autoPlay)
        {
            EnsureSandboxControlBar();
            if (_endlessBtnText != null) _endlessBtnText.text = endlessMode ? "FREE MODE: ON [E]" : "FREE MODE: OFF [E]";
            if (_endlessBtnImg != null) _endlessBtnImg.color = endlessMode ? new Color(0.92f, 0.54f, 0.10f, 1f) : new Color(0.22f, 0.28f, 0.42f, 0.96f);

            if (_autoPlayBtnText != null) _autoPlayBtnText.text = autoPlay ? "AUTO PLAY: ON [A]" : "AUTO PLAY: OFF [A]";
            if (_autoPlayBtnImg != null) _autoPlayBtnImg.color = autoPlay ? new Color(0.14f, 0.72f, 0.46f, 1f) : new Color(0.20f, 0.30f, 0.44f, 0.96f);
        }

        private void EnsureComboFxLayer()
        {
            // Isolate BoardFrame on its own Sub-Canvas (keeping GraphicRaycaster for clicks/swipes)
            // so board shakes and gem pop/drop animations NEVER rebuild TopHudCard, BottomDock, or SandboxControlBar!
            if (_boardFrame != null)
            {
                IsolateDynamicContainer(_boardFrame);
                if (_boardFrame.GetComponent<GraphicRaycaster>() == null)
                    _boardFrame.gameObject.AddComponent<GraphicRaycaster>();
            }

            if (_floatingBannerRoot != null)
                IsolateDynamicContainer(_floatingBannerRoot);

            if (_comboFx != null || _boardFrame == null) return;

            var fxGo = new GameObject("ComboFxLayer");
            fxGo.transform.SetParent(_boardFrame, false);
            _comboFxRoot = PuzzleUiHelper.EnsureRectTransform(fxGo);
            PuzzleUiHelper.StretchFull(_comboFxRoot);
            if (_floatingBannerRoot != null)
                _comboFxRoot.SetSiblingIndex(_floatingBannerRoot.GetSiblingIndex());

            // Isolate the 1-Graphic ComboFxMesh onto its own nested Sub-Canvas (0 Board/HUD Canvas rebuilds!)
            IsolateDynamicContainer(_comboFxRoot);
            _comboFx = new PuzzleComboFxSystem(_comboFxRoot);
        }

        public void CoolDownComboHeat()
        {
            _comboFx?.CoolDownHeat();
        }

        private void OnEnable()
        {
            UpdateManagerHub.Register(this);
        }

        private void OnDisable()
        {
            UpdateManagerHub.Unregister(this);
        }

        protected override void OnDestroy()
        {
            base.OnDestroy();
            UpdateManagerHub.Unregister(this);
            CancelShake();
            _comboFx?.Dispose();
            _comboFx = null;
        }

        public void UnscaledTick(float unscaledDeltaTime)
        {
            _comboFx?.Tick(unscaledDeltaTime);

            if (Input.GetKeyDown(KeyCode.Space))
                OnSupernovaHotkeyPressed?.Invoke();
            if (Input.GetKeyDown(KeyCode.E))
                OnEndlessModeToggled?.Invoke();
            if (Input.GetKeyDown(KeyCode.A))
                OnAutoPlayToggled?.Invoke();

            float t = Time.unscaledTime;

            // Live rainbow pulse, bomb breathing, selected glow, and hint pulse
            int count = _activeSize * _activeSize;
            for (int i = 0; i < count; i++)
            {
                if (_gemImages[i] == null) continue;
                var sp = _slotSpecialTypes[i];

                if (sp == SpecialTileType.Rainbow)
                {
                    float hue = Mathf.Repeat(t * 0.55f + i * 0.03f, 1f);
                    _gemImages[i].color = Color.HSVToRGB(hue, 0.65f, 1f);
                    if (_specialOverlays[i] != null)
                    {
                        _specialOverlays[i].color = Color.HSVToRGB(Mathf.Repeat(hue + 0.5f, 1f), 0.7f, 1f);
                        _specialOverlays[i].rectTransform.localEulerAngles = new Vector3(0f, 0f, -t * 90f);
                    }
                }
                else if (sp == SpecialTileType.Bomb)
                {
                    float pulse = 1f + 0.07f * Mathf.Sin(t * 7f);
                    _gemImages[i].rectTransform.localScale = Vector3.one * pulse;
                }
                else if (i == _selectedIdx)
                {
                    float selScale = 1.06f + 0.06f * Mathf.Sin(t * 8f);
                    _gemImages[i].rectTransform.localScale = Vector3.one * selScale;
                }
            }

            if (_hintActive && _hintIdx1 >= 0 && _hintIdx2 >= 0 && _hintIdx1 < count && _hintIdx2 < count)
            {
                float hPulse = 0.5f + 0.5f * Mathf.Sin(t * 6.5f);
                Color glow = new Color(1f, 0.90f, 0.25f, 0.35f + 0.55f * hPulse);
                if (_selectHighlights[_hintIdx1] != null) _selectHighlights[_hintIdx1].color = glow;
                if (_selectHighlights[_hintIdx2] != null) _selectHighlights[_hintIdx2].color = glow;
                float s = 1f + 0.09f * hPulse;
                if (_gemImages[_hintIdx1] != null) _gemImages[_hintIdx1].rectTransform.localScale = Vector3.one * s;
                if (_gemImages[_hintIdx2] != null) _gemImages[_hintIdx2].rectTransform.localScale = Vector3.one * s;
            }

            if (_lowMovesWarning && _movesText != null)
            {
                float warnScale = 1f + 0.09f * Mathf.Abs(Mathf.Sin(t * 6f));
                _movesText.rectTransform.localScale = Vector3.one * warnScale;
            }
        }

        public void ConfigureBoardGrid(int size)
        {
            _activeSize = Mathf.Clamp(size, 5, MaxGridDim);
            float innerSpan = 872f;
            float gap = 8f;
            _activeCellSize = Mathf.Floor((innerSpan - (_activeSize - 1) * gap) / _activeSize);
            _activeStride = _activeCellSize + gap;
            float half = (_activeSize - 1) * 0.5f;

            for (int i = 0; i < MaxTileSlots; i++)
            {
                if (_tileRoots[i] == null) continue;
                int r = i / _activeSize;
                int c = i % _activeSize;
                bool active = i < _activeSize * _activeSize;
                _tileRoots[i].gameObject.SetActive(active);
                if (!active) continue;

                Vector2 pos = new Vector2((c - half) * _activeStride, (half - r) * _activeStride);
                _slotBasePos[i] = pos;
                _tileRoots[i].sizeDelta = new Vector2(_activeCellSize, _activeCellSize);
                _tileRoots[i].anchoredPosition = pos;
                _tileRoots[i].localScale = Vector3.one;

                if (_pointerHandlers[i] != null)
                    _pointerHandlers[i].SetCoords(r, c);
            }
        }

        public void RenderHud(
            int level, string chapter, int score, int target, int star2, int star3,
            int moves, int iceRemaining, int iceTotal, int coins, bool endlessMode = false)
        {
            if (_levelText != null) _levelText.text = endlessMode ? "FREE MODE" : $"LEVEL {level}";
            if (_chapterText != null) _chapterText.text = chapter.ToUpperInvariant();
            if (_scoreText != null) _scoreText.text = endlessMode ? $"SCORE  {score:N0}  (ENDLESS)" : $"SCORE  {score:N0} / {target:N0}";
            if (_coinsText != null) _coinsText.text = $"COINS  {coins:N0}";

            if (_movesText != null)
            {
                _movesText.text = endlessMode ? "∞" : $"{moves}";
                _lowMovesWarning = !endlessMode && moves > 0 && moves <= 3;
                _movesText.color = endlessMode
                    ? new Color(1f, 0.86f, 0.25f)
                    : (_lowMovesWarning ? new Color(1f, 0.36f, 0.28f) : Color.white);
                if (!_lowMovesWarning) _movesText.rectTransform.localScale = Vector3.one;
            }

            if (_iceObjectiveText != null)
            {
                if (endlessMode)
                {
                    _iceObjectiveText.text = "FREE SANDBOX: INFINITE COMBOS!";
                    _iceObjectiveText.color = new Color(1f, 0.78f, 0.28f);
                }
                else if (iceTotal <= 0)
                {
                    _iceObjectiveText.text = "GOAL: TARGET SCORE";
                    _iceObjectiveText.color = new Color(0.80f, 0.90f, 1f);
                }
                else if (iceRemaining <= 0)
                {
                    _iceObjectiveText.text = "ICE: CLEARED!";
                    _iceObjectiveText.color = new Color(0.35f, 0.96f, 0.50f);
                }
                else
                {
                    _iceObjectiveText.text = $"ICE LEFT: {iceRemaining} / {iceTotal}";
                    _iceObjectiveText.color = new Color(0.58f, 0.92f, 1f);
                }
            }

            if (_starBarFill != null)
            {
                float fill = star3 > 0 ? Mathf.Clamp01((float)score / star3) : 0f;
                _starBarFill.fillAmount = fill;
            }

            if (_starMarkers != null && _starMarkers.Length >= 3)
            {
                bool s1 = score >= target;
                bool s2 = score >= star2;
                bool s3 = score >= star3;
                SetStarMarker(_starMarkers[0], s1, "1★");
                SetStarMarker(_starMarkers[1], s2, "2★");
                SetStarMarker(_starMarkers[2], s3, "3★");
            }
        }

        private static void SetStarMarker(Text marker, bool earned, string label)
        {
            if (marker == null) return;
            marker.text = label;
            marker.color = earned ? new Color(1f, 0.86f, 0.20f) : new Color(0.45f, 0.50f, 0.60f);
        }

        public void RenderBoosters(int hammers, int shuffles, int extraMoves, bool hammerActive)
        {
            if (_hammerCountText != null) _hammerCountText.text = $"HAMMER ({hammers})";
            if (_shuffleCountText != null) _shuffleCountText.text = $"SHUFFLE ({shuffles})";
            if (_extraMovesCountText != null) _extraMovesCountText.text = $"+5 MOVES ({extraMoves})";
            if (_hammerGlow != null)
                _hammerGlow.color = hammerActive ? new Color(1f, 0.85f, 0.22f, 0.95f) : new Color(1f, 0.85f, 0.22f, 0f);
        }

        public void RenderStatus(string msg)
        {
            if (_statusText != null) _statusText.text = msg;
        }

        // Legacy compatibility overload
        public void RenderBoard(int[,] grid, int size, int selectedR, int selectedC)
        {
            if (grid == null) return;
            if (size != _activeSize) ConfigureBoardGrid(size);
            var temp = new TileCell[size, size];
            for (int r = 0; r < size; r++)
                for (int c = 0; c < size; c++)
                    temp[r, c] = new TileCell { Color = grid[r, c] };
            RenderBoard(temp, size, selectedR, selectedC, false, -1, -1, -1, -1);
        }

        public void RenderBoard(
            TileCell[,] cells, int size, int selectedR, int selectedC,
            bool hintActive, int hr1, int hc1, int hr2, int hc2)
        {
            if (cells == null) return;
            if (size != _activeSize) ConfigureBoardGrid(size);

            _selectedIdx = (selectedR >= 0 && selectedC >= 0) ? selectedR * size + selectedC : -1;
            _hintActive = hintActive;
            _hintIdx1 = (hintActive && hr1 >= 0) ? hr1 * size + hc1 : -1;
            _hintIdx2 = (hintActive && hr2 >= 0) ? hr2 * size + hc2 : -1;

            for (int r = 0; r < size; r++)
            {
                for (int c = 0; c < size; c++)
                {
                    int idx = r * size + c;
                    var cell = cells[r, c];
                    _slotSpecialTypes[idx] = cell.Special;

                    if (_tileRoots[idx] != null)
                    {
                        _tileRoots[idx].anchoredPosition = _slotBasePos[idx];
                        _tileRoots[idx].localScale = Vector3.one;
                    }

                    // Gem sprite / color
                    var gemImg = _gemImages[idx];
                    var glyph = _gemGlyphs[idx];
                    if (gemImg != null)
                    {
                        gemImg.rectTransform.localScale = Vector3.one;
                        gemImg.rectTransform.localEulerAngles = Vector3.zero;

                        if (cell.IsEmpty)
                        {
                            gemImg.enabled = false;
                            if (glyph != null && glyph.enabled) glyph.enabled = false;
                        }
                        else if (cell.Special == SpecialTileType.Rainbow)
                        {
                            gemImg.enabled = true;
                            gemImg.sprite = (_gemSprites != null && _gemSprites.Length > 4 && _gemSprites[4] != null) ? _gemSprites[4] : _panelSprite;
                            gemImg.color = Color.white;
                            if (glyph != null && glyph.enabled) glyph.enabled = false;
                        }
                        else
                        {
                            gemImg.enabled = true;
                            int colorIdx = Mathf.Clamp(cell.Color, 0, FallbackGemColors.Length - 1);
                            Sprite spr = (_gemSprites != null && colorIdx < _gemSprites.Length) ? _gemSprites[colorIdx] : null;
                            gemImg.sprite = spr;
                            gemImg.color = spr != null ? Color.white : FallbackGemColors[colorIdx];
                            if (glyph != null)
                            {
                                bool showGlyph = spr == null;
                                if (glyph.enabled != showGlyph) glyph.enabled = showGlyph;
                                if (showGlyph) glyph.text = FallbackGemGlyphs[colorIdx];
                            }
                        }
                    }

                    // Special overlay & badge (disable when None to cull 128 empty UI Graphics!)
                    var spOverlay = _specialOverlays[idx];
                    var spLabel = _specialLabels[idx];
                    if (spOverlay != null && spLabel != null)
                    {
                        bool hasSpecial = cell.Special != SpecialTileType.None;
                        if (spOverlay.enabled != hasSpecial) spOverlay.enabled = hasSpecial;
                        if (spLabel.enabled != hasSpecial) spLabel.enabled = hasSpecial;

                        if (hasSpecial)
                        {
                            spOverlay.rectTransform.localEulerAngles = Vector3.zero;
                            switch (cell.Special)
                            {
                                case SpecialTileType.StripedH:
                                    spOverlay.color = new Color(1f, 1f, 1f, 0.34f);
                                    spLabel.text = "===";
                                    spLabel.color = Color.white;
                                    break;
                                case SpecialTileType.StripedV:
                                    spOverlay.color = new Color(1f, 1f, 1f, 0.34f);
                                    spLabel.text = "|||";
                                    spLabel.color = Color.white;
                                    break;
                                case SpecialTileType.Bomb:
                                    spOverlay.color = new Color(1f, 0.85f, 0.22f, 0.42f);
                                    spLabel.text = "[B]";
                                    spLabel.color = new Color(1f, 0.95f, 0.45f);
                                    break;
                                case SpecialTileType.Rainbow:
                                    spOverlay.color = new Color(1f, 1f, 1f, 0.55f);
                                    spLabel.text = "★5★";
                                    spLabel.color = Color.white;
                                    break;
                            }
                        }
                    }

                    // Ice Blocker layer (disable when IceHp == 0 to cull 128 empty UI Graphics!)
                    var iceOverlay = _iceOverlays[idx];
                    var iceLabel = _iceLabels[idx];
                    if (iceOverlay != null)
                    {
                        bool hasIce = cell.IceHp > 0;
                        if (iceOverlay.enabled != hasIce) iceOverlay.enabled = hasIce;
                        if (iceLabel != null && iceLabel.enabled != hasIce) iceLabel.enabled = hasIce;

                        if (cell.IceHp >= 2)
                        {
                            iceOverlay.sprite = _iceSprite;
                            iceOverlay.color = new Color(0.76f, 0.94f, 1f, 0.78f);
                            if (iceLabel != null) iceLabel.text = "ICE 2";
                        }
                        else if (cell.IceHp == 1)
                        {
                            iceOverlay.sprite = _iceSprite;
                            iceOverlay.color = new Color(0.62f, 0.88f, 1f, 0.44f);
                            if (iceLabel != null) iceLabel.text = "ICE 1";
                        }
                    }

                    // Select / Hint highlight (disable when idle to cull 64 empty UI Graphics!)
                    var hl = _selectHighlights[idx];
                    if (hl != null)
                    {
                        bool isSelected = idx == _selectedIdx;
                        bool isHinted = _hintActive && (idx == _hintIdx1 || idx == _hintIdx2);
                        bool showHl = isSelected || isHinted;
                        if (hl.enabled != showHl) hl.enabled = showHl;
                        if (isSelected)
                            hl.color = new Color(1f, 0.96f, 0.55f, 0.85f);
                        else if (isHinted)
                            hl.color = new Color(1f, 0.88f, 0.25f, 0.65f);
                    }
                }
            }
        }

        // ===========================
        // SMOOTH UNITASK ANIMATIONS
        // ===========================
        public async UniTask AnimateSwapAsync(int r1, int c1, int r2, int c2, bool bounceBack, CancellationToken ct)
        {
            int idx1 = r1 * _activeSize + c1;
            int idx2 = r2 * _activeSize + c2;
            if (idx1 < 0 || idx1 >= MaxTileSlots || idx2 < 0 || idx2 >= MaxTileSlots) return;
            var rt1 = _tileRoots[idx1];
            var rt2 = _tileRoots[idx2];
            if (rt1 == null || rt2 == null) return;

            Vector2 p1 = _slotBasePos[idx1];
            Vector2 p2 = _slotBasePos[idx2];
            rt1.SetAsLastSibling();

            float forwardDur = bounceBack ? 0.095f : 0.115f;
            float elapsed = 0f;
            while (elapsed < forwardDur)
            {
                ct.ThrowIfCancellationRequested();
                elapsed += Time.deltaTime;
                float u = Mathf.Clamp01(elapsed / forwardDur);
                float ease = 1f - Mathf.Pow(1f - u, 3f);
                rt1.anchoredPosition = Vector2.LerpUnclamped(p1, p2, ease);
                rt2.anchoredPosition = Vector2.LerpUnclamped(p2, p1, ease);
                await UniTask.Yield(PlayerLoopTiming.Update, ct);
            }

            if (bounceBack)
            {
                float backDur = 0.095f;
                elapsed = 0f;
                while (elapsed < backDur)
                {
                    ct.ThrowIfCancellationRequested();
                    elapsed += Time.deltaTime;
                    float u = Mathf.Clamp01(elapsed / backDur);
                    float shake = Mathf.Sin(u * Mathf.PI * 3f) * 6f * (1f - u);
                    rt1.anchoredPosition = Vector2.LerpUnclamped(p2, p1, u) + new Vector2(shake, 0f);
                    rt2.anchoredPosition = Vector2.LerpUnclamped(p1, p2, u) - new Vector2(shake, 0f);
                    await UniTask.Yield(PlayerLoopTiming.Update, ct);
                }
            }

            rt1.anchoredPosition = p1;
            rt2.anchoredPosition = p2;
        }

        public async UniTask AnimatePopAsync(BoardStepResult step, CancellationToken ct)
        {
            if (step == null || step.ClearedCells.Count == 0) return;
            EnsureComboFxLayer();

            int combo = Mathf.Max(1, step.ComboIndex);
            bool isMega = step.WasSpecialCombo || combo >= 3 || step.ClearedCells.Count >= 10;
            bool hasLightning = step.WasSpecialCombo || combo >= 2;

            // Ignite escalating fiery border aura + ambient embers on combos!
            _comboFx?.SetComboHeat(combo);

            // Compute blast epicenter in board-frame local space
            Vector2 centerPos = GetSlotAnchoredPos(step.CenterPos.Row, step.CenterPos.Col);
            float boardSpan = _activeSize * _activeStride + 40f;

            // 1. Triggered Specials: Plasma Laser Beams, Fireball Bomb Blasts & Rainbow Lightning!
            if (_comboFx != null && step.TriggeredSpecials.Count > 0)
            {
                for (int i = 0; i < step.TriggeredSpecials.Count; i++)
                {
                    var sp = step.TriggeredSpecials[i];
                    Vector2 spPos = GetSlotAnchoredPos(sp.Pos.Row, sp.Pos.Col);
                    switch (sp.Special)
                    {
                        case SpecialTileType.StripedH:
                            _comboFx.EmitPlasmaBeam(spPos, horizontal: true, boardSpan, new Color(1f, 0.56f, 0.12f, 1f));
                            break;
                        case SpecialTileType.StripedV:
                            _comboFx.EmitPlasmaBeam(spPos, horizontal: false, boardSpan, new Color(0.26f, 0.88f, 1f, 1f));
                            break;
                        case SpecialTileType.Bomb:
                            _comboFx.EmitMegaBoardBlast(spPos, Mathf.Max(2, combo));
                            break;
                        case SpecialTileType.Rainbow:
                            hasLightning = true;
                            _comboFx.EmitMegaBoardBlast(spPos, Mathf.Max(3, combo + 1));
                            break;
                    }
                }
            }

            // 2. Fiery Gem Sparks & Shockwave Bursts at cleared cells (all batched into 1 UI Draw Call!)
            int maxBurst = Mathf.Min(step.ClearedCells.Count, 24);
            int lightningBudget = hasLightning ? Mathf.Min(step.ClearedCells.Count, isMega ? 10 : 5) : 0;
            for (int i = 0; i < maxBurst; i++)
            {
                var p = step.ClearedCells[i];
                int idx = p.Row * _activeSize + p.Col;
                if (idx >= 0 && idx < MaxTileSlots && _tileRoots[idx] != null)
                {
                    Color burstColor = _gemImages[idx] != null && _gemImages[idx].color != Color.white
                        ? _gemImages[idx].color
                        : FallbackGemColors[(p.Row + p.Col) % FallbackGemColors.Length];

                    Vector2 cellPos = _slotBasePos[idx];
                    _comboFx?.EmitGemBurst(cellPos, burstColor, combo, step.WasSpecialCombo);

                    // Crackling zigzag lightning connecting epicenter to cleared tiles on Combo x2+ or Rainbow!
                    if (lightningBudget > 0 && (cellPos - centerPos).sqrMagnitude > 400f)
                    {
                        lightningBudget--;
                        Color boltCol = combo >= 3 ? new Color(0.32f, 0.94f, 1f, 1f) : Color.Lerp(burstColor, Color.white, 0.45f);
                        _comboFx?.EmitLightningArc(centerPos, cellPos, boltCol, thickness: isMega ? 12f : 9f, duration: 0.24f);
                    }
                }
            }

            // 3. Mega Board Blast shockwave + flash when combo explodes!
            if (_comboFx != null && isMega && step.TriggeredSpecials.Count == 0)
            {
                _comboFx.EmitMegaBoardBlast(centerPos, combo);
            }
            else if (_comboFx != null && combo == 2)
            {
                _comboFx.TriggerFlash(new Color(1f, 0.68f, 0.24f, 1f), 0.14f);
            }

            // 4. Escalating Board Shake + Micro-Rotation Punch
            float shakeAmp = isMega
                ? Mathf.Min(26f, 12f + combo * 3.5f + (step.ClearedCells.Count >= 20 ? 6f : 0f))
                : (combo >= 2 || step.TriggeredSpecials.Count > 0 ? 8.5f : 3.2f);
            float shakeDur = isMega ? 0.24f : (combo >= 2 ? 0.16f : 0.09f);
            float rotPunch = isMega ? Mathf.Min(2.2f, 0.9f + combo * 0.28f) : 0f;
            StartBoardShake(shakeAmp, shakeDur, rotPunch);

            const float dur = 0.125f;
            float elapsed = 0f;
            while (elapsed < dur)
            {
                ct.ThrowIfCancellationRequested();
                elapsed += Time.deltaTime;
                float u = Mathf.Clamp01(elapsed / dur);
                float scale = u < 0.3f
                    ? Mathf.Lerp(1f, 1.24f + combo * 0.04f, u / 0.3f)
                    : Mathf.Lerp(1.24f + combo * 0.04f, 0.02f, (u - 0.3f) / 0.7f);

                for (int i = 0; i < step.ClearedCells.Count; i++)
                {
                    var p = step.ClearedCells[i];
                    int idx = p.Row * _activeSize + p.Col;
                    if (idx >= 0 && idx < MaxTileSlots && _gemImages[idx] != null)
                        _gemImages[idx].rectTransform.localScale = Vector3.one * scale;
                }
                await UniTask.Yield(PlayerLoopTiming.Update, ct);
            }

            for (int i = 0; i < step.ClearedCells.Count; i++)
            {
                var p = step.ClearedCells[i];
                int idx = p.Row * _activeSize + p.Col;
                if (idx >= 0 && idx < MaxTileSlots && _gemImages[idx] != null)
                    _gemImages[idx].rectTransform.localScale = Vector3.one;
            }
        }

        private Vector2 GetSlotAnchoredPos(int row, int col)
        {
            int r = Mathf.Clamp(row, 0, _activeSize - 1);
            int c = Mathf.Clamp(col, 0, _activeSize - 1);
            int idx = r * _activeSize + c;
            return idx >= 0 && idx < MaxTileSlots ? _slotBasePos[idx] : Vector2.zero;
        }

        private void StartBoardShake(float amplitude, float duration, float rotPunchDeg)
        {
            CancelShake();
            _shakeCts = new CancellationTokenSource();
            ShakeBoardAsync(amplitude, duration, rotPunchDeg, _shakeCts.Token).Forget();
        }

        private void CancelShake()
        {
            if (_shakeCts != null)
            {
                _shakeCts.Cancel();
                _shakeCts.Dispose();
                _shakeCts = null;
            }
        }

        public async UniTask AnimateDropAsync(List<FallMoveInfo> moves, CancellationToken ct)
        {
            if (moves == null || moves.Count == 0) return;

            var startOffsets = new Vector2[moves.Count];
            var indices = new int[moves.Count];
            for (int i = 0; i < moves.Count; i++)
            {
                var m = moves[i];
                int idx = m.ToRow * _activeSize + m.ToCol;
                indices[i] = idx;
                int deltaRows = Mathf.Max(1, m.ToRow - m.FromRow);
                startOffsets[i] = new Vector2(0f, deltaRows * _activeStride);
            }

            const float dur = 0.145f;
            float elapsed = 0f;
            while (elapsed < dur)
            {
                ct.ThrowIfCancellationRequested();
                elapsed += Time.deltaTime;
                float u = Mathf.Clamp01(elapsed / dur);
                // Smooth gravity + soft landing bounce
                float ease = 1f - Mathf.Pow(1f - u, 2.4f);

                for (int i = 0; i < moves.Count; i++)
                {
                    int idx = indices[i];
                    if (idx < 0 || idx >= MaxTileSlots || _tileRoots[idx] == null) continue;
                    _tileRoots[idx].anchoredPosition = _slotBasePos[idx] + startOffsets[i] * (1f - ease);
                }
                await UniTask.Yield(PlayerLoopTiming.Update, ct);
            }

            for (int i = 0; i < moves.Count; i++)
            {
                int idx = indices[i];
                if (idx >= 0 && idx < MaxTileSlots && _tileRoots[idx] != null)
                    _tileRoots[idx].anchoredPosition = _slotBasePos[idx];
            }
        }

        public async UniTask AnimateShuffleAsync(CancellationToken ct)
        {
            int count = _activeSize * _activeSize;
            const float halfDur = 0.16f;
            float elapsed = 0f;

            while (elapsed < halfDur)
            {
                ct.ThrowIfCancellationRequested();
                elapsed += Time.deltaTime;
                float u = Mathf.Clamp01(elapsed / halfDur);
                for (int i = 0; i < count; i++)
                {
                    if (_tileRoots[i] != null)
                        _tileRoots[i].anchoredPosition = Vector2.Lerp(_slotBasePos[i], Vector2.zero, u * u);
                }
                await UniTask.Yield(PlayerLoopTiming.Update, ct);
            }

            elapsed = 0f;
            while (elapsed < halfDur)
            {
                ct.ThrowIfCancellationRequested();
                elapsed += Time.deltaTime;
                float u = Mathf.Clamp01(elapsed / halfDur);
                float ease = 1f - Mathf.Pow(1f - u, 3f);
                for (int i = 0; i < count; i++)
                {
                    if (_tileRoots[i] != null)
                        _tileRoots[i].anchoredPosition = Vector2.Lerp(Vector2.zero, _slotBasePos[i], ease);
                }
                await UniTask.Yield(PlayerLoopTiming.Update, ct);
            }

            for (int i = 0; i < count; i++)
                if (_tileRoots[i] != null) _tileRoots[i].anchoredPosition = _slotBasePos[i];
        }

        public void SpawnComboBanner(int row, int col, string text, Color color)
        {
            if (_floatingBannerRoot == null) return;
            int idx = Mathf.Clamp(row, 0, _activeSize - 1) * _activeSize + Mathf.Clamp(col, 0, _activeSize - 1);
            Vector2 pos = idx >= 0 && idx < MaxTileSlots ? _slotBasePos[idx] : Vector2.zero;

            if (_pool != null && _floatingBannerPrefab != null)
            {
                var banner = _pool.Spawn(
                    _floatingBannerPrefab.GetComponent<PuzzleFloatingBanner>(),
                    Vector3.zero,
                    Quaternion.identity,
                    _floatingBannerRoot,
                    group: "PuzzleUI_FX",
                    maxSize: 20,
                    limitMode: PoolLimitMode.RecycleOldest);
                if (banner != null)
                {
                    banner.Play(pos, text, color);
                    _pool.DespawnAfter(banner.gameObject, 0.65f);
                }
            }
        }

        private void SpawnBurstVfx(Vector3 worldPos, Color color, float scale)
        {
            if (_pool == null || _burstVfxPrefab == null) return;
            var vfx = _pool.Spawn(
                _burstVfxPrefab.GetComponent<PuzzleGemBurstVfx>(),
                worldPos,
                Quaternion.identity,
                null,
                group: "PuzzleVFX",
                maxSize: 48,
                limitMode: PoolLimitMode.RecycleOldest);
            if (vfx != null)
            {
                vfx.PlayBurst(color, scale);
                _pool.DespawnAfter(vfx.gameObject, 0.7f);
            }
        }

        private async UniTaskVoid ShakeBoardAsync(float amplitude, float duration, float rotPunchDeg, CancellationToken ct)
        {
            if (_boardFrame == null) return;
            float elapsed = 0f;
            try
            {
                while (elapsed < duration)
                {
                    ct.ThrowIfCancellationRequested();
                    elapsed += Time.unscaledDeltaTime;
                    float damp = 1f - Mathf.Clamp01(elapsed / duration);
                    damp *= damp;
                    Vector2 offset = new Vector2(
                        UnityEngine.Random.Range(-1f, 1f) * amplitude * damp,
                        UnityEngine.Random.Range(-1f, 1f) * amplitude * damp);
                    _boardFrame.anchoredPosition = _boardFrameBasePos + offset;
                    if (rotPunchDeg > 0.01f)
                        _boardFrame.localRotation = Quaternion.Euler(0f, 0f, UnityEngine.Random.Range(-1f, 1f) * rotPunchDeg * damp);
                    await UniTask.Yield(PlayerLoopTiming.Update, ct);
                }
            }
            catch (OperationCanceledException) { }
            finally
            {
                if (_boardFrame != null)
                {
                    _boardFrame.anchoredPosition = _boardFrameBasePos;
                    _boardFrame.localRotation = Quaternion.identity;
                }
            }
        }

        // ===========================
        // PROCEDURAL & EDITOR PREFAB LAYOUT BUILDER (Portrait 1080x1920)
        // ===========================
        public void BuildProceduralLayout(Sprite[] gemSprites = null, Sprite iceSprite = null, Sprite panelSprite = null)
        {
            ApplyArtAssets(gemSprites, iceSprite, panelSprite);

            var rect = PuzzleUiHelper.EnsureRectTransform(gameObject);
            PuzzleUiHelper.StretchFull(rect);

            // Deep jewel-night backdrop
            var bg = gameObject.AddComponent<Image>();
            bg.color = new Color(0.07f, 0.09f, 0.16f, 1f);

            var font = PuzzleUiHelper.LoadFont();

            // 1. TOP HUD CARD (Y: +695, 980 x 350)
            var hudGo = new GameObject("TopHudCard");
            hudGo.transform.SetParent(transform, false);
            PuzzleUiHelper.ApplyPanelStyle(hudGo.AddComponent<Image>(), _panelSprite, new Color(0.12f, 0.16f, 0.27f, 0.96f));
            var hudRt = PuzzleUiHelper.EnsureRectTransform(hudGo);
            hudRt.anchoredPosition = new Vector2(0f, 715f);
            hudRt.sizeDelta = new Vector2(980f, 340f);

            // Row 1: Level, Chapter, Coins, Settings
            _levelText = PuzzleUiHelper.CreateText(hudGo.transform, "LevelText", font, 34, "LEVEL 1", new Color(1f, 0.88f, 0.28f), TextAnchor.MiddleLeft, FontStyle.Bold);
            _levelText.rectTransform.anchoredPosition = new Vector2(-300f, 122f);
            _levelText.rectTransform.sizeDelta = new Vector2(320f, 44f);

            _chapterText = PuzzleUiHelper.CreateText(hudGo.transform, "ChapterText", font, 17, "CRYSTAL MEADOW", new Color(0.65f, 0.84f, 1f), TextAnchor.MiddleLeft, FontStyle.Bold);
            _chapterText.rectTransform.anchoredPosition = new Vector2(-300f, 84f);
            _chapterText.rectTransform.sizeDelta = new Vector2(320f, 28f);

            _coinsText = PuzzleUiHelper.CreateText(hudGo.transform, "CoinsText", font, 22, "COINS  150", new Color(1f, 0.86f, 0.35f), TextAnchor.MiddleCenter, FontStyle.Bold);
            _coinsText.rectTransform.anchoredPosition = new Vector2(60f, 114f);
            _coinsText.rectTransform.sizeDelta = new Vector2(240f, 40f);

            _settingsBtn = PuzzleUiHelper.CreateStyledButton(
                hudGo.transform, "SettingsBtn", font, "PAUSE / AUDIO", 18,
                new Vector2(355f, 112f), new Vector2(200f, 52f),
                new Color(0.26f, 0.33f, 0.50f, 1f), _panelSprite, out _);

            // Row 2: Score + Star Progress Bar + Moves Counter Badge
            _scoreText = PuzzleUiHelper.CreateText(hudGo.transform, "ScoreText", font, 24, "SCORE  0 / 600", Color.white, TextAnchor.MiddleLeft, FontStyle.Bold);
            _scoreText.rectTransform.anchoredPosition = new Vector2(-175f, 28f);
            _scoreText.rectTransform.sizeDelta = new Vector2(560f, 36f);

            // Star Progress Bar track
            var barBgGo = new GameObject("StarProgressBg");
            barBgGo.transform.SetParent(hudGo.transform, false);
            PuzzleUiHelper.ApplyPanelStyle(barBgGo.AddComponent<Image>(), _panelSprite, new Color(0.06f, 0.08f, 0.14f, 1f));
            var barBgRt = PuzzleUiHelper.EnsureRectTransform(barBgGo);
            barBgRt.anchoredPosition = new Vector2(-135f, -20f);
            barBgRt.sizeDelta = new Vector2(640f, 32f);

            var barFillGo = new GameObject("StarProgressFill");
            barFillGo.transform.SetParent(barBgGo.transform, false);
            _starBarFill = barFillGo.AddComponent<Image>();
            _starBarFill.sprite = _panelSprite;
            _starBarFill.type = Image.Type.Filled;
            _starBarFill.fillMethod = Image.FillMethod.Horizontal;
            _starBarFill.fillAmount = 0f;
            _starBarFill.color = new Color(0.98f, 0.76f, 0.18f, 1f);
            PuzzleUiHelper.StretchFull(_starBarFill.rectTransform, 3f, 3f);

            // 1★ / 2★ / 3★ markers along bar
            float[] starX = { 0f, 145f, 295f };
            for (int i = 0; i < 3; i++)
            {
                _starMarkers[i] = PuzzleUiHelper.CreateText(barBgGo.transform, $"Star_{i + 1}", font, 20, $"{i + 1}★", new Color(0.5f, 0.54f, 0.65f), TextAnchor.MiddleCenter, FontStyle.Bold);
                _starMarkers[i].rectTransform.anchoredPosition = new Vector2(starX[i], 0f);
                _starMarkers[i].rectTransform.sizeDelta = new Vector2(56f, 30f);
            }

            // Ice Objective Chip
            _iceObjectiveText = PuzzleUiHelper.CreateText(hudGo.transform, "IceObjectiveText", font, 22, "GOAL: TARGET SCORE", new Color(0.65f, 0.92f, 1f), TextAnchor.MiddleLeft, FontStyle.Bold);
            _iceObjectiveText.rectTransform.anchoredPosition = new Vector2(-175f, -68f);
            _iceObjectiveText.rectTransform.sizeDelta = new Vector2(560f, 36f);

            // Moves Badge on right
            var movesCard = new GameObject("MovesBadge");
            movesCard.transform.SetParent(hudGo.transform, false);
            PuzzleUiHelper.ApplyPanelStyle(movesCard.AddComponent<Image>(), _panelSprite, new Color(0.18f, 0.25f, 0.42f, 1f));
            var movesRt = PuzzleUiHelper.EnsureRectTransform(movesCard);
            movesRt.anchoredPosition = new Vector2(355f, -18f);
            movesRt.sizeDelta = new Vector2(200f, 148f);

            var movesHdr = PuzzleUiHelper.CreateText(movesCard.transform, "MovesHeader", font, 18, "MOVES", new Color(0.75f, 0.85f, 1f), TextAnchor.MiddleCenter, FontStyle.Bold);
            movesHdr.rectTransform.anchoredPosition = new Vector2(0f, 42f);
            movesHdr.rectTransform.sizeDelta = new Vector2(180f, 30f);

            _movesText = PuzzleUiHelper.CreateText(movesCard.transform, "MovesValue", font, 56, "18", Color.white, TextAnchor.MiddleCenter, FontStyle.Bold);
            _movesText.rectTransform.anchoredPosition = new Vector2(0f, -16f);
            _movesText.rectTransform.sizeDelta = new Vector2(180f, 76f);

            // Status strip at bottom of HUD card
            _statusText = PuzzleUiHelper.CreateText(hudGo.transform, "StatusText", font, 21, "Swap or drag adjacent gems to match!", new Color(1f, 0.92f, 0.45f), TextAnchor.MiddleCenter, FontStyle.Bold);
            _statusText.rectTransform.anchoredPosition = new Vector2(0f, -126f);
            _statusText.rectTransform.sizeDelta = new Vector2(930f, 40f);

            // 2. CENTER BOARD FRAME (Y: -20, 940 x 940)
            var frameGo = new GameObject("BoardFrame");
            frameGo.transform.SetParent(transform, false);
            PuzzleUiHelper.ApplyPanelStyle(frameGo.AddComponent<Image>(), _panelSprite, new Color(0.11f, 0.14f, 0.23f, 0.98f));
            _boardFrame = PuzzleUiHelper.EnsureRectTransform(frameGo);
            _boardFrame.anchoredPosition = new Vector2(0f, -10f);
            _boardFrame.sizeDelta = new Vector2(944f, 944f);
            _boardFrameBasePos = _boardFrame.anchoredPosition;

            var containerGo = new GameObject("BoardContainer");
            containerGo.transform.SetParent(frameGo.transform, false);
            containerGo.AddComponent<RectMask2D>();
            _boardContainer = PuzzleUiHelper.EnsureRectTransform(containerGo);
            PuzzleUiHelper.StretchFull(_boardContainer, 24f, 24f);

            // Build 64 tile slots (8x8 max, dynamically sized for 7x7 and 8x8)
            for (int i = 0; i < MaxTileSlots; i++)
            {
                var slotGo = new GameObject($"Tile_{i:00}");
                slotGo.transform.SetParent(containerGo.transform, false);
                var slotRt = PuzzleUiHelper.EnsureRectTransform(slotGo);
                var slotBg = slotGo.AddComponent<Image>();
                PuzzleUiHelper.ApplyPanelStyle(slotBg, _panelSprite, new Color(0.16f, 0.21f, 0.33f, 0.85f));
                slotBg.raycastTarget = true;

                var pointer = slotGo.AddComponent<PuzzleTilePointerHandler>();

                // Select / Hint highlight border
                var hlGo = new GameObject("Highlight");
                hlGo.transform.SetParent(slotGo.transform, false);
                var hlImg = hlGo.AddComponent<Image>();
                PuzzleUiHelper.ApplyPanelStyle(hlImg, _panelSprite, Color.clear);
                hlImg.raycastTarget = false;
                PuzzleUiHelper.StretchFull(PuzzleUiHelper.EnsureRectTransform(hlGo), 1f, 1f);

                // Gem Image
                var gemGo = new GameObject("Gem");
                gemGo.transform.SetParent(slotGo.transform, false);
                var gemImg = gemGo.AddComponent<Image>();
                gemImg.preserveAspect = true;
                gemImg.raycastTarget = false;
                PuzzleUiHelper.StretchFull(PuzzleUiHelper.EnsureRectTransform(gemGo), 7f, 7f);

                var glyphTxt = PuzzleUiHelper.CreateText(gemGo.transform, "Glyph", font, 34, "", Color.black, TextAnchor.MiddleCenter, FontStyle.Bold);
                PuzzleUiHelper.StretchFull(glyphTxt.rectTransform);

                // Special Overlay + Label
                var spGo = new GameObject("SpecialOverlay");
                spGo.transform.SetParent(gemGo.transform, false);
                var spImg = spGo.AddComponent<Image>();
                PuzzleUiHelper.ApplyPanelStyle(spImg, _panelSprite, Color.clear);
                spImg.raycastTarget = false;
                PuzzleUiHelper.StretchFull(PuzzleUiHelper.EnsureRectTransform(spGo), 4f, 4f);

                var spTxt = PuzzleUiHelper.CreateText(spGo.transform, "SpecialBadge", font, 26, "", Color.white, TextAnchor.MiddleCenter, FontStyle.Bold);
                PuzzleUiHelper.StretchFull(spTxt.rectTransform);
                var spShadow = spTxt.gameObject.AddComponent<Shadow>();
                spShadow.effectColor = new Color(0f, 0f, 0f, 0.9f);
                spShadow.effectDistance = new Vector2(2f, -2f);

                // Ice Blocker Overlay
                var iceGo = new GameObject("IceOverlay");
                iceGo.transform.SetParent(slotGo.transform, false);
                var iceImg = iceGo.AddComponent<Image>();
                iceImg.sprite = _iceSprite;
                iceImg.color = Color.clear;
                iceImg.raycastTarget = false;
                PuzzleUiHelper.StretchFull(PuzzleUiHelper.EnsureRectTransform(iceGo), 2f, 2f);

                var iceTxt = PuzzleUiHelper.CreateText(iceGo.transform, "IceBadge", font, 16, "", new Color(0.06f, 0.20f, 0.36f), TextAnchor.LowerCenter, FontStyle.Bold);
                PuzzleUiHelper.StretchFull(iceTxt.rectTransform, 2f, 4f);

                _tileRoots[i] = slotRt;
                _tileSlotBgs[i] = slotBg;
                _gemImages[i] = gemImg;
                _gemGlyphs[i] = glyphTxt;
                _specialOverlays[i] = spImg;
                _specialLabels[i] = spTxt;
                _iceOverlays[i] = iceImg;
                _iceLabels[i] = iceTxt;
                _selectHighlights[i] = hlImg;
                _pointerHandlers[i] = pointer;
            }

            // Floating combo banner overlay root
            var bannerRootGo = new GameObject("FloatingBanners");
            bannerRootGo.transform.SetParent(frameGo.transform, false);
            _floatingBannerRoot = PuzzleUiHelper.EnsureRectTransform(bannerRootGo);
            PuzzleUiHelper.StretchFull(_floatingBannerRoot);

            // 3. BOTTOM BOOSTER & UTILITY DOCK (Y: -700, 980 x 340)
            var dockGo = new GameObject("BottomDock");
            dockGo.transform.SetParent(transform, false);
            PuzzleUiHelper.ApplyPanelStyle(dockGo.AddComponent<Image>(), _panelSprite, new Color(0.11f, 0.14f, 0.24f, 0.96f));
            var dockRt = PuzzleUiHelper.EnsureRectTransform(dockGo);
            dockRt.anchoredPosition = new Vector2(0f, -715f);
            dockRt.sizeDelta = new Vector2(980f, 300f);

            var boosterHdr = PuzzleUiHelper.CreateText(dockGo.transform, "BoosterHeader", font, 18, "ACTIVE BOOSTERS (ZERO MOVE COST)", new Color(0.68f, 0.80f, 0.98f), TextAnchor.MiddleCenter, FontStyle.Bold);
            boosterHdr.rectTransform.anchoredPosition = new Vector2(0f, 118f);
            boosterHdr.rectTransform.sizeDelta = new Vector2(600f, 28f);

            // Hammer glow outline behind Hammer button
            var glowGo = new GameObject("HammerActiveGlow");
            glowGo.transform.SetParent(dockGo.transform, false);
            _hammerGlow = glowGo.AddComponent<Image>();
            PuzzleUiHelper.ApplyPanelStyle(_hammerGlow, _panelSprite, Color.clear);
            var glowRt = PuzzleUiHelper.EnsureRectTransform(glowGo);
            glowRt.anchoredPosition = new Vector2(-305f, 52f);
            glowRt.sizeDelta = new Vector2(292f, 84f);

            _hammerBtn = PuzzleUiHelper.CreateStyledButton(
                dockGo.transform, "HammerBtn", font, "HAMMER (3)", 22,
                new Vector2(-305f, 52f), new Vector2(280f, 72f),
                new Color(0.84f, 0.36f, 0.24f, 1f), _panelSprite, out _hammerCountText);

            _shuffleBtn = PuzzleUiHelper.CreateStyledButton(
                dockGo.transform, "ShuffleBtn", font, "SHUFFLE (3)", 22,
                new Vector2(0f, 52f), new Vector2(280f, 72f),
                new Color(0.24f, 0.56f, 0.86f, 1f), _panelSprite, out _shuffleCountText);

            _extraMovesBtn = PuzzleUiHelper.CreateStyledButton(
                dockGo.transform, "ExtraMovesBtn", font, "+5 MOVES (2)", 22,
                new Vector2(305f, 52f), new Vector2(280f, 72f),
                new Color(0.22f, 0.68f, 0.40f, 1f), _panelSprite, out _extraMovesCountText);

            // Bottom utility row: 100-Level Map, Export XML, Import XML
            _levelsBtn = PuzzleUiHelper.CreateStyledButton(
                dockGo.transform, "LevelsBtn", font, "100-LEVEL MAP", 21,
                new Vector2(-305f, -68f), new Vector2(280f, 72f),
                new Color(0.46f, 0.30f, 0.78f, 1f), _panelSprite, out _);

            _exportXmlBtn = PuzzleUiHelper.CreateStyledButton(
                dockGo.transform, "ExportXmlBtn", font, "EXPORT XML", 21,
                new Vector2(0f, -68f), new Vector2(280f, 72f),
                new Color(0.18f, 0.56f, 0.54f, 1f), _panelSprite, out _);

            _importXmlBtn = PuzzleUiHelper.CreateStyledButton(
                dockGo.transform, "ImportXmlBtn", font, "IMPORT XML", 21,
                new Vector2(305f, -68f), new Vector2(280f, 72f),
                new Color(0.68f, 0.50f, 0.16f, 1f), _panelSprite, out _);

            ConfigureBoardGrid(7);
        }
    }
}
