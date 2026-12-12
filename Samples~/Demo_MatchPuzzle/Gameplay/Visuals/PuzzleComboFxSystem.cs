using System;
using UnityEngine;
using UnityEngine.UI;

namespace GameCore.Demo.MatchPuzzle
{
    /// <summary>
    /// Ultra-fast 1-GameObject / 1-Graphic / 0-GC UI Combo FX Engine for Demo3_MatchPuzzle:
    /// - Renders ALL 220 sparks, 64 jagged lightning segments, 28 shockwave rings, 16 plasma beams,
    ///   4 fiery border aura edges, and full-board impact flash inside ONE single MaskableGraphic mesh!
    /// - Eliminates 333 GameObjects + 333 RectTransform.sizeDelta layout rebuilds -> ~10x faster Canvas updates, 1 Draw Call, 0 GC!
    /// </summary>
    public sealed class PuzzleComboFxSystem : IDisposable
    {
        private const int MaxSparks = 220;
        private const int MaxRings = 28;
        private const int MaxBeams = 16;
        private const int MaxLightningSegs = 64;

        // UV sub-rects inside the single 256x64 4-quadrant procedural atlas
        private static readonly Rect UvDot = new(0.00f, 0f, 0.25f, 1f);
        private static readonly Rect UvSpark = new(0.25f, 0f, 0.25f, 1f);
        private static readonly Rect UvRing = new(0.50f, 0f, 0.25f, 1f);
        private static readonly Rect UvBeam = new(0.75f, 0f, 0.25f, 1f);

        private struct SparkSlot
        {
            public bool Active;
            public Vector2 Pos;
            public Vector2 Vel;
            public float Age;
            public float Life;
            public float Size;
            public float Gravity;
            public float Drag;
            public float Stretch;
            public float CosA;
            public float SinA;
            public float CurLen;
            public float CurWid;
            public Color StartColor;
            public Color EndColor;
            public Color32 CurColor;
        }

        private struct RingSlot
        {
            public bool Active;
            public Vector2 Pos;
            public float Age;
            public float Life;
            public float StartSize;
            public float EndSize;
            public float CurHalfSize;
            public bool FilledGlow;
            public Color Color;
            public Color32 CurColor;
        }

        private struct BeamSlot
        {
            public bool Active;
            public Vector2 Pos;
            public float Age;
            public float Life;
            public float Length;
            public float Thickness;
            public float CurHalfW;
            public float CurHalfH;
            public bool Horizontal;
            public Color Color;
            public Color32 CurColor;
        }

        private struct LightningSegSlot
        {
            public bool Active;
            public Vector2 Mid;
            public float HalfLen;
            public float HalfThick;
            public float CosA;
            public float SinA;
            public float Age;
            public float Life;
            public Color Color;
            public Color32 CurColor;
        }

        /// <summary>Single lightweight MaskableGraphic that emits all active FX quads in one pass (0 RectTransform overhead).</summary>
        private sealed class FxMeshGraphic : MaskableGraphic
        {
            public PuzzleComboFxSystem Owner;
            public Texture2D Atlas;

            public override Texture mainTexture => Atlas != null ? Atlas : base.mainTexture;

            protected override void OnPopulateMesh(VertexHelper vh)
            {
                vh.Clear();
                if (Owner != null)
                    Owner.PopulateMesh(vh);
            }
        }

        private readonly RectTransform _root;
        private readonly SparkSlot[] _sparks = new SparkSlot[MaxSparks];
        private readonly RingSlot[] _rings = new RingSlot[MaxRings];
        private readonly BeamSlot[] _beams = new BeamSlot[MaxBeams];
        private readonly LightningSegSlot[] _lightning = new LightningSegSlot[MaxLightningSegs];

        private int _sparkCursor;
        private int _ringCursor;
        private int _beamCursor;
        private int _lightningCursor;

