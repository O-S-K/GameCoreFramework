using GameCore.Abstractions;
using UnityEngine;

namespace GameCore.Audio
{
    public sealed partial class AudioService
    {
        // ===========================
        // CLIP EDITS (trim, fades, delay, automation, effects) & CROSSFADED LOOPS
        // ===========================

        /// <summary>
        /// Sets up a voice whose playback is steered every frame. Plain voices (no edit, no loop crossfade) never get here
        /// and keep the cheap "expire at a known time" path.
        /// </summary>
        private void BeginManagedVoice(ActiveVoice voice, AudioClip clip, AudioClipEdit edit, AudioPlayOptions opt)
        {
            voice.Managed = true;
            voice.AutoRecycle = false;
            voice.Edit = edit;
            voice.Loop = opt.Loop;
            voice.FirstPass = true;

            voice.RegionStart = 0f;
            voice.RegionEnd = clip.length;
            edit?.GetRegion(clip.length, out voice.RegionStart, out voice.RegionEnd);

            float regionLength = voice.RegionEnd - voice.RegionStart;
            voice.LoopCrossfade = opt.Loop ? Mathf.Clamp(opt.LoopCrossfadeSeconds, 0f, regionLength * 0.5f / Mathf.Max(1f, voice.BasePitch)) : 0f;
            voice.DelayRemaining = edit != null ? Mathf.Max(0f, edit.Delay) : 0f;

            var source = voice.Source;
            // The native loop always wraps to the start of the file, so it is only used when nothing is trimmed. With a
            // crossfade the next pass is a second source, so the native loop must not wrap underneath it either.
            source.loop = opt.Loop && voice.LoopCrossfade <= 0f && voice.RegionStart <= 0f && voice.RegionEnd >= clip.length;
            if (edit != null && edit.NeedsFilters) AudioFxRack.Apply(source.gameObject, edit);
            SeekTo(source, voice.RegionStart);
            voice.LastPosition = voice.RegionStart;
            ApplyEdit(voice, voice.RegionStart);
        }

        private void TickManagedVoice(ActiveVoice voice, float deltaTime)
        {
            var source = voice.Source;
            if (source == null || voice.Paused || AudioListener.pause) return;

            if (voice.Finished)
            {
                voice.EffectTail -= deltaTime;
                if (voice.EffectTail <= 0f) ReleaseVoice(voice);
                return;
            }

            if (voice.IntroSource != null && !TickIntro(voice)) return;

            if (voice.DelayRemaining > 0f)
            {
                voice.DelayRemaining -= deltaTime;
                if (voice.DelayRemaining > 0f) return;
                voice.DelayRemaining = 0f;
                source.Play();
                ScheduleEnd(voice, voice.RegionStart);
                return;
            }

            if (voice.Seam)
            {
                // Until the scheduled next pass starts, the old source is the one being heard.
                if (AudioSettings.dspTime < voice.SeamStartDsp)
                {
                    ApplyEdit(voice, voice.TailSource.time);
                    return;
                }
                if (AudioSettings.dspTime >= voice.SeamStartDsp + SeamCleanupSeconds)
                {
                    ReturnSource(voice.TailSource);
                    voice.TailSource = null;
                    voice.Seam = false;
                }
            }
            else if (voice.TailSource != null)
            {
                voice.TailElapsed += deltaTime;
                if (voice.TailElapsed >= voice.LoopCrossfade)
                {
                    ReturnSource(voice.TailSource);
                    voice.TailSource = null;
                }
            }

            float position = source.time;
            bool backwards = source.pitch < 0f;
            bool ended = !source.isPlaying || (backwards ? position <= voice.RegionStart : position >= voice.RegionEnd);

            if (!voice.Loop)
            {
                if (ended)
                {
                    FinishVoice(voice);
                    return;
                }
            }
            else if (ended || position < voice.RegionStart)
            {
                position = backwards ? voice.RegionEnd : voice.RegionStart;
                SeekTo(source, position);
                if (!source.isPlaying) source.Play();
                voice.FirstPass = false;
            }
            else if (voice.LoopCrossfade > 0f && voice.TailSource == null && !backwards &&
                     voice.RegionEnd - position <= voice.LoopCrossfade * Mathf.Max(0.05f, source.pitch))
            {
                StartNextPass(voice);
                position = voice.RegionStart;
            }
            else if (voice.LoopCrossfade <= 0f && !source.loop && voice.TailSource == null && !backwards &&
                     (voice.RegionEnd - position) / Mathf.Max(0.05f, source.pitch) <= Mathf.Max(SeamLookahead, deltaTime * 3f))
            {
                StartSeam(voice, position);
                ApplyEdit(voice, position);
                return;
            }
            else if (position < voice.LastPosition)
            {
                voice.FirstPass = false; // the native loop wrapped
            }

            voice.LastPosition = position;
            ApplyEdit(voice, position);
            ScheduleEnd(voice, position);
        }

