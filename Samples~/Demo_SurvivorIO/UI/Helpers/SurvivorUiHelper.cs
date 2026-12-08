using UnityEngine;
using UnityEngine.UI;

namespace GameCore.Demo.SurvivorIO
{
    internal static class SurvivorUiHelpers
    {
        private static Font _cachedFont;
        private static Sprite _whiteSprite;

        public static Font GetFont()
        {
            if (_cachedFont == null)
            {
                _cachedFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
                if (_cachedFont == null)
                    _cachedFont = Resources.GetBuiltinResource<Font>("Arial.ttf");
            }
            return _cachedFont;
        }

        /// <summary>
        /// Unity's Image.Type.Filled requires a non-null Sprite to visually fill.
        /// Provides a cached white Sprite when no authored Sprite is supplied.
        /// </summary>
        public static Sprite GetFillSprite()
        {
            if (_whiteSprite == null)
            {
                var tex = Texture2D.whiteTexture;
                _whiteSprite = Sprite.Create(tex, new Rect(0f, 0f, tex.width, tex.height), new Vector2(0.5f, 0.5f));
                _whiteSprite.name = "Survivor_WhiteFillSprite";
            }
            return _whiteSprite;
        }

        public static RectTransform EnsureStretchRect(GameObject go)
        {
            var r = go.GetComponent<RectTransform>();
            if (r == null) r = go.AddComponent<RectTransform>();
            r.anchorMin = Vector2.zero;
            r.anchorMax = Vector2.one;
            r.offsetMin = Vector2.zero;
            r.offsetMax = Vector2.zero;
            return r;
        }

        public static Image CreatePanel(Transform parent, string name, Color color, Vector2 anchorMin, Vector2 anchorMax, Vector2 pivot, Vector2 pos, Vector2 size, Sprite sprite = null, bool raycast = true)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var img = go.AddComponent<Image>();
            img.color = color;
            img.raycastTarget = raycast;
            if (sprite != null)
            {
                img.sprite = sprite;
                img.type = Image.Type.Sliced;
            }
            var r = go.GetComponent<RectTransform>();
            r.anchorMin = anchorMin;
            r.anchorMax = anchorMax;
            r.pivot = pivot;
            r.anchoredPosition = pos;
            r.sizeDelta = size;
            return img;
        }

        public static Text CreateLabel(Transform parent, string name, string initialText, int size, TextAnchor align, Color color, Vector2 anchorMin, Vector2 anchorMax, Vector2 pivot, Vector2 pos, Vector2 dims, FontStyle style = FontStyle.Normal)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var t = go.AddComponent<Text>();
            t.font = GetFont();
            t.fontSize = size;
            t.fontStyle = style;
            t.alignment = align;
            t.color = color;
            t.text = initialText;
            t.raycastTarget = false;
            t.horizontalOverflow = HorizontalWrapMode.Wrap;
            t.verticalOverflow = VerticalWrapMode.Overflow;

            var r = go.GetComponent<RectTransform>();
            r.anchorMin = anchorMin;
            r.anchorMax = anchorMax;
            r.pivot = pivot;
            r.anchoredPosition = pos;
            r.sizeDelta = dims;
            return t;
        }

        public static Button CreateButton(Transform parent, string name, string label, Color bgColor, Color textColor, Vector2 anchor, Vector2 pos, Vector2 size, out Text labelText, Sprite sprite = null, int fontSize = 20)
        {
            var img = CreatePanel(parent, name, bgColor, anchor, anchor, new Vector2(0.5f, 0.5f), pos, size, sprite, raycast: true);
            var btn = img.gameObject.AddComponent<Button>();
            var colors = btn.colors;
            colors.highlightedColor = Color.Lerp(bgColor, Color.white, 0.2f);
            colors.pressedColor = Color.Lerp(bgColor, Color.black, 0.2f);
            colors.disabledColor = new Color(0.32f, 0.34f, 0.38f, 0.7f);
            btn.colors = colors;

            labelText = CreateLabel(img.transform, "Label", label, fontSize, TextAnchor.MiddleCenter, textColor, Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero, FontStyle.Bold);
            return btn;
        }

        public static Slider CreateSlider(Transform parent, string name, Vector2 pos, Vector2 size, Color fillColor)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var rect = go.AddComponent<RectTransform>();
            rect.anchorMin = new Vector2(0.5f, 0.5f);
            rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = pos;
            rect.sizeDelta = size;

            CreatePanel(go.transform, "Background", new Color(0.12f, 0.14f, 0.18f, 1f), Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero, null, raycast: false);
            var fillArea = new GameObject("FillArea");
            fillArea.transform.SetParent(go.transform, false);
            EnsureStretchRect(fillArea);

            var fillImg = CreatePanel(fillArea.transform, "Fill", fillColor, Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), Vector2.zero, Vector2.zero, null, raycast: false);

            var handleArea = new GameObject("HandleArea");
            handleArea.transform.SetParent(go.transform, false);
            EnsureStretchRect(handleArea);
            var handleImg = CreatePanel(handleArea.transform, "Handle", Color.white, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(18f, size.y + 8f), null, raycast: true);

            var slider = go.AddComponent<Slider>();
            slider.minValue = 0f;
            slider.maxValue = 1f;
            slider.value = 0.8f;
            slider.targetGraphic = handleImg;
            slider.fillRect = fillImg.rectTransform;
            slider.handleRect = handleImg.rectTransform;
            slider.direction = Slider.Direction.LeftToRight;
            return slider;
        }

        public static string FormatTime(float seconds)
        {
            int total = Mathf.Max(0, Mathf.FloorToInt(seconds));
            int mins = total / 60;
            int secs = total % 60;
            return $"{mins:00}:{secs:00}";
        }
    }

    /// <summary>
    /// Zero-GC pre-cached damage number strings for floating combat text.
    /// </summary>
    internal static class SurvivorDamageStringCache
    {
        private const int MaxCached = 1000;
        private static readonly string[] Normal = new string[MaxCached];
        private static readonly string[] Crit = new string[MaxCached];
        private static readonly string[] Heal = new string[MaxCached];
        private static readonly string[] PlayerHit = new string[MaxCached];
        private static bool _initialized;

        private static void EnsureInit()
        {
            if (_initialized) return;
            _initialized = true;
            for (int i = 0; i < MaxCached; i++)
            {
                string s = i.ToString();
                Normal[i] = s;
                Crit[i] = s + "!";
                Heal[i] = "+" + s;
                PlayerHit[i] = "-" + s;
            }
        }

        public static string Get(int value, bool isCrit, bool isPlayerHit, bool isHeal)
        {
            EnsureInit();
            int clamped = Mathf.Clamp(value, 0, MaxCached - 1);
            if (isHeal) return Heal[clamped];
            if (isPlayerHit) return PlayerHit[clamped];
            if (isCrit) return Crit[clamped];
            return value >= MaxCached ? "999+" : Normal[clamped];
        }
    }
}
