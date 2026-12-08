using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.UI;

namespace GameCore.Demo.SurvivorIO
{
    public sealed class SurvivorBannerModel
    {
        public readonly string Title;
        public readonly string Body;
        public SurvivorBannerModel(string title, string body) { Title = title; Body = body; }
    }

    public sealed class SurvivorBannerPopupPresenter : UIPresenterBase<SurvivorBannerPopupView, SurvivorBannerModel>
    {
        private readonly IUIService _ui;
        public SurvivorBannerPopupPresenter(IUIService ui) => _ui = ui;

        protected override UniTask OnOpenAsync(SurvivorBannerModel model, CancellationToken ct)
        {
            if (model != null) View.Render(model.Title, model.Body);
            View.OnDismissClicked += HandleDismiss;
            return UniTask.CompletedTask;
        }

        protected override void OnClose()
        {
            if (View != null) View.OnDismissClicked -= HandleDismiss;
        }

        private void HandleDismiss() => _ui.Close<SurvivorBannerPopupView>();
    }
}
