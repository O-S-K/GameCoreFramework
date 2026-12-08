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
    /// <summary>
    /// Pooled floating combo / score banner spawned over match centroids.
    /// </summary>
    public sealed class PuzzleFloatingBanner : MonoBehaviour, IPoolable
    {
        [SerializeField] private Text _text;
        [SerializeField] private CanvasGroup _canvasGroup;

        private CancellationTokenSource _animCts;

        public void BuildProceduralBanner()
        {
            var rt = PuzzleUiHelper.EnsureRectTransform(gameObject);
            rt.sizeDelta = new Vector2(420f, 56f);

            _canvasGroup = gameObject.GetComponent<CanvasGroup>();
            if (_canvasGroup == null) _canvasGroup = gameObject.AddComponent<CanvasGroup>();
            _canvasGroup.blocksRaycasts = false;
            _canvasGroup.interactable = false;

            var font = PuzzleUiHelper.LoadFont();
            _text = PuzzleUiHelper.CreateText(transform, "BannerText", font, 28, "+100", Color.yellow, TextAnchor.MiddleCenter, FontStyle.Bold);
            PuzzleUiHelper.StretchFull(_text.rectTransform);

            var shadow = _text.gameObject.AddComponent<Shadow>();
            shadow.effectColor = new Color(0f, 0f, 0f, 0.85f);
            shadow.effectDistance = new Vector2(2f, -2f);
        }

        public void Play(Vector2 anchoredPos, string message, Color color)
        {
            CancelAnim();
            if (_text == null) _text = GetComponentInChildren<Text>();
            if (_canvasGroup == null) _canvasGroup = GetComponent<CanvasGroup>();
            if (_canvasGroup == null) _canvasGroup = gameObject.AddComponent<CanvasGroup>();

            var rt = PuzzleUiHelper.EnsureRectTransform(gameObject);
            rt.anchoredPosition = anchoredPos;
            rt.localScale = Vector3.one * 0.7f;

            if (_text != null)
            {
                _text.text = message;
                _text.color = color;
            }
            _canvasGroup.alpha = 1f;

            _animCts = new CancellationTokenSource();
            AnimateFloatAsync(rt, anchoredPos, _animCts.Token).Forget();
        }

        private async UniTaskVoid AnimateFloatAsync(RectTransform rt, Vector2 startPos, CancellationToken ct)
        {
            const float duration = 0.62f;
            float elapsed = 0f;
            try
            {
                while (elapsed < duration)
                {
                    ct.ThrowIfCancellationRequested();
                    elapsed += Time.unscaledDeltaTime;
                    float t = Mathf.Clamp01(elapsed / duration);
                    float easeOut = 1f - (1f - t) * (1f - t);
                    rt.anchoredPosition = startPos + new Vector2(0f, 72f * easeOut);
                    float scale = t < 0.25f ? Mathf.Lerp(0.7f, 1.15f, t / 0.25f) : Mathf.Lerp(1.15f, 1.0f, (t - 0.25f) / 0.75f);
                    rt.localScale = Vector3.one * scale;
                    if (_canvasGroup != null)
                        _canvasGroup.alpha = t > 0.55f ? Mathf.Lerp(1f, 0f, (t - 0.55f) / 0.45f) : 1f;
                    await UniTask.Yield(PlayerLoopTiming.Update, ct);
                }
            }
            catch (OperationCanceledException) { }
        }

        public void OnSpawned() { }

        public void OnDespawned()
        {
            CancelAnim();
            if (_canvasGroup != null) _canvasGroup.alpha = 0f;
        }

        private void OnDestroy() => CancelAnim();

        private void CancelAnim()
        {
            if (_animCts != null)
            {
                _animCts.Cancel();
                _animCts.Dispose();
                _animCts = null;
            }
        }
    }
}
