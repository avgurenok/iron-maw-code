using System;
using UnityEngine;

namespace Avgurenok.API
{
    /// <summary>
    /// Web mixer-mirror bus: where a Unity audio channel connects in the browser graph.
    /// Values are part of the protocol with IronMawWebAudioFx.jslib; do not renumber.
    /// </summary>
    public enum WebAudioBus : byte
    {
        /// <summary>Straight into the Master chain: Music, BodyBus, MonsterSFX, Voice*, unknown groups.</summary>
        Master = 0,
        /// <summary>WorldBus without its own subgroup.</summary>
        World = 1,
        /// <summary>SFX → WorldBus.</summary>
        Sfx = 2,
        /// <summary>TrainAmbient → WorldBus.</summary>
        TrainAmbient = 3,
        Void = 4,
        Ui = 5,
    }

    /// <summary>
    /// Baked AudioMixer mirror for the web build. On Web the Unity mixer only applies group volumes;
    /// effects (snapshot Master lowpass/distortion/reverb, bus filters) are reproduced by
    /// IronMawWebAudioFx.jslib with native Web Audio nodes. Per-snapshot effect values are not
    /// readable at runtime, so an editor baker captures them (menu item and before every WebGL build).
    /// Do not edit by hand: the next bake overwrites it. Edit the mixer instead.
    /// </summary>
    [CreateAssetMenu(menuName = "IRON MAW/Audio/Web Audio Mixer Profile", fileName = "WebAudioMixerProfile")]
    public class WebAudioMixerProfileSO : ScriptableObject
    {
        [Serializable]
        public struct SnapshotFx
        {
            public string Snapshot;

            [Header("Master")]
            public float MasterLowpassHz;
            public float DistortionLevel;
            [Tooltip("SFX Reverb, millibels (I3DL2).")]
            public float ReverbDryMb;
            public float ReverbRoomMb;
            public float ReverbLateMb;
            public float ReverbDecaySeconds;

            [Header("Buses")]
            public float WorldBusLowpassHz;
            public float SfxLowpassHz;
            public float TrainAmbientHighpassHz;
            public float TrainAmbientLowpassHz;
            public float VoidLowpassHz;
            public float UiLowpassHz;
        }

        [Serializable]
        public struct GroupBus
        {
            public string Group;
            public WebAudioBus Bus;
        }

        [Tooltip("Source mixer for the baker. Not read at runtime.")]
        public UnityEngine.Audio.AudioMixer SourceMixer;

        public string StartSnapshot = "Clean";
        public SnapshotFx[] Snapshots = Array.Empty<SnapshotFx>();
        public GroupBus[] Groups = Array.Empty<GroupBus>();

        [Header("Master compressor (constant across snapshots)")]
        public float CompressorThresholdDb = -6f;
        public float CompressorAttackMs = 10f;
        public float CompressorReleaseMs = 100f;
        public float CompressorMakeupDb;

        [Serializable]
        public struct LofiClip
        {
            [Tooltip("Clip length in seconds; the web matches decoded buffers within ±0.25 s.")]
            public float Seconds;
            public int RateHz;
            [Tooltip("Asset path, for humans only.")]
            public string Path;
        }

        // WebGL forces every clip to AAC 44.1 kHz and ignores the import sample rate, which is what gives desktop
        // its lo-fi sound (FMOD plays the low-rate clip with linear interpolation). The jslib re-creates that
        // once per decoded clip. Baked from the import settings before every WebGL build.
        [Header("Desktop sample rate emulation (baked)")]
        [Tooltip("Desktop import rate of most clips; every decoded web clip is resampled through it. 0 = off.")]
        public int LofiDefaultRateHz = 11025;
        [Tooltip("Clips whose desktop rate differs from the default (0 = keep), matched by length.")]
        public LofiClip[] LofiExceptions = Array.Empty<LofiClip>();

        /// <summary>"default;seconds:rate,seconds:rate" for IronMawWebAudioFx_SetLofi.</summary>
        public string LofiConfig()
        {
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            var sb = new System.Text.StringBuilder(LofiDefaultRateHz.ToString(ci)).Append(';');
            for (int i = 0; i < LofiExceptions.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(LofiExceptions[i].Seconds.ToString("0.###", ci)).Append(':').Append(LofiExceptions[i].RateHz.ToString(ci));
            }
            return sb.ToString();
        }

        public bool TryGetSnapshot(string name, out SnapshotFx fx)
        {
            foreach (var s in Snapshots)
            {
                if (s.Snapshot != name) continue;
                fx = s;
                return true;
            }
            fx = default;
            return false;
        }
    }
}
