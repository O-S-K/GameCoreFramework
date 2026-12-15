---
name: gamecore-audio
description: How to play BGM cross-fades, anti-spam pooled SFX (Cooldown + MaxPolyphony), pitch-randomized and 3D spatial audio, AudioMixerGroup routing, and AudioLibrarySO.
---

# GameCore.Audio Skill

## Setup
```csharp
container.Install(new AudioModuleInstaller(audioLibrarySO, initialPoolSize: 16));
```

## Common Usage
```csharp
// 1. 2D & BGM Cross-fade (fire-and-forget, no .Forget() needed)
Core.Audio.PlayMusic("bgm_boss", crossFadeSeconds: 0.8f, volume: 0.7f);
Core.Audio.Play("sfx_hit");

// 2. 3D at a fixed point or following a moving Transform (stops automatically when the target is destroyed!)
Core.Audio.PlayAtPosition("sfx_gunshot", muzzlePos, AudioPlayOptions.Default3D);
Core.Audio.PlayAttached("sfx_missile_loop", missileTransform, AudioPlayOptions.Default3D);

// 3. Play an AudioClip straight from the Inspector & control it with an AudioPlaybackHandle (pool-safe)
var opt3D = AudioPlayOptions.Default3D;
opt3D.Loop = true;
opt3D.MinDistance = 3f;
opt3D.MaxDistance = 45f;
var handle = Core.Audio.PlayClipAttached(engineClip, carTransform, opt3D);
handle.SetPitch(1.35f);
handle.Stop(fadeOutSeconds: 0.25f);

// 4. Random Clip Variations: fill the Variations[] array in AudioClipEntry (AudioLibrarySO) to randomize without repeating the same clip twice in a row!

// 5. Master & Channel Volume / Mute (auto-persisted to PlayerPrefs via IStorageService)
Core.Audio.SetMasterVolume(0.85f);
Core.Audio.SetChannelVolume(AudioChannel.Sfx, 0.8f);
Core.Audio.SetChannelMuted(AudioChannel.Music, true);
```

## Automatic Integrations
- Automatically pauses/resumes all voices when `AppBootstrapper.OnPauseChanged` fires.
- Uses `IAssetProvider` ref-counted cache when clips are loaded by Addressables key, or zero-latency `DirectClip` from `AudioLibrarySO`.
- Automatically routes `AudioSource.outputAudioMixerGroup` if configured in `AudioLibrarySO.ChannelMixers`.