        private float _flashAlpha;
        private Color _flashColor = Color.white;
        private float _heatIntensity;
        private float _targetHeat;
        private float _emberTimer;
        private float _clock;
        private bool _hadContentLastFrame;

        private Texture2D _atlasTex;
        private FxMeshGraphic _meshGraphic;
        private bool _disposed;

        public int ActiveSparkCount { get; private set; }
        public int ActiveRingCount { get; private set; }
        public int ActiveBeamCount { get; private set; }
        public int ActiveLightningCount { get; private set; }
        public int TotalActiveFx => ActiveSparkCount + ActiveRingCount + ActiveBeamCount + ActiveLightningCount;
        public float CurrentHeat => _heatIntensity;

        public PuzzleComboFxSystem(RectTransform fxRoot)
        {
            _root = fxRoot ?? throw new ArgumentNullException(nameof(fxRoot));
            BuildSharedAtlas();

            var meshGo = new GameObject("ComboFxMesh");
            meshGo.transform.SetParent(_root, false);
            var rt = meshGo.AddComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;

            _meshGraphic = meshGo.AddComponent<FxMeshGraphic>();
            _meshGraphic.Owner = this;
            _meshGraphic.Atlas = _atlasTex;
            _meshGraphic.raycastTarget = false;
            _meshGraphic.maskable = false;
            _meshGraphic.SetVerticesDirty();
        }

        // ===========================
        // PUBLIC HIGH-IMPACT FX TRIGGERS
        // ===========================
        public void SetComboHeat(int comboLevel)
        {
            _targetHeat = comboLevel <= 1 ? 0f : Mathf.Clamp01((comboLevel - 1) * 0.34f);
            if (_targetHeat > _heatIntensity)
                _heatIntensity = Mathf.Max(_heatIntensity, _targetHeat);
        }

        public void CoolDownHeat()
        {
            _targetHeat = 0f;
        }

        public void EmitGemBurst(Vector2 pos, Color gemColor, int comboLevel, bool isBigSpecial)
        {
            if (_disposed) return;

            int sparkCount = Mathf.Clamp(7 + comboLevel * 4 + (isBigSpecial ? 8 : 0), 7, 26);
            Color hotCore = Color.Lerp(gemColor, Color.white, 0.72f);
            Color fieryEnd = comboLevel >= 2
                ? new Color(1f, 0.32f, 0.05f, 1f)
                : Color.Lerp(gemColor, new Color(1f, 0.78f, 0.25f, 1f), 0.45f);

            SpawnRing(pos, 26f, isBigSpecial ? 170f : (105f + comboLevel * 18f), 0.24f, hotCore, filledGlow: true);
            if (comboLevel >= 2 || isBigSpecial)
            {
                SpawnRing(pos, 32f, isBigSpecial ? 240f : (145f + comboLevel * 28f), 0.32f,
                    comboLevel >= 3 ? new Color(1f, 0.52f, 0.10f, 1f) : gemColor, filledGlow: false);
            }

            float speedBase = 240f + comboLevel * 75f + (isBigSpecial ? 140f : 0f);
            for (int i = 0; i < sparkCount; i++)
            {
                float angle = (6.283185f * i / sparkCount) + UnityEngine.Random.Range(-0.22f, 0.22f);
                float spd = speedBase * UnityEngine.Random.Range(0.45f, 1.35f);
                Vector2 vel = new Vector2(Mathf.Cos(angle) * spd, Mathf.Sin(angle) * spd + (comboLevel >= 2 ? 90f : 35f));

                bool isEmber = comboLevel >= 2 && (i & 3) == 0;
                Color cStart = isEmber ? new Color(1f, 0.96f, 0.62f, 1f) : hotCore;
                Color cEnd = isEmber ? new Color(1f, 0.18f, 0.02f, 1f) : fieryEnd;
                float size = isEmber ? UnityEngine.Random.Range(14f, 24f) : UnityEngine.Random.Range(10f, 20f);
                float life = UnityEngine.Random.Range(0.28f, 0.56f) + comboLevel * 0.04f;

                SpawnSpark(pos, vel, size, life, gravity: isEmber ? -240f : 520f, drag: 2.6f, stretch: isEmber ? 1.8f : 2.8f, cStart, cEnd);
            }
        }

