#if UNITY_EDITOR
using System;
using System.IO;
using GameCore.Audio;
using UnityEditor;
using UnityEngine;

namespace GameCore.Editor.AudioTools
{
    /// <summary>What "Save as new clip" does on top of the clip's own settings.</summary>
    [Serializable]
    public struct AudioBakeOptions
    {
        /// <summary>Scale the result so its highest peak is at -1 dBFS.</summary>
        public bool Normalize;
        /// <summary>Play the audible part backwards. Fades and automation keep their place in time.</summary>
        public bool Reverse;
        /// <summary>Mix all channels into one.</summary>
        public bool Mono;
    }

    /// <summary>Renders an <see cref="AudioClipEdit"/> into samples and writes them as a new .wav file. Sources are never modified.</summary>
    public static class AudioClipProcessor
    {
        /// <summary>-1 dBFS.</summary>
        public const float NormalizePeak = 0.8912509f;

        /// <summary>
        /// Interleaved samples with trim, delay, volume, boost, pan, pitch, fades and automation rendered in. Effects are not
        /// rendered (they run in Unity's audio thread). Panning a mono clip makes the result stereo.
        /// </summary>
        public static float[] Process(float[] samples, int channels, int frequency, AudioClipEdit edit, AudioBakeOptions options, out int outputChannels)
        {
            if (samples == null) throw new ArgumentNullException(nameof(samples));
            if (edit == null) throw new ArgumentNullException(nameof(edit));
            if (channels < 1) throw new ArgumentOutOfRangeException(nameof(channels));

            int frames = samples.Length / channels;
            outputChannels = options.Mono ? 1 : (channels == 1 && UsesPan(edit) ? 2 : channels);
            if (frames == 0) return Array.Empty<float>();

            edit.GetRegion(frames / (float)frequency, out float startSeconds, out float endSeconds);
            int start = Mathf.Clamp(Mathf.RoundToInt(startSeconds * frequency), 0, frames - 1);
            int end = Mathf.Clamp(Mathf.RoundToInt(endSeconds * frequency), start + 1, frames);
            int regionFrames = end - start;
            float regionSeconds = regionFrames / (float)frequency;

            int delayFrames = Mathf.RoundToInt(Mathf.Max(0f, edit.Delay) * frequency);
            var output = new SampleBuffer((delayFrames + regionFrames) * outputChannels);
            output.AddSilence(delayFrames * outputChannels);

            double position = 0.0;
            while (position < regionFrames)
            {
                float seconds = (float)(position / frequency);
                double sourcePosition = options.Reverse ? regionFrames - 1 - position : position;
                if (sourcePosition < 0.0) sourcePosition = 0.0;
                int frame = (int)sourcePosition;
                float blend = (float)(sourcePosition - frame);
                int a = (start + frame) * channels;
                int b = (start + Mathf.Min(frame + 1, regionFrames - 1)) * channels;

                float gain = edit.EvaluateGain(seconds, regionSeconds) * edit.BoostGain;
                float pan = edit.EvaluatePan(seconds, regionSeconds);
                if (options.Mono)
                {
                    float sum = 0f;
                    for (int c = 0; c < channels; c++) sum += Mathf.Lerp(samples[a + c], samples[b + c], blend);
                    output.Add(sum / channels * gain);
                }
                else
                {
                    for (int c = 0; c < outputChannels; c++)
                    {
                        int source = Mathf.Min(c, channels - 1);
                        float sample = Mathf.Lerp(samples[a + source], samples[b + source], blend) * gain;
                        // Balance: the far side gets quieter, the near side stays as it is.
                        if (c == 0 && pan > 0f) sample *= 1f - pan;
                        else if (c == 1 && pan < 0f) sample *= 1f + pan;
                        output.Add(sample);
                    }
                }
                position += Mathf.Max(0.01f, edit.EvaluatePitch(seconds, regionSeconds));
            }

            float[] result = output.ToArray();
            if (options.Normalize) Normalize(result, NormalizePeak);
            return result;
        }

        /// <summary>Scales the samples so the highest peak equals <paramref name="targetPeak"/>. Silence stays silent.</summary>
        public static void Normalize(float[] samples, float targetPeak)
        {
            float peak = 0f;
            for (int i = 0; i < samples.Length; i++) peak = Mathf.Max(peak, Mathf.Abs(samples[i]));
            if (peak <= 1e-6f) return;
            float gain = targetPeak / peak;
            for (int i = 0; i < samples.Length; i++) samples[i] *= gain;
        }

        /// <summary>A complete 16-bit PCM .wav file.</summary>
        public static byte[] EncodeWav(float[] samples, int channels, int frequency)
        {
            int dataSize = samples.Length * 2;
            using (var stream = new MemoryStream(44 + dataSize))
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(new[] { (byte)'R', (byte)'I', (byte)'F', (byte)'F' });
                writer.Write(36 + dataSize);
                writer.Write(new[] { (byte)'W', (byte)'A', (byte)'V', (byte)'E' });
                writer.Write(new[] { (byte)'f', (byte)'m', (byte)'t', (byte)' ' });
                writer.Write(16);
                writer.Write((short)1);
                writer.Write((short)channels);
                writer.Write(frequency);
                writer.Write(frequency * channels * 2);
                writer.Write((short)(channels * 2));
                writer.Write((short)16);
                writer.Write(new[] { (byte)'d', (byte)'a', (byte)'t', (byte)'a' });
                writer.Write(dataSize);
                for (int i = 0; i < samples.Length; i++)
                    writer.Write((short)Mathf.RoundToInt(Mathf.Clamp(samples[i], -1f, 1f) * short.MaxValue));
                return stream.ToArray();
            }
        }

