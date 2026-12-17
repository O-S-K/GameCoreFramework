using System;
using UnityEngine;

namespace GameCore.Audio
{
    public sealed partial class AudioService
    {
        // ===========================
        // INTRO -> LOOP -> OUTRO
        // ===========================

        /// <summary>Lead time for sample-accurate scheduling: the audio thread needs the start time before it is reached.</summary>
        private const double ScheduleLead = 0.05;
        private const float OutroCrossfadeSeconds = 0.08f;

        /// <summary>Plays the intro, and schedules the main clip on the audio clock to start on the intro's last sample.</summary>
        private void StartWithIntro(ActiveVoice voice, AudioClip intro)
        {
            var main = voice.Source;
            var introSource = RentSourceLike(main, intro);
            double start = AudioSettings.dspTime + ScheduleLead + voice.DelayRemaining;
            voice.DelayRemaining = 0f;
            voice.IntroSource = introSource;
            voice.MainStartDsp = start + ClipSeconds(intro) / Mathf.Max(0.05f, Mathf.Abs(main.pitch));
            ApplyVoiceVolume(voice);
            introSource.PlayScheduled(start);
            main.PlayScheduled(voice.MainStartDsp);
        }

        /// <summary>Returns true once the intro is over and the main clip runs on its own.</summary>
        private bool TickIntro(ActiveVoice voice)
        {
            if (AudioSettings.dspTime < voice.MainStartDsp)
            {
                ApplyVoiceVolume(voice);
                return false;
            }
            ReturnSource(voice.IntroSource);
            voice.IntroSource = null;
            voice.LastPosition = voice.Source.time;
            return true;
        }

        /// <summary>The audio clock runs on during a pause, so the main clip is held back and scheduled again on resume.</summary>
        private void RescheduleAfterIntro(ActiveVoice voice, bool paused)
        {
            var intro = voice.IntroSource;
            if (paused)
            {
                if (AudioSettings.dspTime >= voice.MainStartDsp)
                {
                    ReturnSource(intro); // the main clip has already taken over
                    voice.IntroSource = null;
                }
                else
                {
                    voice.Source.Stop();
                }
                return;
            }
            double remaining = Math.Max(0.0, ClipSeconds(intro.clip) - intro.time) / Mathf.Max(0.05f, Mathf.Abs(intro.pitch));
            voice.MainStartDsp = AudioSettings.dspTime + remaining;
            SeekTo(voice.Source, voice.RegionStart);
            voice.Source.PlayScheduled(voice.MainStartDsp);
        }

        /// <summary>
        /// Stop request on a sound with an outro: the outro starts now, the current clip fades out under it and the voice
        /// ends with the outro. Returns false when there is no outro to play (no outro, already in it, paused or ending).
        /// </summary>
        private bool TryBeginOutro(ActiveVoice voice)
        {
            if (voice.Outro == null || voice.InOutro || voice.Finished || voice.Paused || voice.Source == null) return false;

            CancelSeam(voice);
            AudioClip outro = voice.Outro;
            bool mainStarted = voice.IntroSource == null || AudioSettings.dspTime >= voice.MainStartDsp;
            var current = voice.Source;
            if (voice.IntroSource != null)
            {
                if (!mainStarted)
                {
                    current.Stop(); // scheduled but not started: let the intro be what fades out
                    var intro = voice.IntroSource;
                    voice.IntroSource = null;
                    ReturnSource(current);
                    current = intro;
                }
                else
                {
                    ReturnSource(voice.IntroSource);
                    voice.IntroSource = null;
                }
            }
            if (voice.TailSource != null) ReturnSource(voice.TailSource);

            var next = RentSourceLike(current, outro);
            next.panStereo = voice.BasePan;
            voice.TailSource = current;
            voice.TailElapsed = 0f;
            voice.LoopCrossfade = OutroCrossfadeSeconds;
            voice.Source = next;
            voice.InOutro = true;
            voice.Managed = true;
            voice.AutoRecycle = false;
            voice.Edit = null;
            voice.Loop = false;
            voice.FirstPass = true;
            voice.RegionStart = 0f;
            voice.RegionEnd = outro.length;
            voice.LastPosition = 0f;
            voice.DelayRemaining = 0f;
            voice.EnvelopeGain = 1f;
            voice.EditPitch = 1f;
            ApplyVoicePitch(voice);
            ApplyVoiceVolume(voice);
            next.Play();
            ScheduleEnd(voice, 0f);
            return true;
        }

        /// <summary>A pooled source set up like <paramref name="template"/> (routing, pitch, pan, 3D) to play another clip.</summary>
        private AudioSource RentSourceLike(AudioSource template, AudioClip clip)
        {
            var source = RentSource();
            source.outputAudioMixerGroup = template.outputAudioMixerGroup;
            source.clip = clip;
            source.loop = false;
            source.pitch = template.pitch;
            source.panStereo = template.panStereo;
            source.transform.position = template.transform.position;
            source.spatialBlend = template.spatialBlend;
            source.minDistance = template.minDistance;
            source.maxDistance = template.maxDistance;
            source.rolloffMode = template.rolloffMode;
            source.dopplerLevel = template.dopplerLevel;
            source.priority = template.priority;
            source.volume = 0f;
            return source;
        }

        private static double ClipSeconds(AudioClip clip) => clip.frequency > 0 ? (double)clip.samples / clip.frequency : 0.0;
    }
}
