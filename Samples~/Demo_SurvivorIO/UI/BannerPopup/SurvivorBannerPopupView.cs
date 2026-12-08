using System;
using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using GameCore.UI;
using UnityEngine;
using UnityEngine.UI;

namespace GameCore.Demo.SurvivorIO
{
    public sealed class SurvivorBannerPopupView : UIViewBase
    {
        [SerializeField] private Text _titleText;
        [SerializeField] private Text _text;
        [SerializeField] private Button _okBtn;
        public event Action OnDismissClicked;

        private bool _listenersBound;

        private void Awake() => BindListeners();

        private void BindListeners()
        {
            if (_listenersBound || _okBtn == null) return;
            _okBtn.onClick.AddListener(() => OnDismissClicked?.Invoke());
            _listenersBound = true;
        }

        public void BuildProceduralLayout() => BuildProceduralLayout(null);

        public void BuildProceduralLayout(Sprite panelSprite)
        {
            var rect = gameObject.GetComponent<RectTransform>();
            if (rect == null) rect = gameObject.AddComponent<RectTransform>();
            rect.anchorMin = new Vector2(0.5f, 0.5f);
            rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.sizeDelta = new Vector2(620f, 250f);

            var bg = gameObject.GetComponent<Image>();
            if (bg == null) bg = gameObject.AddComponent<Image>();
            bg.color = new Color(0.36f, 0.05f, 0.10f, 0.96f);
            if (panelSprite != null) { bg.sprite = panelSprite; bg.type = Image.Type.Sliced; }

            SurvivorUiHelpers.CreatePanel(transform, "TopStripe", new Color(1f, 0.24f, 0.26f, 1f), new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), Vector2.zero, new Vector2(0f, 10f), null, raycast: false);
            _titleText = SurvivorUiHelpers.CreateLabel(transform, "Title", "BOSS WARNING!", 30, TextAnchor.MiddleCenter, new Color(1f, 0.88f, 0.24f), new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -24f), new Vector2(-40f, 44f), FontStyle.Bold);
            _text = SurvivorUiHelpers.CreateLabel(transform, "Text", "", 20, TextAnchor.MiddleCenter, Color.white, Vector2.zero, Vector2.one, new Vector2(0.5f, 0.5f), new Vector2(0f, 4f), new Vector2(-48f, -120f));
            _okBtn = SurvivorUiHelpers.CreateButton(transform, "OkBtn", "FIGHT!", new Color(0.96f, 0.72f, 0.14f, 1f), Color.black, new Vector2(0.5f, 0f), new Vector2(0f, 42f), new Vector2(200f, 48f), out _, panelSprite, 22);

            BindListeners();
        }

        public void Render(string title, string body)
        {
            if (_titleText != null) _titleText.text = title;
            if (_text != null) _text.text = _titleText != null ? body : $"{title}\n\n{body}";
        }
    }
}