        public void EmitPlasmaBeam(Vector2 centerPos, bool horizontal, float boardSpan, Color color)
        {
            if (_disposed) return;

            SpawnBeam(centerPos, horizontal, boardSpan, 56f, 0.28f, color);
            SpawnBeam(centerPos, horizontal, boardSpan, 20f, 0.22f, new Color(1f, 0.98f, 0.88f, 1f));

            const int samples = 14;
            float half = boardSpan * 0.46f;
            for (int i = 0; i < samples; i++)
            {
                float t = (i / (float)(samples - 1)) * 2f - 1f;
                Vector2 p = horizontal
                    ? new Vector2(centerPos.x + t * half, centerPos.y)
                    : new Vector2(centerPos.x, centerPos.y + t * half);

                float perp = UnityEngine.Random.Range(-320f, 320f);
                Vector2 vel = horizontal
                    ? new Vector2(t * 140f, perp)
                    : new Vector2(perp, t * 140f);
                SpawnSpark(p, vel, UnityEngine.Random.Range(11f, 18f), UnityEngine.Random.Range(0.24f, 0.44f),
                    gravity: 220f, drag: 3.0f, stretch: 3.2f, Color.white, color);
            }

            TriggerFlash(color, 0.16f);
        }

        public void EmitLightningArc(Vector2 from, Vector2 to, Color color, float thickness = 11f, float duration = 0.24f)
        {
            if (_disposed) return;

            Vector2 delta = to - from;
            float dist = delta.magnitude;
            if (dist < 4f) return;

            int segs = Mathf.Clamp(Mathf.RoundToInt(dist / 78f), 3, 7);
            Vector2 dir = delta / dist;
            Vector2 perp = new Vector2(-dir.y, dir.x);

            Vector2 prev = from;
            for (int i = 1; i <= segs; i++)
            {
                float u = i / (float)segs;
                Vector2 next = Vector2.Lerp(from, to, u);
                if (i < segs)
                    next += perp * UnityEngine.Random.Range(-28f, 28f);

                SpawnLightningSegment(prev, next, thickness * 1.9f, duration, color);
                SpawnLightningSegment(prev, next, thickness * 0.65f, duration * 0.85f, new Color(0.95f, 0.99f, 1f, 1f));
                prev = next;
            }

            SpawnRing(to, 20f, 130f, 0.22f, color, filledGlow: false);
            for (int k = 0; k < 6; k++)
            {
                float a = UnityEngine.Random.Range(0f, 6.283185f);
                float spd = UnityEngine.Random.Range(220f, 520f);
                SpawnSpark(to, new Vector2(Mathf.Cos(a) * spd, Mathf.Sin(a) * spd),
                    UnityEngine.Random.Range(10f, 16f), 0.28f, 120f, 3.5f, 3.6f, Color.white, color);
            }
        }

