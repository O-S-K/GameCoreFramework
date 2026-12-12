using GameCore.Kernel.Jobs;
using GameCore.Pooling;
using UnityEngine;

namespace GameCore.Demo.SurvivorIO
{
    public sealed class SurvivorXpGemVisual : PooledEntityBase
    {
        public int Value = 1;
        public int Tier; // 0 = Green(1), 1 = Blue(5), 2 = Gold(15)
        public bool IsMagnetized;
        public float MagnetSpeed;
        public float BobPhase;

        private JobBobAndSpinner _jobBob;

        public void SetJobBobActive(bool active, Vector3 basePos)
        {
            if (_jobBob == null)
                _jobBob = GetComponent<JobBobAndSpinner>() ?? gameObject.AddComponent<JobBobAndSpinner>();

            if (_jobBob.enabled != active)
                _jobBob.enabled = active;

            if (active)
                _jobBob.Configure(bobAmplitude: 0.12f, bobFrequency: 3.5f, spinSpeedDeg: 90f, basePosition: basePos);
        }

        public override void OnSpawned()
        {
            base.OnSpawned();
            Value = 1;
            Tier = 0;
            IsMagnetized = false;
            MagnetSpeed = 14f;
            BobPhase = Random.Range(0f, 6.28f);
        }

        public override void OnDespawned()
        {
            base.OnDespawned();
            IsMagnetized = false;
            if (_jobBob != null) _jobBob.enabled = false;
        }
    }
}
