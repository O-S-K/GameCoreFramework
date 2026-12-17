using UnityEngine;

namespace GameCore.Audio
{
    /// <summary>
    /// Multiplies everything its AudioSource plays by <see cref="Gain"/>, so a clip can be louder than volume 1 allows.
    /// Added and switched by <see cref="AudioFxRack"/>. Runs on the audio thread; Unity does not call it on WebGL.
    /// </summary>
    [ExecuteAlways, AddComponentMenu("")]
    public sealed class AudioGainFilter : MonoBehaviour
    {
        public volatile float Gain = 1f;

        private void OnAudioFilterRead(float[] data, int channels)
        {
            float gain = Gain;
            if (gain == 1f) return;
            for (int i = 0; i < data.Length; i++) data[i] *= gain;
        }
    }
}