        /// <summary>
        /// Renders the clip with its settings to a new .wav at <paramref name="assetPath"/> ("Assets/....wav") and imports it
        /// with the import settings of the original. Throws with a readable message when that is not possible.
        /// </summary>
        public static AudioClip Bake(AudioClip clip, AudioClipEdit edit, AudioBakeOptions options, string assetPath)
        {
            string sourcePath = AssetDatabase.GetAssetPath(clip);
            if (string.Equals(sourcePath, assetPath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Pick another file name: the original clip is never overwritten.");

            float[] samples = ReadSourceSamples(clip, out int channels, out int frequency);
            if (samples == null) throw new InvalidOperationException("The samples of '" + clip.name + "' could not be read.");

            // A clip the importer forces to mono stays mono, unless it is panned now.
            if (AssetImporter.GetAtPath(sourcePath) is AudioImporter importer && importer.forceToMono && !UsesPan(edit)) options.Mono = true;
            float[] result = Process(samples, channels, frequency, edit, options, out int outputChannels);
            File.WriteAllBytes(assetPath, EncodeWav(result, outputChannels, frequency));
            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport);
            CopyImportSettings(sourcePath, assetPath);
            return AssetDatabase.LoadAssetAtPath<AudioClip>(assetPath);
        }

        /// <summary>
        /// Samples of a clip that is already decompressed in memory, or null. Only works for the Decompress On Load type and
        /// for clips created from code; use <see cref="ReadSourceSamples"/> for any other asset.
        /// </summary>
        public static float[] ReadLoadedSamples(AudioClip clip)
        {
            if (clip == null || clip.samples <= 0 || clip.loadType != AudioClipLoadType.DecompressOnLoad) return null;
            if (clip.loadState != AudioDataLoadState.Loaded) clip.LoadAudioData();
            if (clip.loadState != AudioDataLoadState.Loaded) return null;
            var samples = new float[clip.samples * clip.channels];
            return clip.GetData(samples, 0) ? samples : null;
        }

        /// <summary>
        /// Samples of the original file at full quality, whatever the clip's import settings are: a temporary uncompressed
        /// copy is imported, read and deleted again.
        /// </summary>
        public static float[] ReadSourceSamples(AudioClip clip, out int channels, out int frequency)
        {
            channels = clip.channels;
            frequency = clip.frequency;
            string sourcePath = AssetDatabase.GetAssetPath(clip);
            if (string.IsNullOrEmpty(sourcePath) || !File.Exists(sourcePath)) return ReadLoadedSamples(clip);

            string tempPath = "Assets/__GameCoreAudioTemp_" + Guid.NewGuid().ToString("N") + Path.GetExtension(sourcePath);
            try
            {
                File.Copy(sourcePath, tempPath);
                AssetDatabase.ImportAsset(tempPath, ImportAssetOptions.ForceSynchronousImport);
                if (!(AssetImporter.GetAtPath(tempPath) is AudioImporter importer)) return null;
                AudioImporterSampleSettings settings = importer.defaultSampleSettings;
                settings.loadType = AudioClipLoadType.DecompressOnLoad;
                settings.compressionFormat = AudioCompressionFormat.PCM;
                settings.sampleRateSetting = AudioSampleRateSetting.PreserveSampleRate;
                importer.defaultSampleSettings = settings;
                importer.forceToMono = false;
                importer.SaveAndReimport();

                var copy = AssetDatabase.LoadAssetAtPath<AudioClip>(tempPath);
                if (copy == null) return null;
                channels = copy.channels;
                frequency = copy.frequency;
                return ReadLoadedSamples(copy);
            }
            finally
            {
                AssetDatabase.DeleteAsset(tempPath);
            }
        }

        private static void CopyImportSettings(string sourcePath, string targetPath)
        {
            if (!(AssetImporter.GetAtPath(sourcePath) is AudioImporter source) || !(AssetImporter.GetAtPath(targetPath) is AudioImporter target)) return;
            target.defaultSampleSettings = source.defaultSampleSettings;
            target.loadInBackground = source.loadInBackground;
            target.ambisonic = source.ambisonic;
            foreach (string platform in new[] { "Standalone", "Android", "iOS", "WebGL" })
            {
                if (source.ContainsSampleSettingsOverride(platform))
                    target.SetOverrideSampleSettings(platform, source.GetOverrideSampleSettings(platform));
            }
            target.SaveAndReimport();
        }

        private static bool UsesPan(AudioClipEdit edit)
        {
            if (edit.Pan != 0f) return true;
            if (edit.Automation == null) return false;
            foreach (AudioAutomationLane lane in edit.Automation)
                if (lane != null && lane.Enabled && lane.Target == AudioAutomationTarget.Pan) return true;
            return false;
        }

        /// <summary>Growing float array; a pitch curve makes the output length unknown up front.</summary>
        private struct SampleBuffer
        {
            private float[] _items;
            private int _count;

            public SampleBuffer(int capacity)
            {
                _items = new float[Mathf.Max(16, capacity)];
                _count = 0;
            }

            public void Add(float value)
            {
                if (_count == _items.Length) Array.Resize(ref _items, _items.Length * 2);
                _items[_count++] = value;
            }

            public void AddSilence(int count)
            {
                if (_count + count > _items.Length) Array.Resize(ref _items, _count + count);
                _count += count;
            }

            public float[] ToArray()
            {
                if (_count != _items.Length) Array.Resize(ref _items, _count);
                return _items;
            }
        }
    }
}
#endif
