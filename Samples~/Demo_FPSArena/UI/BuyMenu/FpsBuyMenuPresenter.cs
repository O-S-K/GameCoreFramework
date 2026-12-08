using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.UI;

namespace GameCore.Demo.FPSArena
{
    public sealed class FpsBuyMenuPresenter : UIPresenterBase<FpsBuyMenuView, object>
    {
        private readonly FpsMatchState _state;
        private readonly IConfigRepository<string, WeaponConfig> _weapons;
        private readonly FpsCombatSystem _combat;
        private readonly IUIService _ui;
        private string _lastFeedback = "Earn Credits from kills (+100 bonus for Headshots).";

        public FpsBuyMenuPresenter(FpsMatchState state, IConfigRepository<string, WeaponConfig> weapons, FpsCombatSystem combat, IUIService ui)
        {
            _state = state;
            _weapons = weapons;
            _combat = combat;
            _ui = ui;
        }

        protected override UniTask OnOpenAsync(object model, CancellationToken ct)
        {
            View.WeaponBuyClicked += OnBuyWeapon;
            View.ArmorBuyClicked += OnBuyArmor;
            View.CloseClicked += OnCloseClicked;

            Subscriptions.Add(_state.Credits.Subscribe(_ => Refresh(), invokeImmediately: true));
            Subscriptions.Add(_state.PlayerArmor.Subscribe(_ => Refresh()));
            Subscriptions.Add(_state.ActiveWeaponId.Subscribe(_ => Refresh()));
            return UniTask.CompletedTask;
        }

        protected override void OnClose()
        {
            if (View != null)
            {
                View.WeaponBuyClicked -= OnBuyWeapon;
                View.ArmorBuyClicked -= OnBuyArmor;
                View.CloseClicked -= OnCloseClicked;
            }
            _combat.NotifyBuyMenuClosed();
        }

        private void OnBuyWeapon(string id)
        {
            _lastFeedback = _combat.TryBuyOrEquipWeapon(id)
                ? $"Purchased & equipped {id.ToUpperInvariant()} with full reserve ammo!"
                : "Not enough Credits for that weapon.";
            Refresh();
        }

        private void OnBuyArmor()
        {
            _lastFeedback = _combat.TryBuyArmor()
                ? "Tactical Armor reinforced (+50 AP)!"
                : "Armor already full or insufficient Credits (200 Cr needed).";
            Refresh();
        }

        private void OnCloseClicked() => _ui.Close<FpsBuyMenuView>();

        private void Refresh()
        {
            View?.RenderShop(_weapons, _state.Credits.Value, _state.PlayerArmor.Value, _state.ActiveWeaponId.Value, _lastFeedback);
        }
    }
}