        public void EmitMegaBoardBlast(Vector2 epicenter, int intensityTier)
        {
            if (_disposed) return;

            float scale = 1f + Mathf.Clamp(intensityTier, 1, 5) * 0.22f;
            SpawnRing(epicenter, 48f, 520f * scale, 0.30f, new Color(1f, 0.98f, 0.86f, 1f), filledGlow: true);
            SpawnRing(epicenter, 60f, 760f * scale, 0.44f, new Color(1f, 0.44f, 0.08f, 1f), filledGlow: false);
            SpawnRing(epicenter, 90f, 960f * scale, 0.56f, new Color(0.32f, 0.90f, 1f, 1f), filledGlow: false);

            int burstSparks = Mathf.Clamp(32 + intensityTier * 14, 36, 86);
            for (int i = 0; i < burstSparks; i++)
            {
                float angle = (6.283185f * i / burstSparks) + UnityEngine.Random.Range(-0.12f, 0.12f);
                float spd = UnityEngine.Random.Range(320f, 960f) * scale * 0.85f;
                Vector2 vel = new Vector2(Mathf.Cos(angle) * spd, Mathf.Sin(angle) * spd);
                bool electric = (i % 3 == 0);
                Color cStart = electric ? new Color(0.88f, 0.98f, 1f, 1f) : new Color(1f, 0.96f, 0.58f, 1f);
                Color cEnd = electric ? new Color(0.24f, 0.72f, 1f, 1f) : new Color(1f, 0.18f, 0.04f, 1f);
                SpawnSpark(epicenter, vel, UnityEngine.Random.Range(14f, 26f), UnityEngine.Random.Range(0.38f, 0.74f),
                    gravity: electric ? 60f : 380f, drag: 2.1f, stretch: 3.4f, cStart, cEnd);
            }

            int boltCount = Mathf.Clamp(3 + intensityTier, 4, 8);
            for (int b = 0; b < boltCount; b++)
            {
                float a = (6.283185f * b / boltCount) + UnityEngine.Random.Range(-0.3f, 0.3f);
                float r = UnityEngine.Random.Range(240f, 440f);
                Vector2 end = epicenter + new Vector2(Mathf.Cos(a) * r, Mathf.Sin(a) * r);
                Color boltColor = (b & 1) == 0 ? new Color(0.35f, 0.92f, 1f, 1f) : new Color(1f, 0.78f, 0.22f, 1f);
                EmitLightningArc(epicenter, end, boltColor, thickness: 13f, duration: 0.28f);
            }

            TriggerFlash(intensityTier >= 3 ? new Color(1f, 0.86f, 0.52f, 1f) : new Color(1f, 0.95f, 0.82f, 1f),
                Mathf.Clamp(0.24f + intensityTier * 0.06f, 0.24f, 0.48f));
        }

        public void TriggerFlash(Color color, float alpha)
        {
            _flashColor = color;
            _flashAlpha = Mathf.Max(_flashAlpha, Mathf.Clamp01(alpha));
        }

