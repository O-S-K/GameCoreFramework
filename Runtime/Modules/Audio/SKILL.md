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

// 4. Clip variations: fill Variations[] in AudioClipEntry (AudioLibrarySO). ClipPlayMode picks the next one:
//    RandomNoRepeat (default), WeightedRandom (AudioClipEdit.Weight), Shuffle, Sequence, First.

// 5. Master & Channel Volume / Mute (auto-persisted to PlayerPrefs via IStorageService)
Core.Audio.SetMasterVolume(0.85f);
Core.Audio.SetChannelVolume(AudioChannel.Sfx, 0.8f);
Core.Audio.SetChannelMuted(AudioChannel.Music, true);
```

## Handles, ducking, intro / outro
```csharp
var h = Core.Audio.Play("sfx_engine_loop");    // handle is valid for sounds whose clip is in the library
h.SetPan(-0.3f); h.Seek(1.2f); h.Pause(); h.Resume(); float t = h.Time;
h.Stop();                                       // with an OutroClip: plays the outro; a second Stop cuts it
Core.Audio.PlayClip(clip, null, new AudioClipEdit { TrimStart = 0.1f, FadeOut = 0.3f }); // settings for a direct clip
```
- Ducking is data: set `DuckChannels` / `DuckVolume` / `DuckFadeSeconds` on the voice-line entry (or in `AudioPlayOptions`).
  A sound that ducks is never ducked itself.
- Intro / outro are entry fields (`IntroClip`, `OutroClip`), only used when playing by id. They play without the clip settings.
- After adding or renaming entries from code at runtime, call `library.InvalidateLookups()`.

## Many sounds at once (machine guns, crowds of soldiers)
```csharp
var opt = AudioPlayOptions.Default3D;
opt.MaxPolyphony = 6;                          // at most 6 of this id at once...
opt.VoiceSteal = AudioVoiceSteal.StealFarthest; // ...the farthest makes room (StealOldest for one rapid-fire gun)
opt.Emitter = soldierTransform;                // cooldown per soldier, not shared by every soldier
Core.Audio.PlayAtPosition("sfx_rifle", muzzle, opt);
```
- Channel caps: `AudioLibrarySO.VoiceLimits` (Sound Manager > Mixer) or `audioService.SetChannelVoiceLimit(AudioChannel.Sfx, 24)`.
- `AudioSource.priority` is set from the distance to the listener automatically; the player's own looping gun is best an entry
  with IntroClip / loop / OutroClip and one handle (`Play` on trigger down, `Stop` on release).

## Clip edits (trim, fades, effects...): edit data, not code
Open `GameCore > Audio > Audio Editor`. Settings are stored per clip in `AudioClipEntry.ClipEdits` and applied on every play by id.
- Loops with an audible seam: set `LoopCrossfadeSeconds` on the entry (also used by `PlayMusic`). It is heard in Play Mode, not in the editor preview.
- Fade in is heard on the first pass of a loop only; fade out is ignored while looping.
- Trims and loops of trimmed clips are accurate to one frame. For sample accuracy, use "Save as .wav" and play the new clip.
- Edits apply to clips assigned in the library, to `PlayClip(clip, options, edit)`, and to clips loaded by Addressables key
  (`AudioClipEdit.AddressablesKey`; the editor previews them on the clip at the key's asset path, or one you pick).
- `BoostDb` goes above volume 1 with an audio filter: no effect on WebGL, and the preview meter does not show it.
- Effects are Unity's audio filters: one per type, order fixed by Unity, silent no-op on WebGL. Use them on a few sounds, not on every SFX (CPU).
- `AudioService` needs its `UnscaledTick` for edited clips (the kernel calls it; a test must call it itself).

## Automatic Integrations
- Automatically pauses/resumes all voices when `AppBootstrapper.OnPauseChanged` fires.
- Uses `IAssetProvider` ref-counted cache when clips are loaded by Addressables key, or zero-latency `DirectClip` from `AudioLibrarySO`.
- Automatically routes `AudioSource.outputAudioMixerGroup` if configured in `AudioLibrarySO.ChannelMixers`.
