using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.IO;
using GameCore.Audio;
using GameCore.Editor.AudioTools;
using GameCore.Editor.Dashboard.Tabs;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace GameCore.Tests
{
    public sealed class AudioEditorTests
    {
        private const int Rate = 1000; // one frame per millisecond keeps the numbers readable
        private readonly List<Object> _created = new List<Object>();

        [TearDown]
        public void TearDown()
        {
            foreach (Object obj in _created) Object.DestroyImmediate(obj);
            _created.Clear();
        }

        private AudioClip Clip(string name = "clip")
        {
            AudioClip clip = AudioClip.Create(name, 441, 1, 44100, false);
            _created.Add(clip);
            return clip;
        }

        private static float[] Constant(int frames, float value = 1f)
        {
            var samples = new float[frames];
            for (int i = 0; i < frames; i++) samples[i] = value;
            return samples;
        }

        // ------------------------------------------------------------ settings

        [Test]
        public void Region_IsLimited_WhenTrimsWouldLeaveNothing()
        {
            new AudioClipEdit { TrimStart = 0.2f, TrimEnd = 0.3f }.GetRegion(1f, out float start, out float end);
            Assert.AreEqual(0.2f, start, 1e-4f);
            Assert.AreEqual(0.7f, end, 1e-4f);

            new AudioClipEdit { TrimStart = 5f, TrimEnd = 5f }.GetRegion(1f, out start, out end);
            Assert.GreaterOrEqual(start, 0f);
            Assert.LessOrEqual(end, 1f);
            Assert.AreEqual(AudioClipEdit.MinRegionSeconds, end - start, 1e-4f);
        }

        [Test]
        public void Gain_CombinesVolumeFadesAndVolumeLanes()
        {
            var edit = new AudioClipEdit { Volume = 0.5f, FadeIn = 0.2f, FadeOut = 0.4f };
            Assert.AreEqual(0f, edit.EvaluateGain(0f, 1f), 1e-4f);
            Assert.AreEqual(0.25f, edit.EvaluateGain(0.1f, 1f), 1e-4f);
            Assert.AreEqual(0.5f, edit.EvaluateGain(0.5f, 1f), 1e-4f);
            Assert.AreEqual(0.25f, edit.EvaluateGain(0.8f, 1f), 1e-4f);
            Assert.AreEqual(0.5f, edit.EvaluateGain(0f, 1f, applyFadeIn: false), 1e-4f);

            edit.Automation.Add(new AudioAutomationLane { Target = AudioAutomationTarget.Volume, Curve = AnimationCurve.Constant(0f, 1f, 0.5f) });
            Assert.AreEqual(0.25f, edit.EvaluateGain(0.5f, 1f), 1e-4f);
            edit.Automation[0].Enabled = false;
            Assert.AreEqual(0.5f, edit.EvaluateGain(0.5f, 1f), 1e-4f);
        }

        [Test]
        public void MoveHandle_KeepsFadesInsideTheAudiblePart()
        {
            var edit = new AudioClipEdit { FadeIn = 0.5f, FadeOut = 0.4f };
            AudioEditorTab.MoveHandle(edit, 1f, 1, 0.4f); // start
            Assert.AreEqual(0.4f, edit.TrimStart, 1e-4f);
            Assert.AreEqual(0.5f, edit.FadeIn, 1e-4f);
            Assert.AreEqual(0.1f, edit.FadeOut, 1e-4f, "The fade out must shrink so the fades do not overlap.");

            AudioEditorTab.MoveHandle(edit, 1f, 3, 2f); // fade in dragged past the end
            Assert.AreEqual(0.5f, edit.FadeIn, 1e-4f);

            AudioEditorTab.MoveHandle(edit, 1f, 2, 0f); // end dragged before the start
            edit.GetRegion(1f, out float start, out float end);
            Assert.Greater(end, start);
        }

        [Test]
        public void CopyOfAnEntry_DoesNotShareClipSettings()
        {
            AudioClip clip = Clip();
            var entry = new AudioClipEntry { Id = "a", DirectClip = clip, LoopCrossfadeSeconds = 0.3f, VolumeVariance = 0.1f, ClipPlayMode = AudioClipPlayMode.Sequence };
            var edit = new AudioClipEdit { Clip = clip, Pan = 0.5f };
            edit.Effects.Add(AudioFx.Create(AudioFxType.Echo));
            edit.Automation.Add(new AudioAutomationLane());
            entry.ClipEdits.Add(edit);

            AudioClipEntry copy = AudioDashboardTab.CloneEntry(entry);
            edit.Pan = -1f;
            edit.Effects[0].A = 999f;

            Assert.AreEqual(0.5f, copy.GetClipEdit(clip).Pan);
            Assert.AreNotEqual(999f, copy.GetClipEdit(clip).Effects[0].A);
            Assert.AreEqual(1, copy.GetClipEdit(clip).Automation.Count);
            Assert.AreEqual(0.3f, copy.LoopCrossfadeSeconds);
            Assert.AreEqual(0.1f, copy.VolumeVariance);
            Assert.AreEqual(AudioClipPlayMode.Sequence, copy.ClipPlayMode);
        }

        // ------------------------------------------------------------ clips of an entry

        [Test]
        public void SetClips_StoresOneOrManyAndDropsSettingsOfRemovedClips()
        {
            AudioClip a = Clip("a"), b = Clip("b");
            var entry = new AudioClipEntry { DirectClip = a };
            entry.ClipEdits.Add(new AudioClipEdit { Clip = a, Pan = 1f });
            entry.ClipEdits.Add(new AudioClipEdit { Clip = b, Pan = -1f });

            AudioEditorTab.SetClips(entry, new List<AudioClip> { a, b });
            Assert.AreEqual(2, entry.Variations.Length);
            Assert.AreEqual(2, entry.ClipEdits.Count);

            AudioEditorTab.SetClips(entry, new List<AudioClip> { b });
            Assert.AreSame(b, entry.DirectClip);
            Assert.IsEmpty(entry.Variations);
            Assert.AreEqual(1, entry.ClipEdits.Count);
            Assert.IsNull(entry.GetClipEdit(a));
        }

        [Test]
        public void ReplaceWithBaked_KeepsOnlyWhatIsNotInTheFile()
        {
            AudioClip a = Clip("a"), b = Clip("b"), baked = Clip("baked");
            var entry = new AudioClipEntry();
            AudioEditorTab.SetClips(entry, new List<AudioClip> { a, b });
            var edit = new AudioClipEdit { Clip = b, TrimStart = 0.1f, FadeOut = 0.2f, Weight = 5 };
            edit.Effects.Add(AudioFx.Create(AudioFxType.Reverb));
            entry.ClipEdits.Add(edit);

            AudioEditorTab.ReplaceWithBaked(entry, 1, baked);

            Assert.AreSame(baked, entry.Variations[1]);
            AudioClipEdit kept = entry.GetClipEdit(baked);
            Assert.AreEqual(0f, kept.TrimStart);
            Assert.AreEqual(0f, kept.FadeOut);
            Assert.AreEqual(5, kept.Weight);
            Assert.AreEqual(1, kept.Effects.Count);
            Assert.IsNull(entry.GetClipEdit(b));
        }

        [Test]
        public void PlayModes_PickClipsAsDescribed()
        {
            AudioClip a = Clip("a"), b = Clip("b"), c = Clip("c");
            var entry = new AudioClipEntry { Variations = new[] { a, b, c }, ClipPlayMode = AudioClipPlayMode.Sequence };
            foreach (AudioClip expected in new[] { a, b, c, a }) Assert.AreSame(expected, entry.PickDirectOrVariationClip());

            entry.ClipPlayMode = AudioClipPlayMode.First;
            for (int i = 0; i < 5; i++) Assert.AreSame(a, entry.PickDirectOrVariationClip());

            entry.ClipPlayMode = AudioClipPlayMode.Shuffle;
            AudioClip last = null;
            for (int round = 0; round < 20; round++)
            {
                var heard = new HashSet<AudioClip>();
                for (int i = 0; i < 3; i++)
                {
                    AudioClip pick = entry.PickDirectOrVariationClip();
                    if (round > 0 || i > 0) Assert.AreNotSame(last, pick, "Shuffle must not repeat across rounds either.");
                    heard.Add(pick);
                    last = pick;
                }
                Assert.AreEqual(3, heard.Count, "Every clip once per round.");
            }

            entry.ClipPlayMode = AudioClipPlayMode.WeightedRandom;
            entry.ClipEdits.Add(new AudioClipEdit { Clip = a, Weight = 0 });
            entry.ClipEdits.Add(new AudioClipEdit { Clip = c, Weight = 0 });
            for (int i = 0; i < 20; i++) Assert.AreSame(b, entry.PickDirectOrVariationClip());

            entry.ClipPlayMode = AudioClipPlayMode.RandomNoRepeat;
            last = entry.PickDirectOrVariationClip();
            for (int i = 0; i < 50; i++)
            {
                AudioClip pick = entry.PickDirectOrVariationClip();
                Assert.AreNotSame(last, pick);
                last = pick;
            }
        }

        [UnityTest]
        public IEnumerator Preview_TrimmedLoop_NeverPlaysTheCutParts()
        {
            var samples = new float[44100];
            for (int i = 0; i < samples.Length; i++) samples[i] = i < 8820 || i >= 22050 ? 1f : 0.25f;
            AudioClip clip = AudioClip.Create("loud-outside", samples.Length, 1, 44100, false);
            clip.SetData(samples, 0);
            _created.Add(clip);
            var edit = new AudioClipEdit { Clip = clip, TrimStart = 0.2f, TrimEnd = 0.5f };
            edit.Effects.Add(new AudioFx { Type = AudioFxType.LowPass, A = 22000f, B = 1f }); // effects on: the probe is not bypassed

            AudioPreviewPlayer.PlayEdited(clip, edit, 1f, 1f, loop: true);
            var host = (GameObject)typeof(AudioPreviewPlayer).GetField("_host", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
            Assert.IsFalse(host.GetComponent<AudioSource>().loop, "The native loop would wrap to 0 s, into the cut part.");
            var probe = host.AddComponent<LevelProbe>();
            try
            {
                double end = EditorApplication.timeSinceStartup + 1.6;
                while (EditorApplication.timeSinceStartup < end) yield return null;
                if (probe.Buffers == 0) Assert.Ignore("No audio device: the preview cannot be heard here.");
                Assert.Greater(probe.Peak, 0.1f, "The kept part must be heard.");
                Assert.Less(probe.Peak, 0.5f, probe.LoudSamples + " samples of the cut parts were heard.");
            }
            finally
            {
                AudioPreviewPlayer.Stop();
                Object.DestroyImmediate(probe);
            }
        }

        /// <summary>Clicking Loop on and off and clicking into the waveform while a trimmed clip plays.</summary>
        [UnityTest]
        public IEnumerator Preview_LoopToggleAndSeekWhilePlaying_NeverPlayTheCutParts_AndStopIsSilent()
        {
            var samples = new float[44100];
            for (int i = 0; i < samples.Length; i++) samples[i] = i < 8820 || i >= 22050 ? 1f : 0.25f;
            AudioClip clip = AudioClip.Create("loud-outside", samples.Length, 1, 44100, false);
            clip.SetData(samples, 0);
            _created.Add(clip);
            var edit = new AudioClipEdit { Clip = clip, TrimStart = 0.2f, TrimEnd = 0.5f };
            edit.Effects.Add(new AudioFx { Type = AudioFxType.LowPass, A = 22000f, B = 1f });

            AudioPreviewPlayer.PlayEdited(clip, edit, 1f, 1f, loop: false);
            var host = (GameObject)typeof(AudioPreviewPlayer).GetField("_host", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
            var probe = host.AddComponent<LevelProbe>();
            try
            {
                bool loop = false;
                for (int step = 0; step < 24; step++)
                {
                    double next = EditorApplication.timeSinceStartup + 0.07 + 0.013 * (step % 5);
                    while (EditorApplication.timeSinceStartup < next) yield return null;
                    if (step % 3 == 2)
                    {
                        // click into the waveform, sometimes into the cut part before the start
                        AudioPreviewPlayer.PlayEdited(clip, edit, 1f, 1f, loop, step % 2 == 0 ? 0.05f : 0.35f);
                    }
                    else
                    {
                        loop = !loop;
                        AudioPreviewPlayer.SetLoop(loop);
                        if (!AudioPreviewPlayer.IsPlayingAny) AudioPreviewPlayer.PlayEdited(clip, edit, 1f, 1f, loop);
                    }
                }
                if (probe.Buffers == 0) Assert.Ignore("No audio device: the preview cannot be heard here.");
                Assert.Less(probe.Peak, 0.5f, probe.LoudSamples + " samples of the cut parts were heard.");

                AudioPreviewPlayer.SetLoop(true);
                AudioPreviewPlayer.Stop();
                double settle = EditorApplication.timeSinceStartup + 0.1;
                while (EditorApplication.timeSinceStartup < settle) yield return null;
                probe.Peak = 0f;
                double end = EditorApplication.timeSinceStartup + 0.5;
                while (EditorApplication.timeSinceStartup < end) yield return null;
                Assert.AreEqual(0f, probe.Peak, 1e-4f, "Nothing may play after Stop.");
                Assert.IsFalse(AudioPreviewPlayer.IsPlayingAny);

                // Loop off near the end of a pass: the pass ends, no new one starts.
                AudioPreviewPlayer.PlayEdited(clip, edit, 1f, 1f, loop: true, from: 0.45f);
                yield return null;
                AudioPreviewPlayer.SetLoop(false);
                end = EditorApplication.timeSinceStartup + 0.6;
                while (EditorApplication.timeSinceStartup < end) yield return null;
                Assert.IsFalse(AudioPreviewPlayer.IsPlayingAny, "Turning Loop off must let the current pass be the last one.");
            }
            finally
            {
                AudioPreviewPlayer.Stop();
                Object.DestroyImmediate(probe);
            }
        }

        [ExecuteAlways]
        private sealed class LevelProbe : MonoBehaviour
        {
            public volatile float Peak;
            public volatile int Buffers;
            public volatile int LoudSamples;

            private void OnAudioFilterRead(float[] data, int channels)
            {
                float peak = Peak;
                int loud = 0;
                for (int i = 0; i < data.Length; i++)
                {
                    float sample = data[i] < 0f ? -data[i] : data[i];
                    if (sample > peak) peak = sample;
                    if (sample > 0.5f) loud++;
                }
                Peak = peak;
                LoudSamples += loud;
                Buffers++;
            }
        }

        // ------------------------------------------------------------ rendering

        [Test]
        public void Process_RendersTrimFadesAndDelay()
        {
            var edit = new AudioClipEdit { TrimStart = 0.2f, TrimEnd = 0.3f, FadeIn = 0.1f, FadeOut = 0.1f, Delay = 0.05f };
            float[] result = AudioClipProcessor.Process(Constant(1000), 1, Rate, edit, default, out int channels);

            Assert.AreEqual(1, channels);
            Assert.AreEqual(550, result.Length, 1);
            Assert.AreEqual(0f, result[20]);          // delay
            Assert.AreEqual(0.5f, result[100], 0.02f); // half way through the fade in
            Assert.AreEqual(1f, result[300], 1e-3f);
            Assert.AreEqual(0.5f, result[500], 0.02f); // half way through the fade out
        }

        [Test]
        public void Process_PitchChangesTheLength_ReverseTheOrder_PanTheSides()
        {
            var ramp = new float[1000];
            for (int i = 0; i < ramp.Length; i++) ramp[i] = i / 1000f;

            float[] faster = AudioClipProcessor.Process(ramp, 1, Rate, new AudioClipEdit { Pitch = 2f }, default, out _);
            Assert.AreEqual(500, faster.Length, 1);
            Assert.AreEqual(0.5f, faster[250], 0.01f);

            float[] reversed = AudioClipProcessor.Process(ramp, 1, Rate, new AudioClipEdit(), new AudioBakeOptions { Reverse = true }, out _);
            Assert.AreEqual(1000, reversed.Length);
            Assert.AreEqual(0.999f, reversed[0], 1e-3f);
            Assert.AreEqual(0f, reversed[999], 1e-3f);

            float[] panned = AudioClipProcessor.Process(Constant(10), 1, Rate, new AudioClipEdit { Pan = 1f }, default, out int channels);
            Assert.AreEqual(2, channels);
            Assert.AreEqual(0f, panned[0]);
            Assert.AreEqual(1f, panned[1]);
        }

        [Test]
        public void Process_RendersTheBoost_AndKeyEditsAreFoundByKey()
        {
            float[] louder = AudioClipProcessor.Process(Constant(10, 0.25f), 1, Rate, new AudioClipEdit { BoostDb = 6f }, default, out _);
            Assert.AreEqual(0.25f * Mathf.Pow(10f, 6f / 20f), louder[5], 1e-4f);

            var entry = new AudioClipEntry { AddressablesKey = "sfx/a" };
            entry.ClipEdits.Add(new AudioClipEdit { AddressablesKey = "sfx/other" });
            entry.ClipEdits.Add(new AudioClipEdit { AddressablesKey = "sfx/a", Pan = 1f });
            entry.PruneClipEdits();
            Assert.AreEqual(1f, entry.GetKeyEdit().Pan);
            entry.AddressablesKey = "";
            Assert.IsNull(entry.GetKeyEdit());
        }

        [Test]
        public void Process_NormalizeAndMono()
        {
            var stereo = new[] { 0.2f, 0f, 0.2f, 0f, 0.2f, 0f };
            float[] mono = AudioClipProcessor.Process(stereo, 2, Rate, new AudioClipEdit(), new AudioBakeOptions { Mono = true }, out int channels);
            Assert.AreEqual(1, channels);
            Assert.AreEqual(3, mono.Length);
            Assert.AreEqual(0.1f, mono[1], 1e-4f);

            float[] loud = AudioClipProcessor.Process(stereo, 2, Rate, new AudioClipEdit(), new AudioBakeOptions { Normalize = true }, out _);
            Assert.AreEqual(AudioClipProcessor.NormalizePeak, loud[0], 1e-4f);
        }

        [Test]
        public void Bake_WritesATrimmedClip_AndLeavesTheOriginalAlone()
        {
            const string folder = "Assets/__AudioEditorTests";
            if (!AssetDatabase.IsValidFolder(folder)) AssetDatabase.CreateFolder("Assets", "__AudioEditorTests");
            try
            {
                string sourcePath = folder + "/tone.wav";
                var tone = new float[44100 * 2];
                for (int i = 0; i < 44100; i++) tone[i * 2] = tone[i * 2 + 1] = 0.5f * Mathf.Sin(i * 0.06f);
                File.WriteAllBytes(sourcePath, AudioClipProcessor.EncodeWav(tone, 2, 44100));
                AssetDatabase.ImportAsset(sourcePath);
                var importer = (AudioImporter)AssetImporter.GetAtPath(sourcePath);
                AudioImporterSampleSettings settings = importer.defaultSampleSettings;
                settings.loadType = AudioClipLoadType.CompressedInMemory; // GetData cannot read this one directly
                importer.defaultSampleSettings = settings;
                importer.SaveAndReimport();
                byte[] before = File.ReadAllBytes(sourcePath);

                var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(sourcePath);
                Assert.AreEqual(1f, clip.length, 1e-3f);
                Assert.AreEqual(0.5f, AudioWaveform.Get(clip).Peak, 0.05f, "The waveform must work without decoding the clip.");

                var edit = new AudioClipEdit { Clip = clip, TrimStart = 0.25f, TrimEnd = 0.25f };
                Assert.Throws<System.InvalidOperationException>(() => AudioClipProcessor.Bake(clip, edit, default, sourcePath));
                AudioClip baked = AudioClipProcessor.Bake(clip, edit, default, folder + "/tone_edited.wav");

                Assert.AreEqual(0.5f, baked.length, 0.01f);
                Assert.AreEqual(2, baked.channels);
                Assert.AreEqual(AudioClipLoadType.CompressedInMemory, baked.loadType, "Import settings are copied.");
                Assert.AreEqual(0.5f, AudioWaveform.Get(baked).Peak, 0.05f);
                CollectionAssert.AreEqual(before, File.ReadAllBytes(sourcePath));
                Assert.IsEmpty(Directory.GetFiles("Assets", "__GameCoreAudioTemp_*"), "The temporary copy must be deleted.");
            }
            finally
            {
                AudioWaveform.ClearCache();
                AssetDatabase.DeleteAsset(folder);
            }
        }
    }
}
