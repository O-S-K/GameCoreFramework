#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace GameCore.Editor.AudioTools
{
    /// <summary>
    /// Min / max peaks of an AudioClip for drawing. Uses the preview data Unity stores at import time, so it works for
    /// every load type (streaming and compressed included) without decoding the file.
    /// </summary>
    public sealed class AudioWaveform
    {
        private const int FallbackFramesPerBucket = 256;

        private static readonly Dictionary<AudioClip, AudioWaveform> Cache = new Dictionary<AudioClip, AudioWaveform>();
        private static MethodInfo _getMinMaxData;
        private static bool _lookedUp;

        // [bucket][channel][max, min], the layout of AudioUtil.GetMinMaxData.
        private readonly float[] _data;
        private Texture2D _thumbnail;

        public int Channels { get; }
        public int Buckets { get; }
        /// <summary>Highest absolute sample of the clip, 0..1. Taken from the preview data.</summary>
        public float Peak { get; }

        public AudioWaveform(float[] minMaxData, int channels)
        {
            _data = minMaxData ?? Array.Empty<float>();
            Channels = Mathf.Max(1, channels);
            Buckets = _data.Length / (2 * Channels);
            float peak = 0f;
            for (int i = 0; i < _data.Length; i++) peak = Mathf.Max(peak, Mathf.Abs(_data[i]));
            Peak = peak;
        }

        /// <summary>Cached waveform of a clip. Never null; without data it has zero buckets and draws a flat line.</summary>
        public static AudioWaveform Get(AudioClip clip)
        {
            if (Cache.TryGetValue(clip, out AudioWaveform cached)) return cached;
            var waveform = new AudioWaveform(ReadImportedPeaks(clip) ?? ReadSamplePeaks(clip), clip.channels);
            Cache[clip] = waveform;
            return waveform;
        }

        /// <summary>Forgets every waveform (after a reimport) and frees the thumbnails.</summary>
        public static void ClearCache()
        {
            foreach (AudioWaveform waveform in Cache.Values)
                if (waveform._thumbnail != null) Object.DestroyImmediate(waveform._thumbnail);
            Cache.Clear();
        }

        /// <summary>Lowest and highest sample of a channel between two positions given as 0..1 of the clip.</summary>
        public void Sample(int channel, double from, double to, out float min, out float max)
        {
            min = max = 0f;
            if (Buckets == 0) return;
            channel = Mathf.Clamp(channel, 0, Channels - 1);
            int first = Mathf.Clamp((int)(from * Buckets), 0, Buckets - 1);
            int last = Mathf.Clamp((int)Math.Ceiling(to * Buckets) - 1, first, Buckets - 1);
            min = float.MaxValue;
            max = float.MinValue;
            for (int i = first; i <= last; i++)
            {
                int offset = (i * Channels + channel) * 2;
                max = Mathf.Max(max, _data[offset]);
                min = Mathf.Min(min, _data[offset + 1]);
            }
        }

        /// <summary>
        /// Renders the part of the clip between two 0..1 positions. With <paramref name="split"/> every channel (two at most)
        /// gets its own lane. The caller owns the texture.
        /// </summary>
        public Texture2D Render(int width, int height, double from, double to, Color color, bool split)
        {
            width = Mathf.Clamp(width, 1, 4096);
            height = Mathf.Clamp(height, 1, 1024);
            var pixels = new Color32[width * height];
            Color32 fill = color;
            int lanes = split ? Mathf.Min(2, Channels) : 1;
            int laneHeight = Mathf.Max(1, height / lanes);

            for (int lane = 0; lane < lanes; lane++)
            {
                // Texture rows go bottom-up; the left channel belongs on top.
                int bottom = (lanes - 1 - lane) * laneHeight;
                float middle = bottom + laneHeight * 0.5f;
                for (int x = 0; x < width; x++)
                {
                    Sample(lane, from + (to - from) * x / width, from + (to - from) * (x + 1) / width, out float min, out float max);
                    int y0 = Mathf.Clamp(Mathf.FloorToInt(middle + min * laneHeight * 0.48f), bottom, bottom + laneHeight - 1);
                    int y1 = Mathf.Clamp(Mathf.FloorToInt(middle + max * laneHeight * 0.48f), y0, bottom + laneHeight - 1);
                    for (int y = y0; y <= y1; y++) pixels[y * width + x] = fill;
                }
            }

            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false)
            {
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            return texture;
        }

        /// <summary>Small cached picture for list rows.</summary>
        public Texture2D Thumbnail(Color color)
        {
            if (_thumbnail == null) _thumbnail = Render(128, 40, 0.0, 1.0, color, false);
            return _thumbnail;
        }

        private static float[] ReadImportedPeaks(AudioClip clip)
        {
            if (!_lookedUp)
            {
                _lookedUp = true;
                _getMinMaxData = typeof(AudioImporter).Assembly.GetType("UnityEditor.AudioUtil")?.GetMethod("GetMinMaxData",
                    BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(AudioImporter) }, null);
            }
            if (_getMinMaxData == null) return null;
            string path = AssetDatabase.GetAssetPath(clip);
            var importer = string.IsNullOrEmpty(path) ? null : AssetImporter.GetAtPath(path) as AudioImporter;
            if (importer == null) return null;
            try
            {
                var data = _getMinMaxData.Invoke(null, new object[] { importer }) as float[];
                return data != null && data.Length >= 2 * clip.channels ? data : null;
            }
            catch (Exception)
            {
                return null; // internal API: fall back to reading the samples
            }
        }

        private static float[] ReadSamplePeaks(AudioClip clip)
        {
            float[] samples = AudioClipProcessor.ReadLoadedSamples(clip);
            return samples == null ? null : BuildPeaks(samples, clip.channels, FallbackFramesPerBucket);
        }

        /// <summary>Reduces interleaved samples to peaks in the layout the constructor expects.</summary>
        public static float[] BuildPeaks(float[] samples, int channels, int framesPerBucket)
        {
            int frames = samples.Length / channels;
            int buckets = (frames + framesPerBucket - 1) / framesPerBucket;
            var peaks = new float[buckets * channels * 2];
            for (int bucket = 0; bucket < buckets; bucket++)
            {
                int end = Mathf.Min(frames, (bucket + 1) * framesPerBucket);
                for (int channel = 0; channel < channels; channel++)
                {
                    float min = float.MaxValue, max = float.MinValue;
                    for (int frame = bucket * framesPerBucket; frame < end; frame++)
                    {
                        float sample = samples[frame * channels + channel];
                        if (sample < min) min = sample;
                        if (sample > max) max = sample;
                    }
                    int offset = (bucket * channels + channel) * 2;
                    peaks[offset] = max;
                    peaks[offset + 1] = min;
                }
            }
            return peaks;
        }
    }
}
#endif
