#if GAMECORE_BURST_ENABLED
using Unity.Burst;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Jobs;

namespace GameCore.Kernel.Jobs.Burst
{
    /// <summary>
    /// Burst-compiled SIMD variant of LinearMoveTransformJob.
    /// Compiled automatically when com.unity.burst is installed; skipped silently with zero dependency otherwise.
    /// </summary>
    [BurstCompile(FloatPrecision.Standard, FloatMode.Fast)]
    public struct BurstLinearMoveTransformJob : ITransformDataJob<LinearMoveJobData>
    {
        [ReadOnly] public NativeArray<LinearMoveJobData> Data;
        public float DeltaTime;

        public void Prepare(NativeArray<LinearMoveJobData> data, float deltaTime)
        {
            Data = data;
            DeltaTime = deltaTime;
        }

        public void Execute(int index, TransformAccess transform)
        {
            LinearMoveJobData d = Data[index];
            bool local = d.LocalSpace != 0;
            if (d.LinearVelocity.sqrMagnitude > 0f)
            {
                if (local)
                    transform.localPosition += d.LinearVelocity * DeltaTime;
                else
                    transform.position += d.LinearVelocity * DeltaTime;
            }

            if (d.AngularVelocityDeg.sqrMagnitude > 0f)
            {
                Quaternion deltaRot = Quaternion.Euler(d.AngularVelocityDeg * DeltaTime);
                if (local)
                    transform.localRotation = transform.localRotation * deltaRot;
                else
                    transform.rotation = deltaRot * transform.rotation;
            }
        }
    }

    /// <summary>
    /// Burst-compiled SIMD variant of BobSpinTransformJob.
    /// </summary>
    [BurstCompile(FloatPrecision.Standard, FloatMode.Fast)]
    public struct BurstBobSpinTransformJob : ITransformDataJob<BobSpinJobData>
    {
        public NativeArray<BobSpinJobData> Data;
        public float DeltaTime;

        public void Prepare(NativeArray<BobSpinJobData> data, float deltaTime)
        {
            Data = data;
            DeltaTime = deltaTime;
        }

        public void Execute(int index, TransformAccess transform)
        {
            BobSpinJobData d = Data[index];
            d.Elapsed += DeltaTime;
            Data[index] = d;

            if (d.BobAmplitude > 0.0001f)
            {
                Vector3 pos = d.BasePosition;
                pos.y += Mathf.Sin(d.Elapsed * d.BobFrequency) * d.BobAmplitude;
                transform.position = pos;
            }

            if (Mathf.Abs(d.SpinSpeedDeg) > 0.001f)
            {
                transform.rotation = transform.rotation * Quaternion.Euler(0f, d.SpinSpeedDeg * DeltaTime, 0f);
            }
        }
    }
}
#endif
