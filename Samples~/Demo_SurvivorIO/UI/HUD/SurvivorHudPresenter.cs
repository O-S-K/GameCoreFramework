using System.Collections.Generic;
using System.Threading;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Kernel;
using GameCore.UI;
using UnityEngine;

namespace GameCore.Demo.SurvivorIO
{
    public sealed class SurvivorHudPresenter : UIPresenterBase<SurvivorHudView, object>
    {
        private const string GroupDamageNumbers = "Survivor_DmgNums";

        private readonly SurvivorRunState _state;
        private readonly SurvivorSimulationSystem _sim;
        private readonly IEventBus _bus;
        private readonly IPrefabPoolService _pool;

        private readonly SwapBackList<SurvivorDamageNumberItem> _activeNumbers = new(64);
        private SurvivorDamageNumberItem _dmgPrefab;
        private int _lastDisplayedSec = -1;
        private bool _bossDirty;

        public SurvivorHudPresenter(SurvivorRunState state, SurvivorSimulationSystem sim = null, IEventBus bus = null, IPrefabPoolService pool = null)
        {
            _state = state;
            _sim = sim;
            _bus = bus;
            _pool = pool;
        }

        protected override UniTask OnOpenAsync(object model, CancellationToken ct)
        {
            void FlushMain() => View.RenderHud(
                _state.Hp.Value, _state.MaxHp.Value,
                _state.Level.Value, _state.Xp.Value, _state.XpToNext.Value,
                _state.Kills.Value, _state.Wave.Value,
                _state.MetaSave.BestKills, _state.MetaSave.TotalGold);

            // Uses GameCoreFramework's UIPresenterBase.MarkDirty / ConsumeDirty for coalesced ~12Hz HUD updates!
            Subscriptions.Add(_state.Hp.Subscribe(_ => MarkDirty(immediate: true), invokeImmediately: true));
            Subscriptions.Add(_state.MaxHp.Subscribe(_ => MarkDirty(immediate: true)));
            Subscriptions.Add(_state.Level.Subscribe(_ => MarkDirty(immediate: true)));
            Subscriptions.Add(_state.Wave.Subscribe(_ => MarkDirty(immediate: true)));
            Subscriptions.Add(_state.Xp.Subscribe(_ => MarkDirty()));
            Subscriptions.Add(_state.XpToNext.Subscribe(_ => MarkDirty(immediate: true)));
            Subscriptions.Add(_state.Kills.Subscribe(_ => MarkDirty()));
            Subscriptions.Add(_state.MetaRevision.Subscribe(_ => MarkDirty()));
            FlushMain();

            Subscriptions.Add(_state.ElapsedSeconds.Subscribe(sec =>
            {
                int whole = Mathf.FloorToInt(sec);
                if (whole != _lastDisplayedSec)
                {
                    _lastDisplayedSec = whole;
                    View.RenderTimer(sec);
                }
            }, invokeImmediately: true));

            Subscriptions.Add(_state.BossActive.Subscribe(_ =>
            {
                _bossDirty = false;
                View.RenderBoss(_state.BossActive.Value, _state.BossName.Value, _state.BossHp.Value, _state.BossMaxHp.Value);
            }, invokeImmediately: true));
            Subscriptions.Add(_state.BossHp.Subscribe(_ => _bossDirty = true));
            Subscriptions.Add(_state.BossMaxHp.Subscribe(_ => _bossDirty = true));
            Subscriptions.Add(_state.BossName.Subscribe(_ => _bossDirty = true));

            Subscriptions.Add(_state.WeaponRevision.Subscribe(_ => View.RenderWeapons(_state), invokeImmediately: true));

            View.OnPauseClicked += HandleOpenPause;
            View.OnTalentShopClicked += HandleOpenPause;

            if (_pool != null && View.DamageNumberContainer != null)
            {
                EnsureDamagePrefab();
                _pool.RegisterSceneBoundGroup(GroupDamageNumbers);
                _pool.Prewarm(_dmgPrefab.gameObject, 24, GroupDamageNumbers, maxSize: 64, PoolLimitMode.RecycleOldest);
            }

            if (_bus != null)
                Subscriptions.Add(_bus.Subscribe<SurvivorDamageDealtEvent>(HandleDamageDealt));

            if (_sim != null)
                _sim.OnAfterCameraLateTick += HandleAfterCameraLateTick;

            return UniTask.CompletedTask;
        }

