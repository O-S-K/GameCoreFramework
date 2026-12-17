using System.Collections;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using GameCore.Abstractions;
using GameCore.Assets;
using GameCore.Audio;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace GameCore.Tests.PlayMode
{
    public sealed class AudioServicePlayModeTests
    {
        private AudioService _audio;
        private AudioLibrarySO _library;
        private AudioClip _clip;

        [SetUp]
        public void SetUp()
        {
            _clip = AudioClip.Create("gamecore-test-tone", 44100, 1, 44100, false); // 1 second of silence
            _library = ScriptableObject.CreateInstance<AudioLibrarySO>();
            _library.Entries.Add(new AudioClipEntry { Id = "sfx.hit", DirectClip = _clip, Channel = AudioChannel.Sfx, CooldownSeconds = 0f, MaxPolyphony = 2 });
            _audio = new AudioService(new ResourcesAssetProvider(), library: _library);
            // The container normally awaits this; without a storage service it completes synchronously.
            _audio.InitializeAsync(default).GetAwaiter().GetResult();
        }

        [TearDown]
        public void TearDown()
        {
            _audio?.Dispose();
            if (_library != null) Object.Destroy(_library);
            if (_clip != null) Object.Destroy(_clip);
        }

        [Test]
        public void Volumes_AreClampedAndReadBack_PerChannelAndMaster()
        {
            _audio.SetMasterVolume(1.7f);
            Assert.AreEqual(1f, _audio.GetMasterVolume(), 1e-4f);

            _audio.SetChannelVolume(AudioChannel.Music, -0.5f);
            _audio.SetChannelVolume(AudioChannel.Sfx, 0.25f);
            Assert.AreEqual(0f, _audio.GetChannelVolume(AudioChannel.Music), 1e-4f);
            Assert.AreEqual(0.25f, _audio.GetChannelVolume(AudioChannel.Sfx), 1e-4f);
        }

        [Test]
        public void Mute_IsTrackedSeparatelyForMasterAndEachChannel()
        {
            _audio.SetChannelMuted(AudioChannel.Ui, true);
            Assert.IsTrue(_audio.IsChannelMuted(AudioChannel.Ui));
            Assert.IsFalse(_audio.IsChannelMuted(AudioChannel.Sfx));
            Assert.IsFalse(_audio.IsMasterMuted());

            _audio.SetMasterMuted(true);
            Assert.IsTrue(_audio.IsMasterMuted());
            _audio.SetMasterMuted(false);
            Assert.IsFalse(_audio.IsMasterMuted());
        }

        [UnityTest]
        public IEnumerator PlayClip_ReturnsAValidHandle_ThatStopsPlaying()
        {
            AudioPlaybackHandle handle = _audio.PlayClip(_clip, new AudioPlayOptions { Channel = AudioChannel.Sfx, Volume = 1f, Pitch = 1f, Loop = true });
            Assert.IsTrue(handle.IsValid, "PlayClip must hand back a usable handle.");
            yield return null;
            Assert.IsTrue(handle.IsPlaying, "A looping voice must still be active on the next frame.");

            handle.Stop();
            yield return null;
            yield return null;
            Assert.IsFalse(handle.IsPlaying, "Stop() must release the voice.");
        }

        [UnityTest]
        public IEnumerator Play_WithUnknownKey_DoesNotThrowOrBreakLaterPlayback()
        {
            LogAssert.ignoreFailingMessages = true; // an unknown key may log a warning/error; it must not throw
            Assert.DoesNotThrow(() => _audio.Play("does.not.exist"));
            yield return null;

            Assert.DoesNotThrow(() => _audio.Play("sfx.hit"));
            yield return null;
            AudioPlaybackHandle handle = _audio.PlayClip(_clip);
            Assert.IsTrue(handle.IsValid);
        }

        // ------------------------------------------------------------ clip edits

        private AudioSource OnlySource()
        {
            var voices = new List<AudioVoiceDebugInfo>();
            _audio.GetActiveVoices(voices);
            return voices.Count == 1 ? voices[0].Source : null;
        }

        /// <summary>Runs the ticks the kernel normally drives, until the condition holds or the time is up.</summary>
        private IEnumerator TickUntil(System.Func<bool> condition, float timeout)
        {
            float end = Time.unscaledTime + timeout;
            while (!condition() && Time.unscaledTime < end)
            {
                yield return null;
                _audio.UnscaledTick(Time.unscaledDeltaTime);
            }
        }

        private AudioClipEntry AddEdited(string id, AudioClipEdit edit, bool loop = false, float crossfade = 0f)
        {
            edit.Clip = _clip;
            var entry = new AudioClipEntry { Id = id, DirectClip = _clip, CooldownSeconds = 0f, Loop = loop, LoopCrossfadeSeconds = crossfade };
            entry.ClipEdits.Add(edit);
            _library.Entries.Add(entry);
            return entry;
        }

        [UnityTest]
        public IEnumerator EditedClip_StartsAtTheTrim_AppliesPanAndFade_AndEndsAtTheTrim()
        {
            AddEdited("trimmed", new AudioClipEdit { TrimStart = 0.4f, TrimEnd = 0.3f, Pan = -0.5f, Volume = 0.5f, FadeIn = 0.1f });
            _audio.Play("trimmed");
            AudioSource source = OnlySource();
            Assert.IsNotNull(source);
            Assert.GreaterOrEqual(source.time, 0.39f, "Playback must start at the trimmed start.");
            Assert.AreEqual(-0.5f, source.panStereo, 1e-3f);
            Assert.AreEqual(0f, source.volume, 1e-3f, "The fade in starts silent.");

            yield return TickUntil(() => source.volume > 0.49f, 2f);
            Assert.AreEqual(0.5f, source.volume, 0.02f, "Full clip volume after the fade.");

            float began = Time.unscaledTime;
            yield return TickUntil(() => OnlySource() == null, 2f);
            Assert.IsNull(OnlySource(), "The voice must end at the trimmed end.");
            Assert.Less(Time.unscaledTime - began, 0.6f, "0.3 s are audible, not the whole second.");
            Assert.AreEqual(0f, source.panStereo, "A pooled source must not keep the pan.");
        }

        [UnityTest]
        public IEnumerator EditedClip_WaitsForItsDelay()
        {
            AddEdited("delayed", new AudioClipEdit { Delay = 0.2f });
            _audio.Play("delayed");
            AudioSource source = OnlySource();
            Assert.IsFalse(source.isPlaying);
            float began = Time.unscaledTime;
            yield return TickUntil(() => source.isPlaying, 2f);
            Assert.IsTrue(source.isPlaying);
            Assert.GreaterOrEqual(Time.unscaledTime - began, 0.1f);
        }

        [UnityTest]
        public IEnumerator LoopCrossfade_OverlapsPassesOnASecondSource_AndStopReleasesBoth()
        {
            AddEdited("loop", new AudioClipEdit { TrimEnd = 0.5f }, loop: true, crossfade: 0.15f);
            _audio.Play("loop");
            AudioSource first = OnlySource();
            yield return TickUntil(() => OnlySource() != first, 3f);
            AudioSource second = OnlySource();
            Assert.IsNotNull(second, "The loop must go on.");
            Assert.AreNotSame(first, second, "The next pass plays on its own source.");
            Assert.IsTrue(first.isPlaying, "The old pass is still fading out.");

            yield return TickUntil(() => !first.isPlaying, 2f);
            Assert.IsFalse(first.isPlaying);
            Assert.IsTrue(second.isPlaying);
            Assert.AreEqual(1f, second.volume, 0.01f);

            yield return TickUntil(() => OnlySource() != second, 3f); // inside the next overlap
            AudioSource third = OnlySource();
            yield return _audio.StopChannelAsync(AudioChannel.Sfx).ToCoroutine();
            Assert.IsNull(OnlySource());
            Assert.IsFalse(second.isPlaying);
            Assert.IsFalse(third.isPlaying);
        }

        [UnityTest]
        public IEnumerator Effects_AreSwitchedOffWhenTheSourceGoesBackToThePool()
        {
            var edit = new AudioClipEdit();
            edit.Effects.Add(new AudioFx { Type = AudioFxType.LowPass, A = 800f, B = 1f });
            AddEdited("muffled", edit, loop: true);
            _audio.Play("muffled");
            AudioSource source = OnlySource();
            var filter = source.GetComponent<AudioLowPassFilter>();
            Assert.IsTrue(filter != null && filter.enabled);
            Assert.AreEqual(800f, filter.cutoffFrequency, 1f);
            yield return null;
            _audio.StopChannelAsync(AudioChannel.Sfx).Forget();
            Assert.IsFalse(filter.enabled);
        }

        [UnityTest]
        public IEnumerator Echo_KeepsItsSourceRunningMuted_UntilTheTailIsOver()
        {
            var edit = new AudioClipEdit { TrimEnd = 0.8f };
            edit.Effects.Add(new AudioFx { Type = AudioFxType.Echo, A = 300f, B = 0f, C = 1f }); // one repeat after 0.3 s
            AddEdited("echo", edit);
            _audio.Play("echo");
            AudioSource source = OnlySource();
            yield return TickUntil(() => source.volume == 0f, 2f);
            Assert.AreEqual(0f, source.volume, "The clip itself has ended.");
            Assert.IsTrue(source.isPlaying, "A stopped source would cut the echo off.");
            yield return TickUntil(() => false, 0.15f);
            Assert.IsTrue(source.isPlaying, "The end scheduled for the clip must not stop the echo tail.");
            yield return TickUntil(() => OnlySource() == null, 2f);
            Assert.IsNull(OnlySource());
            Assert.IsFalse(source.isPlaying);
        }

        /// <summary>1 s: loud (1.0) before 0.2 s and after 0.5 s, quiet (0.25) in between.</summary>
        public static AudioClip LoudOutsideClip()
        {
            var samples = new float[44100];
            for (int i = 0; i < samples.Length; i++) samples[i] = i < 8820 || i >= 22050 ? 1f : 0.25f;
            AudioClip clip = AudioClip.Create("loud-outside", samples.Length, 1, 44100, false);
            clip.SetData(samples, 0);
            return clip;
        }

        [UnityTest]
        public IEnumerator TrimmedLoop_NeverPlaysTheCutParts()
        {
            AudioClip clip = LoudOutsideClip();
            var entry = new AudioClipEntry { Id = "trimmed.loop", DirectClip = clip, CooldownSeconds = 0f, Loop = true };
            entry.ClipEdits.Add(new AudioClipEdit { Clip = clip, TrimStart = 0.2f, TrimEnd = 0.5f });
            _library.Entries.Add(entry);
            var listener = new GameObject("listener", typeof(AudioListener));
            _audio.Play("trimmed.loop");
            AudioSource source = OnlySource();
            Assert.IsFalse(source.loop, "The native loop would wrap to 0 s, into the cut part.");
            // On the listener: it hears the mix, so passes that move to another pooled source are measured too.
            var probe = listener.AddComponent<AudioLevelProbe>();

            yield return TickUntil(() => false, 1.6f); // five passes of 0.3 s
            Object.Destroy(probe);
            Object.Destroy(listener);
            Object.Destroy(clip);
            Assert.Greater(probe.Buffers, 10, "The probe must have heard the source.");
            Assert.Greater(probe.Peak, 0.1f, "The kept part must be heard.");
            Assert.Less(probe.Peak, 0.5f, probe.LoudSamples + " samples of the cut parts were heard.");
            Assert.Less(probe.QuietSamplesAfterStart, 64, probe.QuietSamplesAfterStart + " silent samples: the loop has gaps between passes.");
        }

        // ------------------------------------------------------------ bug fixes

        [UnityTest]
        public IEnumerator StopChannelWithFade_LeavesASoundThatReusedAFinishedVoiceAlone()
        {
            AudioPlaybackHandle first = _audio.PlayClip(_clip, new AudioPlayOptions { Channel = AudioChannel.Sfx, Volume = 1f, Pitch = 1f, Loop = true });
            _audio.StopChannelAsync(AudioChannel.Sfx, 0.3f).Forget();
            first.Stop(); // ends during the fade; its voice object goes back to the pool
            AudioPlaybackHandle second = _audio.PlayClip(_clip, new AudioPlayOptions { Channel = AudioChannel.Sfx, Volume = 1f, Pitch = 1f, Loop = true });
            yield return TickUntil(() => false, 0.5f);
            Assert.IsTrue(second.IsPlaying, "The channel fade must not stop the sound started afterwards.");
            second.Stop();
        }

        [UnityTest]
        public IEnumerator CancelledChannelFade_StillReleasesTheVoices()
        {
            _audio.PlayClip(_clip, new AudioPlayOptions { Channel = AudioChannel.Sfx, Volume = 1f, Pitch = 1f, Loop = true });
            var cts = new System.Threading.CancellationTokenSource();
            UniTask stopping = _audio.StopChannelAsync(AudioChannel.Sfx, 2f, cts.Token);
            yield return null;
            cts.Cancel();
            yield return stopping.ToCoroutine();
            Assert.IsNull(OnlySource(), "A cancelled fade must not leave the voice playing forever.");
        }

        [Test]
        public void InvalidateLookups_MakesEntriesAddedFromCodePlayable()
        {
            Assert.IsFalse(_audio.Play("added.later").IsValid);
            _library.Entries.Add(new AudioClipEntry { Id = "added.later", DirectClip = _clip, CooldownSeconds = 0f });
            _library.InvalidateLookups();
            AudioPlaybackHandle handle = _audio.Play("added.later");
            Assert.IsTrue(handle.IsValid);
            handle.Stop();
        }

        // ------------------------------------------------------------ handle API

        [UnityTest]
        public IEnumerator PlayByKey_ReturnsAHandle_ThatPansPausesAndSeeks()
        {
            _library.Entries.Add(new AudioClipEntry { Id = "loop", DirectClip = _clip, Loop = true, CooldownSeconds = 0f });
            AudioPlaybackHandle handle = _audio.Play("loop");
            Assert.IsTrue(handle.IsValid);
            AudioSource source = OnlySource();

            handle.SetPan(0.7f);
            Assert.AreEqual(0.7f, source.panStereo, 1e-3f);

            handle.Seek(0.5f);
            Assert.AreEqual(0.5f, handle.Time, 0.02f);

            handle.Pause();
            yield return TickUntil(() => false, 0.2f);
            Assert.IsFalse(handle.IsPlaying);
            float pausedAt = handle.Time;
            yield return TickUntil(() => false, 0.2f);
            Assert.AreEqual(pausedAt, handle.Time, 0.01f, "A paused sound does not move.");

            handle.Resume();
            yield return TickUntil(() => handle.Time > pausedAt + 0.05f, 1f);
            Assert.IsTrue(handle.IsPlaying);
            handle.Stop();
            Assert.IsFalse(handle.IsPlaying);
            Assert.AreEqual(0f, handle.Time);
        }

        [Test]
        public void PlayClip_AppliesTheGivenClipSettings()
        {
            var edit = new AudioClipEdit { TrimStart = 0.3f, Pan = -0.4f };
            AudioPlaybackHandle handle = _audio.PlayClip(_clip, null, edit);
            AudioSource source = OnlySource();
            Assert.AreEqual(-0.4f, source.panStereo, 1e-3f);
            Assert.GreaterOrEqual(source.time, 0.29f);
            handle.Stop();
        }

        [UnityTest]
        public IEnumerator SoundLoadedByKey_UsesTheSettingsOfThatKey()
        {
            var audio = new AudioService(new SingleClipProvider(_clip), library: _library);
            audio.InitializeAsync(default).GetAwaiter().GetResult();
            try
            {
                var entry = new AudioClipEntry { Id = "remote", AddressablesKey = "sfx/remote", CooldownSeconds = 0f };
                entry.ClipEdits.Add(new AudioClipEdit { AddressablesKey = "sfx/remote", Pan = 0.6f, TrimStart = 0.4f });
                _library.Entries.Add(entry);
                _library.InvalidateLookups();

                yield return audio.PlayAsync("remote").ToCoroutine();
                var voices = new List<AudioVoiceDebugInfo>();
                audio.GetActiveVoices(voices);
                Assert.AreEqual(1, voices.Count);
                Assert.AreEqual(0.6f, voices[0].Source.panStereo, 1e-3f);
                Assert.GreaterOrEqual(voices[0].Source.time, 0.39f);
            }
            finally
            {
                audio.Dispose();
            }
        }

        // ------------------------------------------------------------ ducking

        [UnityTest]
        public IEnumerator DuckingSound_TurnsOtherChannelsDown_AndBackUp()
        {
            AudioPlaybackHandle music = _audio.PlayClip(_clip, new AudioPlayOptions { Channel = AudioChannel.Music, Volume = 1f, Pitch = 1f, Loop = true });
            AudioSource musicSource = OnlySource();
            _library.Entries.Add(new AudioClipEntry
            {
                Id = "line", DirectClip = _clip, Channel = AudioChannel.Voice, Loop = true, CooldownSeconds = 0f,
                DuckChannels = AudioChannelMask.Music | AudioChannelMask.Sfx, DuckVolume = 0.2f, DuckFadeSeconds = 0.1f
            });
            _library.InvalidateLookups(); // PlayClip above already built the id lookup
            AudioPlaybackHandle line = _audio.Play("line");

            yield return TickUntil(() => musicSource.volume < 0.21f, 1f);
            Assert.AreEqual(0.2f, musicSource.volume, 0.01f, "Music is ducked while the line plays.");
            Assert.AreEqual(0.2f, _audio.GetChannelDuck(AudioChannel.Sfx), 0.01f);
            Assert.AreEqual(1f, _audio.GetChannelDuck(AudioChannel.Voice), "The ducking sound is not ducked.");

            line.Stop();
            yield return TickUntil(() => musicSource.volume > 0.99f, 1f);
            Assert.AreEqual(1f, musicSource.volume, 0.01f, "Music comes back after the line.");
            music.Stop();
        }

        // ------------------------------------------------------------ intro / loop / outro

        private static AudioClip Tone(string name, float seconds, float value)
        {
            var samples = new float[(int)(seconds * 44100)];
            for (int i = 0; i < samples.Length; i++) samples[i] = value;
            AudioClip clip = AudioClip.Create(name, samples.Length, 1, 44100, false);
            clip.SetData(samples, 0);
            return clip;
        }

        [UnityTest]
        public IEnumerator IntroThenLoop_AndStopPlaysTheOutro()
        {
            var listener = new GameObject("listener", typeof(AudioListener));
            AudioClip intro = Tone("intro", 0.3f, 0.5f), outro = Tone("outro", 0.3f, 0.5f);
            _library.Entries.Add(new AudioClipEntry { Id = "boss", DirectClip = _clip, Loop = true, CooldownSeconds = 0f, IntroClip = intro, OutroClip = outro });
            try
            {
                AudioPlaybackHandle handle = _audio.Play("boss");
                AudioSource main = OnlySource();
                Assert.IsTrue(handle.IsPlaying, "Playing the intro counts as playing.");
                yield return TickUntil(() => false, 0.2f);
                Assert.AreEqual(0f, main.time, 1e-3f, "The loop waits for the intro.");

                yield return TickUntil(() => main.time > 0.1f, 1f);
                Assert.Greater(main.time, 0.1f, "The loop starts after the intro.");

                handle.Stop();
                Assert.IsTrue(handle.IsPlaying, "Stop plays the outro first.");
                Assert.AreSame(outro, OnlySource().clip);
                yield return TickUntil(() => !handle.IsPlaying, 1f);
                Assert.IsFalse(handle.IsPlaying, "The sound ends with its outro.");
                Assert.IsNull(OnlySource());

                handle = _audio.Play("boss");
                yield return TickUntil(() => false, 0.1f);
                handle.Stop();
                handle.Stop(); // a second Stop cuts the outro
                Assert.IsFalse(handle.IsPlaying);
            }
            finally
            {
                Object.Destroy(listener);
                Object.Destroy(intro);
                Object.Destroy(outro);
            }
        }

        // ------------------------------------------------------------ boost

        [UnityTest]
        public IEnumerator Boost_MakesTheClipLouderThanVolumeOne()
        {
            var listener = new GameObject("listener", typeof(AudioListener));
            AudioClip quiet = Tone("quiet", 1f, 0.2f);
            float plain = 0f, boosted = 0f;
            foreach (float db in new[] { 0f, 6f })
            {
                var entry = new AudioClipEntry { Id = "quiet" + db, DirectClip = quiet, Loop = true, CooldownSeconds = 0f };
                entry.ClipEdits.Add(new AudioClipEdit { Clip = quiet, BoostDb = db, Pan = db > 0f ? 0f : 0.0001f }); // both edited
                _library.Entries.Add(entry);
                _library.InvalidateLookups();
                AudioPlaybackHandle handle = _audio.Play("quiet" + db);
                var probe = OnlySource().gameObject.AddComponent<AudioLevelProbe>();
                yield return TickUntil(() => false, 0.3f);
                if (db > 0f) boosted = probe.Peak;
                else plain = probe.Peak;
                Object.Destroy(probe);
                handle.Stop();
                yield return null;
            }
            Object.Destroy(listener);
            Object.Destroy(quiet);
            Assert.Greater(plain, 0.05f, "The probe must hear the clip.");
            Assert.AreEqual(2f, boosted / plain, 0.1f, "+6 dB doubles the amplitude.");
        }

        // ------------------------------------------------------------ crowds: stealing, limits, emitters, priority

        private AudioPlayOptions Shot(Vector3 at, AudioVoiceSteal steal = AudioVoiceSteal.RejectNew, int polyphony = 0, Object emitter = null, float cooldown = 0f)
        {
            var opt = AudioPlayOptions.Default3D;
            opt.PitchVariance = 0f;
            opt.CooldownSeconds = cooldown;
            opt.MaxPolyphony = polyphony;
            opt.VoiceSteal = steal;
            opt.Emitter = emitter;
            opt.WorldPosition = at;
            opt.MaxDistance = 100f;
            return opt;
        }

        private int Voices()
        {
            var voices = new List<AudioVoiceDebugInfo>();
            _audio.GetActiveVoices(voices);
            return voices.Count;
        }

        [UnityTest]
        public IEnumerator Polyphony_RejectNewKeepsTheFirst_StealOldestKeepsTheLatest()
        {
            var listener = new GameObject("listener").transform;
            _audio.SetListener(listener);
            var reject = new AudioPlaybackHandle[5];
            for (int i = 0; i < 5; i++) reject[i] = _audio.Play("sfx.hit", Shot(Vector3.zero, AudioVoiceSteal.RejectNew, 3));
            Assert.IsTrue(reject[0].IsValid && reject[2].IsValid);
            Assert.IsFalse(reject[3].IsValid, "RejectNew drops the shots beyond the limit.");
            yield return _audio.StopChannelAsync(AudioChannel.Sfx).ToCoroutine();

            var steal = new AudioPlaybackHandle[5];
            for (int i = 0; i < 5; i++) steal[i] = _audio.Play("sfx.hit", Shot(Vector3.zero, AudioVoiceSteal.StealOldest, 3));
            Assert.IsTrue(steal[4].IsValid, "StealOldest always lets the newest shot through.");
            yield return TickUntil(() => Voices() == 3, 1f);
            Assert.AreEqual(3, Voices());
            Assert.IsFalse(steal[0].IsPlaying);
            Assert.IsFalse(steal[1].IsPlaying);
            Assert.IsTrue(steal[2].IsPlaying && steal[3].IsPlaying && steal[4].IsPlaying);
            Object.Destroy(listener.gameObject);
        }

        [UnityTest]
        public IEnumerator StealFarthest_GivesTheSlotToTheCloserShot_AndDropsAFarOne()
        {
            var listener = new GameObject("listener").transform;
            _audio.SetListener(listener);
            AudioPlaybackHandle far = _audio.Play("sfx.hit", Shot(new Vector3(30f, 0f, 0f), AudioVoiceSteal.StealFarthest, 3));
            AudioPlaybackHandle mid = _audio.Play("sfx.hit", Shot(new Vector3(20f, 0f, 0f), AudioVoiceSteal.StealFarthest, 3));
            AudioPlaybackHandle near = _audio.Play("sfx.hit", Shot(new Vector3(10f, 0f, 0f), AudioVoiceSteal.StealFarthest, 3));

            AudioPlaybackHandle closest = _audio.Play("sfx.hit", Shot(new Vector3(5f, 0f, 0f), AudioVoiceSteal.StealFarthest, 3));
            Assert.IsTrue(closest.IsValid);
            AudioPlaybackHandle tooFar = _audio.Play("sfx.hit", Shot(new Vector3(50f, 0f, 0f), AudioVoiceSteal.StealFarthest, 3));
            Assert.IsFalse(tooFar.IsValid, "A shot farther than all playing ones is dropped.");

            yield return TickUntil(() => !far.IsPlaying, 1f);
            Assert.IsFalse(far.IsPlaying, "The farthest shot made room.");
            Assert.IsTrue(mid.IsPlaying && near.IsPlaying && closest.IsPlaying);
            Object.Destroy(listener.gameObject);
        }

        [UnityTest]
        public IEnumerator ChannelVoiceLimit_CapsTheChannelAcrossDifferentSounds()
        {
            _audio.SetListener(null);
            _audio.SetChannelVoiceLimit(AudioChannel.Sfx, 4, AudioVoiceSteal.StealOldest);
            AudioClip[] clips = { Tone("a", 1f, 0.1f), Tone("b", 1f, 0.1f), Tone("c", 1f, 0.1f) };
            for (int i = 0; i < 12; i++) _audio.PlayClip(clips[i % 3], Shot(Vector3.zero));
            yield return TickUntil(() => Voices() <= 4, 1f);
            Assert.AreEqual(4, Voices());
            Assert.AreEqual(4, _audio.GetChannelVoiceCount(AudioChannel.Sfx));
            _audio.PlayClip(_clip, new AudioPlayOptions { Channel = AudioChannel.Ui, Volume = 1f, Pitch = 1f });
            Assert.AreEqual(5, Voices(), "Other channels are not affected.");
            foreach (AudioClip clip in clips) Object.Destroy(clip);
        }

        [Test]
        public void Cooldown_CountsPerEmitter()
        {
            var gunA = new GameObject("gunA");
            var gunB = new GameObject("gunB");
            try
            {
                Assert.IsTrue(_audio.Play("sfx.hit", Shot(Vector3.zero, emitter: gunA, cooldown: 1f)).IsValid);
                Assert.IsTrue(_audio.Play("sfx.hit", Shot(Vector3.zero, emitter: gunB, cooldown: 1f)).IsValid, "Another gun has its own rhythm.");
                Assert.IsFalse(_audio.Play("sfx.hit", Shot(Vector3.zero, emitter: gunA, cooldown: 1f)).IsValid, "The same gun is still cooling down.");
                Assert.IsTrue(_audio.Play("sfx.hit", Shot(Vector3.zero, cooldown: 1f)).IsValid, "No emitter: the id-wide cooldown, untouched by emitters.");
                Assert.IsFalse(_audio.Play("sfx.hit", Shot(Vector3.zero, cooldown: 1f)).IsValid);
            }
            finally
            {
                Object.Destroy(gunA);
                Object.Destroy(gunB);
            }
        }

        [Test]
        public void Priority_FollowsDistance_AndMusicComesFirst()
        {
            var listener = new GameObject("listener").transform;
            _audio.SetListener(listener);
            _audio.PlayClip(_clip, Shot(new Vector3(5f, 0f, 0f)));
            _audio.PlayClip(_clip, Shot(new Vector3(80f, 0f, 0f)));
            _audio.PlayMusicClip(_clip, 0f);
            var voices = new List<AudioVoiceDebugInfo>();
            _audio.GetActiveVoices(voices);
            AudioSource near = voices.Find(v => v.Source.transform.position.x == 5f).Source;
            AudioSource far = voices.Find(v => v.Source.transform.position.x == 80f).Source;
            AudioSource music = voices.Find(v => v.IsMusic).Source;
            Assert.Less(near.priority, far.priority);
            Assert.AreEqual(0, music.priority);
            Object.Destroy(listener.gameObject);
        }

        // ------------------------------------------------------------ review fixes

        [UnityTest]
        public IEnumerator ResumeOfASoundThatWasNeverPaused_KeepsTheIntroHandover()
        {
            AudioClip intro = Tone("intro", 0.3f, 0.5f);
            var entry = new AudioClipEntry { Id = "late", DirectClip = _clip, Loop = true, CooldownSeconds = 0f, IntroClip = intro };
            entry.ClipEdits.Add(new AudioClipEdit { Clip = _clip, Delay = 0.5f });
            _library.Entries.Add(entry);
            AudioPlaybackHandle handle = _audio.Play("late");
            AudioSource main = OnlySource();
            handle.Resume(); // also what PauseAll(false) does to every voice
            yield return TickUntil(() => false, 0.6f);
            Assert.AreEqual(0f, main.time, 1e-3f, "The loop starts after delay + intro (0.85 s), not earlier.");
            handle.Stop();
            Object.Destroy(intro);
        }

        [UnityTest]
        public IEnumerator PlayMusic_DuringItsOwnOutro_StartsTheMusicAgain()
        {
            AudioClip outro = Tone("outro", 0.3f, 0.5f);
            _library.Entries.Add(new AudioClipEntry { Id = "theme", DirectClip = _clip, Channel = AudioChannel.Music, Loop = true, OutroClip = outro });
            yield return _audio.PlayMusicAsync("theme", 0f).ToCoroutine();
            yield return _audio.StopChannelAsync(AudioChannel.Music).ToCoroutine(); // outro starts
            yield return _audio.PlayMusicAsync("theme", 0f).ToCoroutine();
            yield return TickUntil(() => false, 0.6f); // the outro is over
            var voices = new List<AudioVoiceDebugInfo>();
            _audio.GetActiveVoices(voices);
            Assert.IsTrue(voices.Exists(v => v.IsMusic && v.Source.clip == _clip && v.Source.isPlaying), "The music must be playing again.");
            Object.Destroy(outro);
        }

        [UnityTest]
        public IEnumerator RejectedPlays_DoNotAdvanceTheSequence()
        {
            AudioClip a = Tone("a", 1f, 0.1f), b = Tone("b", 1f, 0.1f), c = Tone("c", 1f, 0.1f);
            _library.Entries.Add(new AudioClipEntry
            {
                Id = "seq", Variations = new[] { a, b, c }, ClipPlayMode = AudioClipPlayMode.Sequence, CooldownSeconds = 0.2f, MaxPolyphony = 0
            });
            _audio.Play("seq");
            Assert.AreSame(a, OnlySource().clip);
            Assert.IsFalse(_audio.Play("seq").IsValid);
            Assert.IsFalse(_audio.Play("seq").IsValid);
            yield return _audio.StopChannelAsync(AudioChannel.Sfx).ToCoroutine();
            yield return TickUntil(() => false, 0.25f);
            _audio.Play("seq");
            Assert.AreSame(b, OnlySource().clip, "Plays refused by the cooldown must not use up b.");
            foreach (AudioClip clip in new[] { a, b, c }) Object.Destroy(clip);
        }

        [UnityTest]
        public IEnumerator StealFarthest_On2DSounds_LetsTheOldestGiveWay()
        {
            _audio.SetChannelVoiceLimit(AudioChannel.Ui, 2, AudioVoiceSteal.StealFarthest);
            var ui = new AudioPlayOptions { Channel = AudioChannel.Ui, Volume = 1f, Pitch = 1f, Loop = true };
            AudioPlaybackHandle first = _audio.PlayClip(_clip, ui);
            AudioPlaybackHandle second = _audio.PlayClip(_clip, ui);
            AudioPlaybackHandle third = _audio.PlayClip(_clip, ui);
            Assert.IsTrue(third.IsValid, "2D sounds are all at distance 0: the new one must still get a slot.");
            yield return TickUntil(() => !first.IsPlaying, 1f);
            Assert.IsFalse(first.IsPlaying);
            Assert.IsTrue(second.IsPlaying && third.IsPlaying);
        }

        [UnityTest]
        public IEnumerator ListenerPause_DoesNotCutATrimmedSound()
        {
            AddEdited("held", new AudioClipEdit { TrimStart = 0.1f, TrimEnd = 0.1f });
            AudioPlaybackHandle handle = _audio.Play("held");
            yield return TickUntil(() => false, 0.1f);
            AudioListener.pause = true;
            try
            {
                yield return TickUntil(() => false, 1f); // longer than the rest of the sound
            }
            finally
            {
                AudioListener.pause = false;
            }
            yield return TickUntil(() => false, 0.1f);
            Assert.IsTrue(handle.IsPlaying, "The rest of the sound plays after the listener resumes.");
            handle.Stop();
        }

        private sealed class SingleClipProvider : IAssetProvider
        {
            private readonly AudioClip _clip;
            public SingleClipProvider(AudioClip clip) => _clip = clip;
            public UniTask<AssetHandle<T>> LoadAsync<T>(string key, System.Threading.CancellationToken ct = default) where T : Object =>
                UniTask.FromResult(new AssetHandle<T>(_clip as T, null));
            public AssetHandle<T> LoadSync<T>(string key) where T : Object => new AssetHandle<T>(_clip as T, null);
            public bool TryGetCached<T>(string key, out T asset) where T : Object { asset = null; return false; }
            public UniTask<bool> ExistsAsync(string key, System.Threading.CancellationToken ct = default) => UniTask.FromResult(true);
            public UniTask<IReadOnlyList<AssetHandle<T>>> LoadByLabelAsync<T>(string label, System.Threading.CancellationToken ct = default) where T : Object =>
                UniTask.FromResult<IReadOnlyList<AssetHandle<T>>>(new List<AssetHandle<T>>());
            public UniTask PreloadAsync<T>(IEnumerable<string> keys, System.Threading.CancellationToken ct = default) where T : Object => UniTask.CompletedTask;
            public void ReleasePreloaded() { }
            public UniTask<long> GetDownloadSizeAsync(string keyOrLabel, System.Threading.CancellationToken ct = default) => UniTask.FromResult(0L);
            public UniTask DownloadDependenciesAsync(string keyOrLabel, System.IProgress<float> progress = null, System.Threading.CancellationToken ct = default) => UniTask.CompletedTask;
            public UniTask<int> UpdateCatalogsAsync(System.Threading.CancellationToken ct = default) => UniTask.FromResult(0);
            public UniTask<GameObject> InstantiateAsync(string key, Transform parent = null, System.Threading.CancellationToken ct = default) => UniTask.FromResult<GameObject>(null);
            public UniTask<GameObject> InstantiateAsync(string key, Vector3 position, Quaternion rotation, Transform parent = null, System.Threading.CancellationToken ct = default) => UniTask.FromResult<GameObject>(null);
            public UniTask<TComponent> InstantiateAsync<TComponent>(string key, Transform parent = null, System.Threading.CancellationToken ct = default) where TComponent : Component => UniTask.FromResult<TComponent>(null);
            public UniTask<TComponent> InstantiateAsync<TComponent>(string key, Vector3 position, Quaternion rotation, Transform parent = null, System.Threading.CancellationToken ct = default) where TComponent : Component => UniTask.FromResult<TComponent>(null);
            public void ReleaseInstance(GameObject instance) { }
            public IAssetScope CreateScope() => null;
            public void Dispose() { }
        }

        [UnityTest]
        public IEnumerator PausedVoice_DoesNotExpire()
        {
            _audio.Play("sfx.hit"); // one second long
            _audio.PauseAll(true);
            yield return TickUntil(() => false, 1.3f);
            Assert.IsNotNull(OnlySource(), "A paused sound must still be there after its length has passed.");
            _audio.PauseAll(false);
            yield return TickUntil(() => OnlySource() == null, 2f);
            Assert.IsNull(OnlySource());
        }

        [UnityTest]
        public IEnumerator ChannelVolume_ChangedDuringAFade_StaysInEffect()
        {
            var options = new AudioPlayOptions { Channel = AudioChannel.Sfx, Volume = 1f, Pitch = 1f, Loop = true, FadeInSeconds = 0.2f };
            _audio.PlayClip(_clip, options);
            AudioSource source = OnlySource();
            yield return null;
            _audio.SetChannelVolume(AudioChannel.Sfx, 0.25f);
            yield return TickUntil(() => false, 0.4f);
            Assert.AreEqual(0.25f, source.volume, 1e-3f);
        }

        [Test]
        public void DefaultHandle_IsInvalid_AndSafeToUse()
        {
            AudioPlaybackHandle handle = default;
            Assert.IsFalse(handle.IsValid);
            Assert.IsFalse(handle.IsPlaying);
            Assert.DoesNotThrow(() => handle.Stop());
            Assert.DoesNotThrow(() => handle.SetVolume(0.5f));
        }
    }

    /// <summary>Records the loudest sample an AudioSource outputs (after volume and pan, before later filters).</summary>
    [ExecuteAlways]
    public sealed class AudioLevelProbe : MonoBehaviour
    {
        public volatile float Peak;
        public volatile int Buffers;
        public volatile int LoudSamples;
        /// <summary>Near-silent samples after the first audible one (gaps in what should be continuous sound).</summary>
        public volatile int QuietSamplesAfterStart;
        private bool _started;

        private void OnAudioFilterRead(float[] data, int channels)
        {
            float peak = Peak;
            int loud = 0, quiet = 0;
            for (int i = 0; i < data.Length; i++)
            {
                float sample = data[i] < 0f ? -data[i] : data[i];
                if (sample > peak) peak = sample;
                if (sample > 0.5f) loud++;
                if (sample > 0.05f) _started = true;
                else if (_started) quiet++;
            }
            Peak = peak;
            LoudSamples += loud;
            QuietSamplesAfterStart += quiet;
            Buffers++;
        }
    }
}