        private const double NoScheduledEnd = 1e9;

        /// <summary>
        /// Lets the audio clock stop the source at the end of the audible part, so the trimmed rest is never heard even when
        /// a frame comes late. Renewed every tick (the pitch may change); the tick then starts the next pass or finishes.
        /// </summary>
        private static void ScheduleEnd(ActiveVoice voice, float position)
        {
            var source = voice.Source;
            if (source == null) return;
            float pitch = source.pitch;
            // Checked before the loop flag: a finished voice loops muted for its effect tail and must not hit an old end.
            if (voice.Finished || voice.Paused || pitch <= 0f)
            {
                source.SetScheduledEndTime(AudioSettings.dspTime + NoScheduledEnd);
                return;
            }
            if (source.loop || voice.IntroSource != null || (voice.Seam && AudioSettings.dspTime < voice.SeamStartDsp)) return;
            source.SetScheduledEndTime(AudioSettings.dspTime + Mathf.Max(0f, voice.RegionEnd - position) / pitch);
        }

        /// <summary>Starts the next pass of a loop on a second source while the current one fades out.</summary>
        private void StartNextPass(ActiveVoice voice)
        {
            var current = voice.Source;
            var next = RentSourceLike(current, current.clip);
            if (voice.Edit != null && voice.Edit.NeedsFilters) AudioFxRack.Apply(next.gameObject, voice.Edit);
            SeekTo(next, voice.RegionStart);
            next.volume = 0f;
            next.Play();

            voice.TailSource = current;
            voice.TailElapsed = 0f;
            voice.Source = next;
            voice.FirstPass = false;
        }

        private const float SeamLookahead = 0.1f;
        private const double SeamCleanupSeconds = 0.05;
        private const double SeamMarginSeconds = 0.0015;

        /// <summary>
        /// Trimmed loop without crossfade: the next pass starts on a second source at the very sample the current pass is
        /// scheduled to end, so the loop has no gap even when a frame is late.
        /// </summary>
        private void StartSeam(ActiveVoice voice, float position)
        {
            var current = voice.Source;
            var next = RentSourceLike(current, current.clip);
            if (voice.Edit != null && voice.Edit.NeedsFilters) AudioFxRack.Apply(next.gameObject, voice.Edit);
            SeekTo(next, voice.RegionStart);
            // Sample position, not AudioSource.time: the handover must not let even a few samples of the cut part through.
            // The margin covers the skew between the reported position and the audio clock (about a millisecond).
            var clip = current.clip;
            double remaining = (Mathf.RoundToInt(voice.RegionEnd * clip.frequency) - current.timeSamples) / (double)clip.frequency;
            double seam = AudioSettings.dspTime + System.Math.Max(0.0, remaining - SeamMarginSeconds) / Mathf.Max(0.05f, current.pitch);
            current.SetScheduledEndTime(seam);
            next.PlayScheduled(seam);
            voice.TailSource = current;
            voice.Source = next;
            voice.Seam = true;
            voice.SeamStartDsp = seam;
            voice.FirstPass = false;
            voice.LastPosition = voice.RegionStart;
        }

