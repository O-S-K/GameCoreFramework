using UnityEngine;
using UnityEngine.UI;

namespace GameCore.Demo.MatchPuzzle
{
    internal static class PuzzleUiHelper
    {
        public static Font LoadFont()
        {
            var f = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            if (f == null) f = Resources.GetBuiltinResource<Font>("Arial.ttf");
            return f;
        }

        public static RectTransform EnsureRectTransform(GameObject go)
        {
            var rt = go.GetComponent<RectTransform>();
            if (rt == null) rt = go.AddComponent<RectTransform>();
            return rt;
        }

        public static void StretchFull(RectTransform rt, float padX = 0f, float padY = 0f)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = new Vector2(padX, padY);
            rt.offsetMax = new Vector2(-padX, -padY);
        }

        public static Image ApplyPanelStyle(Image img, Sprite panelSprite, Color tint)
        {
            img.color = tint;
            if (panelSprite != null)
            {
                img.sprite = panelSprite;
                img.type = panelSprite.border != Vector4.zero ? Image.Type.Sliced : Image.Type.Simple;
            }
            return img;
        }

        public static Text CreateText(
            Transform parent, string name, Font font, int fontSize,
            string content, Color color, TextAnchor alignment = TextAnchor.MiddleCenter,
            FontStyle style = FontStyle.Normal)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var txt = go.AddComponent<Text>();
            txt.font = font;
            txt.fontSize = fontSize;
            txt.fontStyle = style;
            txt.alignment = alignment;
            txt.color = color;
            txt.text = content;
            txt.raycastTarget = false;
            return txt;
        }

        public static Button CreateStyledButton(
            Transform parent, string name, Font font, string label, int fontSize,
            Vector2 pos, Vector2 size, Color bgColor, Sprite panelSprite, out Text labelText)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var img = go.AddComponent<Image>();
            ApplyPanelStyle(img, panelSprite, bgColor);
            var btn = go.AddComponent<Button>();
            btn.targetGraphic = img;

            var rt = EnsureRectTransform(go);
            rt.anchoredPosition = pos;
            rt.sizeDelta = size;

            labelText = CreateText(go.transform, "Label", font, fontSize, label, Color.white, TextAnchor.MiddleCenter, FontStyle.Bold);
            StretchFull(labelText.rectTransform, 6f, 4f);
            return btn;
        }
    }
}