        protected override void OnClose()
        {
            if (View != null)
            {
                View.OnPauseClicked -= HandleOpenPause;
                View.OnTalentShopClicked -= HandleOpenPause;
            }
            if (_sim != null)
                _sim.OnAfterCameraLateTick -= HandleAfterCameraLateTick;

            ClearActiveDamageNumbers();
        }

        private void HandleOpenPause()
        {
            _sim?.OpenPauseTalentShop();
        }

        private void HandleDamageDealt(SurvivorDamageDealtEvent evt)
        {
            if (_pool == null || _dmgPrefab == null || View == null || View.DamageNumberContainer == null) return;

            var item = _pool.Spawn(_dmgPrefab, Vector3.zero, Quaternion.identity, View.DamageNumberContainer, GroupDamageNumbers, 64, PoolLimitMode.RecycleOldest);
            if (item == null) return;

            item.Setup(evt.WorldPosition, evt.Amount, evt.IsCrit, evt.IsPlayerHit, evt.IsHeal);
            _activeNumbers.Add(item);
        }

        private void HandleAfterCameraLateTick(float dt)
        {
            if (View == null || _sim == null) return;

            if (ConsumeDirty(dt, 0.08f))
            {
                View.RenderHud(
                    _state.Hp.Value, _state.MaxHp.Value,
                    _state.Level.Value, _state.Xp.Value, _state.XpToNext.Value,
                    _state.Kills.Value, _state.Wave.Value,
                    _state.MetaSave.BestKills, _state.MetaSave.TotalGold);
            }
            if (_bossDirty)
            {
                _bossDirty = false;
                View.RenderBoss(_state.BossActive.Value, _state.BossName.Value, _state.BossHp.Value, _state.BossMaxHp.Value);
            }

            Camera cam = _sim.TopDownCamera;
            if (cam == null) cam = Camera.main;
            View.UpdateHeroWorldHpBar(cam, _sim.PlayerTransform);

            if (_activeNumbers.Count == 0 || cam == null) return;

            for (int i = _activeNumbers.Count - 1; i >= 0; i--)
            {
                var item = _activeNumbers[i];
                if (item == null || !item.gameObject.activeInHierarchy)
                {
                    _activeNumbers.RemoveAt(i);
                    continue;
                }

                item.Elapsed += dt;
                if (item.Elapsed >= item.Duration)
                {
                    _activeNumbers.RemoveAt(i);
                    _pool.Despawn(item);
                    continue;
                }

                float t = Mathf.Clamp01(item.Elapsed / item.Duration);
                Vector3 wp = item.WorldPos + Vector3.up * (item.RiseSpeed * t);
                Vector3 sp = cam.WorldToScreenPoint(wp);
                if (sp.z < 0.1f)
                {
                    item.SetVisualState(new Vector2(-9999f, -9999f), 0f, 1f);
                }
                else
                {
                    float alpha = t < 0.6f ? 1f : Mathf.Lerp(1f, 0f, (t - 0.6f) / 0.4f);
                    float pop = t < 0.15f ? Mathf.Lerp(1.35f, 1f, t / 0.15f) : 1f;
                    item.SetVisualState(new Vector2(sp.x, sp.y), alpha, pop);
                }
            }
        }

        private void EnsureDamagePrefab()
        {
            if (_dmgPrefab != null) return;
            var go = new GameObject("Template_DamageNumber");
            go.SetActive(false);
            _dmgPrefab = go.AddComponent<SurvivorDamageNumberItem>();
            _dmgPrefab.EnsureBuilt();
        }

        private void ClearActiveDamageNumbers()
        {
            if (_pool != null)
            {
                for (int i = 0; i < _activeNumbers.Count; i++)
                {
                    if (_activeNumbers[i] != null) _pool.Despawn(_activeNumbers[i]);
                }
            }
            _activeNumbers.Clear();
        }

        public override void Dispose()
        {
            ClearActiveDamageNumbers();
            if (_dmgPrefab != null)
            {
                UnityEngine.Object.Destroy(_dmgPrefab.gameObject);
                _dmgPrefab = null;
            }
            base.Dispose();
        }
    }
}