        // ===========================
        // SINGLE CENTRALIZED 0-GC TICK
        // ===========================
        public void Tick(float dt)
        {
            if (_disposed) return;
            float clampedDt = Mathf.Min(dt, 0.05f);
            _clock += clampedDt;

            // 1. Flash decay
            if (_flashAlpha > 0.002f)
                _flashAlpha = Mathf.Max(0f, _flashAlpha - clampedDt * 2.4f);
            else
                _flashAlpha = 0f;

            // 2. Heat & ambient rising fire embers
            float heatSpeed = _targetHeat > _heatIntensity ? 6.5f : 1.6f;
            _heatIntensity = Mathf.MoveTowards(_heatIntensity, _targetHeat, clampedDt * heatSpeed);
            if (_heatIntensity > 0.01f)
            {
                _emberTimer -= clampedDt;
                float interval = Mathf.Lerp(0.08f, 0.018f, _heatIntensity);
                if (_emberTimer <= 0f)
                {
                    _emberTimer = interval;
                    Rect rect = _root.rect;
                    float hw = rect.width * 0.48f;
                    float hh = rect.height * 0.48f;
                    int edge = UnityEngine.Random.Range(0, 4);
                    Vector2 pos = edge switch
                    {
                        0 => new Vector2(UnityEngine.Random.Range(-hw, hw), -hh),
                        1 => new Vector2(UnityEngine.Random.Range(-hw, hw), hh),
                        2 => new Vector2(-hw, UnityEngine.Random.Range(-hh, hh)),
                        _ => new Vector2(hw, UnityEngine.Random.Range(-hh, hh))
                    };
                    Vector2 vel = new Vector2(UnityEngine.Random.Range(-70f, 70f), UnityEngine.Random.Range(140f, 340f));
                    SpawnSpark(pos, vel, UnityEngine.Random.Range(12f, 22f), UnityEngine.Random.Range(0.42f, 0.75f),
                        gravity: -180f, drag: 1.4f, stretch: 1.5f,
                        new Color(1f, 0.94f, 0.42f, 1f), new Color(1f, 0.16f, 0.02f, 1f));
                }
            }

            // 3. Update Sparks
            int activeSparks = 0;
            for (int i = 0; i < MaxSparks; i++)
            {
                if (!_sparks[i].Active) continue;
                ref var s = ref _sparks[i];
                s.Age += clampedDt;
                if (s.Age >= s.Life) { s.Active = false; continue; }

                activeSparks++;
                float u = s.Age / s.Life;
                float damp = Mathf.Max(0f, 1f - s.Drag * clampedDt);
                s.Vel.x *= damp;
                s.Vel.y = (s.Vel.y - s.Gravity * clampedDt) * damp;
                s.Pos.x += s.Vel.x * clampedDt;
                s.Pos.y += s.Vel.y * clampedDt;

                float spdSqr = s.Vel.x * s.Vel.x + s.Vel.y * s.Vel.y;
                float speed = spdSqr > 1f ? Mathf.Sqrt(spdSqr) : 0f;
                if (speed > 20f)
                {
                    float invSpd = 1f / speed;
                    s.CosA = s.Vel.x * invSpd;
                    s.SinA = s.Vel.y * invSpd;
                }

                float shrink = 1f - u * u;
                s.CurLen = s.Size * (1f + Mathf.Min(s.Stretch, speed * 0.0045f)) * (0.4f + 0.6f * shrink) * 0.5f;
                s.CurWid = s.Size * (0.45f + 0.55f * shrink) * 0.5f;

                Color c = Color.Lerp(s.StartColor, s.EndColor, u);
                c.a = u < 0.65f ? 1f : Mathf.Lerp(1f, 0f, (u - 0.65f) / 0.35f);
                s.CurColor = c;
            }
            ActiveSparkCount = activeSparks;

            // 4. Update Rings
            int activeRings = 0;
            for (int i = 0; i < MaxRings; i++)
            {
                if (!_rings[i].Active) continue;
                ref var r = ref _rings[i];
                r.Age += clampedDt;
                if (r.Age >= r.Life) { r.Active = false; continue; }

                activeRings++;
                float u = r.Age / r.Life;
                float inv = 1f - u;
                float ease = 1f - inv * inv * inv;
                r.CurHalfSize = Mathf.Lerp(r.StartSize, r.EndSize, ease) * 0.5f;
                Color c = r.Color;
                c.a = inv * (1f - u * 0.45f);
                r.CurColor = c;
            }
            ActiveRingCount = activeRings;

            // 5. Update Plasma Beams
            int activeBeams = 0;
            for (int i = 0; i < MaxBeams; i++)
            {
                if (!_beams[i].Active) continue;
                ref var b = ref _beams[i];
                b.Age += clampedDt;
                if (b.Age >= b.Life) { b.Active = false; continue; }

                activeBeams++;
                float u = b.Age / b.Life;
                float pulse = u < 0.22f ? Mathf.Lerp(0.35f, 1.25f, u / 0.22f) : Mathf.Lerp(1.25f, 0.08f, (u - 0.22f) / 0.78f);
                float halfThick = b.Thickness * pulse * 0.5f;
                float halfLen = b.Length * 0.5f;
                b.CurHalfW = b.Horizontal ? halfLen : halfThick;
                b.CurHalfH = b.Horizontal ? halfThick : halfLen;
                Color c = b.Color;
                c.a = u < 0.3f ? 1f : Mathf.Lerp(1f, 0f, (u - 0.3f) / 0.7f);
                b.CurColor = c;
            }
            ActiveBeamCount = activeBeams;

            // 6. Update Lightning
            int activeLightning = 0;
            for (int i = 0; i < MaxLightningSegs; i++)
            {
                if (!_lightning[i].Active) continue;
                ref var l = ref _lightning[i];
                l.Age += clampedDt;
                if (l.Age >= l.Life) { l.Active = false; continue; }

                activeLightning++;
                float u = l.Age / l.Life;
                float flicker = ((int)(_clock * 45f + i) & 1) == 0 ? 1f : 0.62f;
                Color c = l.Color;
                c.a = (1f - u) * flicker;
                l.CurColor = c;
            }
            ActiveLightningCount = activeLightning;

            bool hasContent = activeSparks > 0 || activeRings > 0 || activeBeams > 0 || activeLightning > 0 || _flashAlpha > 0f || _heatIntensity > 0.01f;
            if ((hasContent || _hadContentLastFrame) && _meshGraphic != null)
            {
                _hadContentLastFrame = hasContent;
                _meshGraphic.SetVerticesDirty();
            }
        }

