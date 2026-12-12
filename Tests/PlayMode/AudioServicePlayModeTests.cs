using System.Collections;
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
}
