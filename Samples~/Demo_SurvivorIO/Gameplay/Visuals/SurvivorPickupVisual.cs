using GameCore.Kernel.Jobs;
using GameCore.Pooling;
using UnityEngine;

namespace GameCore.Demo.SurvivorIO
{
    public sealed class SurvivorPickupVisual : PooledEntityBase
    {
        public FieldPickupType PickupType;
        public int Value;
        public float BobPhase;
        public bool IsBeingPulled;

        private JobBobAndSpinner _jobBob;

        public void SetJobBobActive(bool active, Vector3 basePos)
        {
            if (_jobBob == null)
                _jobBob = GetComponent<JobBobAndSpinner>() ?? gameObject.AddComponent<JobBobAndSpinner>();

            if (_jobBob.enabled != active)
                _jobBob.enabled = active;

            if (active)
                _jobBob.Configure(bobAmplitude: 0.16f, bobFrequency: 4.0f, spinSpeedDeg: 120f, basePosition: basePos);
        }

        public override void OnSpawned()
        {
            base.OnSpawned();
            IsBeingPulled = false;
            BobPhase = Random.Range(0f, 6.28f);
        }

        public override void OnDespawned()
        {
            base.OnDespawned();
            IsBeingPulled = false;
            if (_jobBob != null) _jobBob.enabled = false;
        }
    }
}