        // ===========================
        // SINGLE-PASS MESH BUILDER (0 GC, 1 DRAW CALL)
        // ===========================
        private void PopulateMesh(VertexHelper vh)
        {
            Rect rect = _root.rect;
            float hw = rect.width * 0.5f;
            float hh = rect.height * 0.5f;

            // 1. Border Fire Aura Edges
            if (_heatIntensity > 0.01f)
            {
                float flicker = 0.78f + 0.22f * Mathf.Sin(_clock * 22f);
                Color fireCol = Color.Lerp(new Color(1f, 0.52f, 0.08f, 1f), new Color(1f, 0.20f, 0.06f, 1f), 0.5f + 0.5f * Mathf.Sin(_clock * 14f));
                fireCol.a = _heatIntensity * 0.72f * flicker;
                Color32 fc = fireCol;
                const float edgeHalf = 14f;
                AddAxisQuad(vh, 0f, -hh + edgeHalf, hw, edgeHalf, UvBeam, fc);
                AddAxisQuad(vh, 0f, hh - edgeHalf, hw, edgeHalf, UvBeam, fc);
                AddAxisQuad(vh, -hw + edgeHalf, 0f, edgeHalf, hh, UvBeam, fc);
                AddAxisQuad(vh, hw - edgeHalf, 0f, edgeHalf, hh, UvBeam, fc);
            }

            // 2. Impact Flash Overlay
            if (_flashAlpha > 0.002f)
            {
                Color32 fl = new Color(_flashColor.r, _flashColor.g, _flashColor.b, _flashAlpha);
                AddAxisQuad(vh, 0f, 0f, hw, hh, UvDot, fl);
            }

            // 3. Shockwave Rings & Fireball Glows
            for (int i = 0; i < MaxRings; i++)
            {
                if (!_rings[i].Active) continue;
                ref var r = ref _rings[i];
                AddAxisQuad(vh, r.Pos.x, r.Pos.y, r.CurHalfSize, r.CurHalfSize, r.FilledGlow ? UvDot : UvRing, r.CurColor);
            }

            // 4. Plasma Laser Beams
            for (int i = 0; i < MaxBeams; i++)
            {
                if (!_beams[i].Active) continue;
                ref var b = ref _beams[i];
                AddAxisQuad(vh, b.Pos.x, b.Pos.y, b.CurHalfW, b.CurHalfH, UvBeam, b.CurColor);
            }

            // 5. Jagged Lightning Segments
            for (int i = 0; i < MaxLightningSegs; i++)
            {
                if (!_lightning[i].Active) continue;
                ref var l = ref _lightning[i];
                AddRotatedQuad(vh, l.Mid.x, l.Mid.y, l.HalfLen, l.HalfThick, l.CosA, l.SinA, UvBeam, l.CurColor);
            }

            // 6. Sparks & Embers
            for (int i = 0; i < MaxSparks; i++)
            {
                if (!_sparks[i].Active) continue;
                ref var s = ref _sparks[i];
                AddRotatedQuad(vh, s.Pos.x, s.Pos.y, s.CurLen, s.CurWid, s.CosA, s.SinA, UvSpark, s.CurColor);
            }
        }

