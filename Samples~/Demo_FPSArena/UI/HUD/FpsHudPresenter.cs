using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using GameCore.UI;
using UnityEngine;

namespace GameCore.Demo.FPSArena
{
    public sealed class FpsHudPresenter : UIPresenterBase<FpsHudView, object>, IUnscaledTickable
    {
        private readonly FpsMatchState _state;
        private readonly IEventBus _bus;
        private readonly TickRunner _tickRunner;

        private float _hitmarkerTimer;
        private float _hitmarkerDuration = 0.14f;
        private bool _hitmarkerHeadshot;
        private float _damageFlashAlpha;

        public FpsHudPresenter(FpsMatchState state, IEventBus bus = null, TickRunner tickRunner = null)
        {
            _state = state;
            _bus = bus;
            _tickRunner = tickRunner;
        }

        protected override UniTask OnOpenAsync(object model, CancellationToken ct)
        {
            void RefreshScore() => View.RenderScoreAndTimer(_state.PlayerScore.Value, _state.BotScore.Value, _state.RoundTimerSeconds.Value);
            void RefreshVitals() => View.RenderVitals(_state.PlayerHp.Value, _state.PlayerArmor.Value, _state.Credits.Value);
            void RefreshWeapon() => View.RenderWeapon(_state.ActiveWeapon.Value, _state.ActiveWeaponId.Value, _state.Ammo.Value, _state.ReserveAmmo.Value, _state.IsReloading.Value, _state.ReloadProgress.Value);

            Subscriptions.Add(_state.PhaseBanner.Subscribe(View.RenderBanner, invokeImmediately: true));
            Subscriptions.Add(_state.PlayerScore.Subscribe(_ => RefreshScore(), invokeImmediately: true));
            Subscriptions.Add(_state.BotScore.Subscribe(_ => RefreshScore()));
            Subscriptions.Add(_state.RoundTimerSeconds.Subscribe(_ => RefreshScore()));

            Subscriptions.Add(_state.PlayerHp.Subscribe(_ => RefreshVitals(), invokeImmediately: true));
            Subscriptions.Add(_state.PlayerArmor.Subscribe(_ => RefreshVitals()));
            Subscriptions.Add(_state.Credits.Subscribe(_ => RefreshVitals()));

            Subscriptions.Add(_state.ActiveWeapon.Subscribe(_ => RefreshWeapon(), invokeImmediately: true));
            Subscriptions.Add(_state.ActiveWeaponId.Subscribe(_ => RefreshWeapon()));
            Subscriptions.Add(_state.Ammo.Subscribe(_ => RefreshWeapon()));
            Subscriptions.Add(_state.ReserveAmmo.Subscribe(_ => RefreshWeapon()));
            Subscriptions.Add(_state.IsReloading.Subscribe(_ => RefreshWeapon()));
            Subscriptions.Add(_state.ReloadProgress.Subscribe(_ => RefreshWeapon()));

            Subscriptions.Add(_state.CrosshairSpread.Subscribe(View.RenderCrosshair, invokeImmediately: true));
            Subscriptions.Add(_state.KillFeed.Subscribe(_ => View.RenderKillFeed(_state.KillFeed)));
            View.RenderKillFeed(_state.KillFeed);

            if (_bus != null)
            {
                Subscriptions.Add(_bus.Subscribe<FpsHitConfirmEvent>(evt =>
                {
                    _hitmarkerHeadshot = evt.IsHeadshot;
                    _hitmarkerDuration = evt.IsHeadshot ? 0.24f : 0.14f;
                    _hitmarkerTimer = _hitmarkerDuration;
                }));

                Subscriptions.Add(_bus.Subscribe<FpsPlayerDamagedEvent>(_ =>
                {
                    _damageFlashAlpha = 1f;
                }));
            }

            _tickRunner?.Register(this);
            return UniTask.CompletedTask;
        }

        public void UnscaledTick(float dt)
        {
            if (View == null) return;

            if (_hitmarkerTimer > 0f)
            {
                _hitmarkerTimer = Mathf.Max(0f, _hitmarkerTimer - dt);
                float alpha = _hitmarkerDuration > 0f ? _hitmarkerTimer / _hitmarkerDuration : 0f;
                float scale = _hitmarkerHeadshot ? Mathf.Lerp(1.05f, 1.45f, alpha) : Mathf.Lerp(0.95f, 1.2f, alpha);
                View.RenderHitmarker(alpha, _hitmarkerHeadshot, scale);
            }
            else
            {
                View.RenderHitmarker(0f, false, 1f);
            }

            if (_damageFlashAlpha > 0f)
            {
                _damageFlashAlpha = Mathf.Max(0f, _damageFlashAlpha - dt * 2.8f);
                View.RenderDamageVignette(_damageFlashAlpha);
            }

            View.RenderRadar(_state.PlayerWorldPos, _state.PlayerYawDeg, _state.ActiveBotCount, _state.BotWorldPositions, _state.BotAliveFlags);
        }

        protected override void OnClose()
        {
            _tickRunner?.Unregister(this);
        }
    }
}
