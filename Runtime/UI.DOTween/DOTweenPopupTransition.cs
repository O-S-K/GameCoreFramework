#if GAMECORE_DOTWEEN
using System.Threading;
using Cysharp.Threading.Tasks;
using DG.Tweening;
using GameCore.Abstractions;
using UnityEngine;

namespace GameCore.UI.DOTweenAdapter
{
    /// <summary>
    /// Optional DOTween popup scale+fade transition. Enable by adding Scripting Define Symbol 'GAMECORE_DOTWEEN'.
    /// </summary>
    public sealed class DOTweenPopupTransition : IUITransition
    {
        private readonly float _duration;

        public DOTweenPopupTransition(float duration = 0.25f)
        {
            _duration = duration;
        }

        public async UniTask PlayShowAsync(GameObject viewObject, CancellationToken ct)
        {
            if (viewObject == null) return;
            var tr = viewObject.transform;
            var group = viewObject.GetComponent<CanvasGroup>();
            if (group == null) group = viewObject.AddComponent<CanvasGroup>();

            tr.DOKill();
            group.DOKill();

            tr.localScale = Vector3.one * 0.85f;
            group.alpha = 0f;

            var seq = DOTween.Sequence()
                .SetUpdate(true)
                .Join(tr.DOScale(1f, _duration).SetEase(Ease.OutBack))
                .Join(group.DOFade(1f, _duration));

            await seq.AsyncWaitForCompletion().AsUniTask().AttachExternalCancellation(ct);
        }

        public async UniTask PlayHideAsync(GameObject viewObject, CancellationToken ct)
        {
            if (viewObject == null) return;
            var tr = viewObject.transform;
            var group = viewObject.GetComponent<CanvasGroup>();
            if (group == null) group = viewObject.AddComponent<CanvasGroup>();

            tr.DOKill();
            group.DOKill();

            var seq = DOTween.Sequence()
                .SetUpdate(true)
                .Join(tr.DOScale(0.9f, _duration * 0.8f).SetEase(Ease.InQuad))
                .Join(group.DOFade(0f, _duration * 0.8f));

            await seq.AsyncWaitForCompletion().AsUniTask().AttachExternalCancellation(ct);
        }
    }
}
#endif