        private static void AddAxisQuad(VertexHelper vh, float cx, float cy, float hw, float hh, Rect uv, Color32 col)
        {
            int start = vh.currentVertCount;
            vh.AddVert(new Vector3(cx - hw, cy - hh, 0f), col, new Vector4(uv.xMin, uv.yMin, 0f, 0f));
            vh.AddVert(new Vector3(cx - hw, cy + hh, 0f), col, new Vector4(uv.xMin, uv.yMax, 0f, 0f));
            vh.AddVert(new Vector3(cx + hw, cy + hh, 0f), col, new Vector4(uv.xMax, uv.yMax, 0f, 0f));
            vh.AddVert(new Vector3(cx + hw, cy - hh, 0f), col, new Vector4(uv.xMax, uv.yMin, 0f, 0f));
            vh.AddTriangle(start, start + 1, start + 2);
            vh.AddTriangle(start + 2, start + 3, start);
        }

        private static void AddRotatedQuad(VertexHelper vh, float cx, float cy, float halfLen, float halfWid, float cosA, float sinA, Rect uv, Color32 col)
        {
            float dxL = cosA * halfLen;
            float dyL = sinA * halfLen;
            float dxW = -sinA * halfWid;
            float dyW = cosA * halfWid;

            int start = vh.currentVertCount;
            vh.AddVert(new Vector3(cx - dxL - dxW, cy - dyL - dyW, 0f), col, new Vector4(uv.xMin, uv.yMin, 0f, 0f));
            vh.AddVert(new Vector3(cx - dxL + dxW, cy - dyL + dyW, 0f), col, new Vector4(uv.xMin, uv.yMax, 0f, 0f));
            vh.AddVert(new Vector3(cx + dxL + dxW, cy + dyL + dyW, 0f), col, new Vector4(uv.xMax, uv.yMax, 0f, 0f));
            vh.AddVert(new Vector3(cx + dxL - dxW, cy + dyL - dyW, 0f), col, new Vector4(uv.xMax, uv.yMin, 0f, 0f));
            vh.AddTriangle(start, start + 1, start + 2);
            vh.AddTriangle(start + 2, start + 3, start);
        }

        // ===========================
        // RING-BUFFER SPAWNERS (0 ALLOC)
        // ===========================
        private void SpawnSpark(Vector2 pos, Vector2 vel, float size, float life, float gravity, float drag, float stretch, Color startCol, Color endCol)
        {
            int idx = _sparkCursor;
            _sparkCursor = (_sparkCursor + 1) % MaxSparks;
            ref var s = ref _sparks[idx];
            float spd = vel.magnitude;
            s.Active = true;
            s.Pos = pos;
            s.Vel = vel;
            s.Age = 0f;
            s.Life = Mathf.Max(0.05f, life);
            s.Size = size;
            s.Gravity = gravity;
            s.Drag = drag;
            s.Stretch = stretch;
            s.CosA = spd > 1f ? vel.x / spd : 1f;
            s.SinA = spd > 1f ? vel.y / spd : 0f;
            s.CurLen = size * 0.5f;
            s.CurWid = size * 0.5f;
            s.StartColor = startCol;
            s.EndColor = endCol;
            s.CurColor = startCol;
        }

        private void SpawnRing(Vector2 pos, float startSize, float endSize, float life, Color color, bool filledGlow)
        {
            int idx = _ringCursor;
            _ringCursor = (_ringCursor + 1) % MaxRings;
            ref var r = ref _rings[idx];
            r.Active = true;
            r.Pos = pos;
            r.Age = 0f;
            r.Life = Mathf.Max(0.05f, life);
            r.StartSize = startSize;
            r.EndSize = endSize;
            r.CurHalfSize = startSize * 0.5f;
            r.FilledGlow = filledGlow;
            r.Color = color;
            r.CurColor = color;
        }

