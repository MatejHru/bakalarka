using System.Collections.Generic;
using UnityEngine;

namespace Game
{
    internal enum GameSound { Jump, Land, Pickup, Hit, Alert, Shot, Encounter, Stomp, Victory }

    internal static class GameAudio
    {
        private const string MuteKey = "PlatformerSoundMuted";
        private static readonly Dictionary<GameSound, AudioClip> Clips = new();
        private static AudioSource _source;

        internal static bool Muted
        {
            get => PlayerPrefs.GetInt(MuteKey, 0) != 0;
            set
            {
                PlayerPrefs.SetInt(MuteKey, value ? 1 : 0);
                PlayerPrefs.Save();
                if (_source != null) _source.mute = value;
            }
        }

        internal static void Attach(MonoBehaviour owner)
        {
            _source = owner.gameObject.AddComponent<AudioSource>();
            _source.playOnAwake = false;
            _source.spatialBlend = 0f;
            _source.volume = 0.30f;
            _source.mute = Muted;
        }

        internal static void Play(GameSound sound)
        {
            if (_source == null || _source.mute) return;
            if (!Clips.TryGetValue(sound, out AudioClip clip) || clip == null)
                Clips[sound] = clip = CreateClip(sound);
            _source.PlayOneShot(clip);
        }

        private static AudioClip CreateClip(GameSound sound)
        {
            (float start, float end, float duration) = sound switch
            {
                GameSound.Jump => (320f, 550f, 0.12f),
                GameSound.Land => (135f, 65f, 0.09f),
                GameSound.Pickup => (640f, 1040f, 0.17f),
                GameSound.Hit => (220f, 80f, 0.22f),
                GameSound.Alert => (310f, 420f, 0.13f),
                GameSound.Shot => (230f, 110f, 0.13f),
                GameSound.Encounter => (95f, 185f, 0.48f),
                GameSound.Stomp => (190f, 620f, 0.18f),
                _ => (430f, 865f, 0.60f)
            };
            const int sampleRate = 22050;
            var samples = new float[Mathf.RoundToInt(sampleRate * duration)];
            float phase = 0f;
            for (int i = 0; i < samples.Length; i++)
            {
                float t = (float)i / (samples.Length - 1);
                phase += Mathf.Lerp(start, end, t) * (2f * Mathf.PI / sampleRate);
                float envelope = Mathf.Min(t * 24f, 1f) * (1f - t) * (1f - t);
                samples[i] = (Mathf.Sin(phase) + 0.18f * Mathf.Sin(phase * 2f)) * envelope * 0.65f;
            }
            var clip = AudioClip.Create(sound.ToString(), samples.Length, 1, sampleRate, false);
            clip.SetData(samples, 0);
            return clip;
        }
    }
}