        /// <summary>Drops a next pass that is scheduled but has not started; the current pass goes on as the voice's source.</summary>
        private void CancelSeam(ActiveVoice voice)
        {
            if (!voice.Seam) return;
            voice.Seam = false;
            if (AudioSettings.dspTime < voice.SeamStartDsp)
            {
                var pending = voice.Source;
                voice.Source = voice.TailSource;
                ReturnSource(pending);
            }
            else
            {
                ReturnSource(voice.TailSource);
            }
            voice.TailSource = null;
        }

        private void FinishVoice(ActiveVoice voice)
        {
            float tail = voice.Edit != null ? AudioFxRack.GetTailSeconds(voice.Edit.Effects) : 0f;
            if (tail <= 0f)
            {
                ReleaseVoice(voice);
                return;
            }
            // Stopping the source would silence its filters too. The volume sits in front of them, so a muted, looping
            // source feeds them silence while the echo or reverb rings out.
            voice.Finished = true;
            voice.EffectTail = tail;
            ApplyVoiceVolume(voice);
            ScheduleEnd(voice, 0f); // first: clears the end set for the clip
            voice.Source.loop = true;
            if (!voice.Source.isPlaying) voice.Source.Play();
        }

        private void ApplyEdit(ActiveVoice voice, float position)
        {
            if (voice.Edit != null)
            {
                float regionLength = voice.RegionEnd - voice.RegionStart;
                float offset = position - voice.RegionStart;
                voice.EnvelopeGain = voice.Edit.EvaluateGain(offset, regionLength, voice.FirstPass, !voice.Loop);
                voice.EditPitch = voice.Edit.EvaluatePitch(offset, regionLength);
                voice.Source.panStereo = Mathf.Clamp(voice.BasePan + voice.Edit.EvaluatePan(offset, regionLength), -1f, 1f);
            }
            ApplyVoicePitch(voice);
            ApplyVoiceVolume(voice);
        }

        private static void ApplyVoicePitch(ActiveVoice voice)
        {
            float pitch = Mathf.Clamp(voice.BasePitch * voice.EditPitch, -3f, 3f);
            voice.Source.pitch = pitch;
            if (voice.TailSource != null && !voice.InOutro) voice.TailSource.pitch = pitch;
            if (voice.IntroSource != null) voice.IntroSource.pitch = pitch;
        }

        /// <summary>The single place that writes AudioSource.volume: channel volume x fade x clip envelope x loop crossfade.</summary>
        private void ApplyVoiceVolume(ActiveVoice voice)
        {
            if (voice.Source == null) return;
            float volume = voice.Finished ? 0f : ComputeEffectiveVolume(voice) * voice.FadeGain * voice.EnvelopeGain;
            if (voice.IntroSource != null) voice.IntroSource.volume = ComputeEffectiveVolume(voice) * voice.FadeGain;
            if (voice.TailSource == null)
            {
                voice.Source.volume = volume;
                return;
            }
            // Equal power: the loudness stays constant through the overlap.
            if (voice.Seam)
            {
                // Hard handover on the audio clock: both at full level, one ends where the other starts.
                voice.Source.volume = volume;
                voice.TailSource.volume = volume;
                return;
            }
            float angle = Mathf.Clamp01(voice.TailElapsed / Mathf.Max(0.0001f, voice.LoopCrossfade)) * Mathf.PI * 0.5f;
            voice.Source.volume = volume * Mathf.Sin(angle);
            voice.TailSource.volume = volume * Mathf.Cos(angle);
        }

        private static void SeekTo(AudioSource source, float seconds)
        {
            var clip = source.clip;
            if (clip == null || clip.samples <= 0) return;
            source.timeSamples = Mathf.Clamp(Mathf.RoundToInt(seconds * clip.frequency), 0, clip.samples - 1);
        }
    }
}