        private void SpawnBeam(Vector2 pos, bool horizontal, float length, float thickness, float life, Color color)
        {
            int idx = _beamCursor;
            _beamCursor = (_beamCursor + 1) % MaxBeams;
            ref var b = ref _beams[idx];
            b.Active = true;
            b.Pos = pos;
            b.Age = 0f;
            b.Life = Mathf.Max(0.05f, life);
            b.Length = length;
            b.Thickness = thickness;
            b.Horizontal = horizontal;
            b.CurHalfW = horizontal ? length * 0.5f : thickness * 0.5f;
            b.CurHalfH = horizontal ? thickness * 0.5f : length * 0.5f;
            b.Color = color;
            b.CurColor = color;
        }

        private void SpawnLightningSegment(Vector2 a, Vector2 b, float thickness, float life, Color color)
        {
            int idx = _lightningCursor;
            _lightningCursor = (_lightningCursor + 1) % MaxLightningSegs;
            ref var l = ref _lightning[idx];
            Vector2 d = b - a;
            float len = d.magnitude;
            float inv = len > 0.001f ? 1f / len : 0f;

            l.Active = true;
            l.Mid = (a + b) * 0.5f;
            l.HalfLen = (len + thickness * 0.45f) * 0.5f;
            l.HalfThick = thickness * 0.5f;
            l.CosA = d.x * inv;
            l.SinA = d.y * inv;
            l.Age = 0f;
            l.Life = Mathf.Max(0.05f, life);
            l.Color = color;
            l.CurColor = color;
        }

        private void BuildSharedAtlas()
        {
            const int tile = 64;
            const int w = tile * 4;
            const int h = tile;

            _atlasTex = new Texture2D(w, h, TextureFormat.RGBA32, false)
            {
                name = "PuzzleComboFxAtlas",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };

            var pixels = new Color[w * h];
            float half = (tile - 1) * 0.5f;

            for (int y = 0; y < h; y++)
            {
                float ny = (y - half) / half;
                for (int x = 0; x < tile; x++)
                {
                    float nx = (x - half) / half;
                    float dist = Mathf.Sqrt(nx * nx + ny * ny);

                    float dotA = Mathf.Clamp01(1f - dist);
                    dotA *= dotA;
                    pixels[y * w + x] = new Color(1f, 1f, 1f, dotA);

                    float diamond = Mathf.Abs(nx) * 0.7f + Mathf.Abs(ny) * 1.25f;
                    float sparkA = Mathf.Pow(Mathf.Clamp01(1f - diamond), 1.35f);
                    pixels[y * w + tile + x] = new Color(1f, 1f, 1f, sparkA);

                    float ringDist = Mathf.Abs(dist - 0.78f);
                    float ringA = Mathf.Clamp01(1f - ringDist / 0.20f);
                    ringA *= ringA;
                    pixels[y * w + tile * 2 + x] = new Color(1f, 1f, 1f, ringA);

                    float edgeFadeX = Mathf.Clamp01((1f - Mathf.Abs(nx)) * 4.5f);
                    float coreY = Mathf.Clamp01(1f - Mathf.Abs(ny));
                    pixels[y * w + tile * 3 + x] = new Color(1f, 1f, 1f, edgeFadeX * coreY * coreY);
                }
            }

            _atlasTex.SetPixels(pixels);
            _atlasTex.Apply(false, makeNoLongerReadable: true);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            if (_meshGraphic != null)
            {
                _meshGraphic.Owner = null;
                _meshGraphic.Atlas = null;
            }
            if (_atlasTex != null)
            {
                if (Application.isPlaying) UnityEngine.Object.Destroy(_atlasTex);
                else UnityEngine.Object.DestroyImmediate(_atlasTex);
                _atlasTex = null;
            }
        }
    }
}
