using Unity.Scripting.LifecycleManagement;
using Avgurenok.API;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Audio;

namespace Avgurenok.Core
{
    /// <summary>
    /// Tells the browser graph WHOSE sound a channel is. Unity's WebGL backend (Audio.js) only passes volume, pitch,
    /// position and spatialBlend per channel, so the bus and low-pass level are encoded in spatialBlend's low bits;
    /// IronMawWebAudioFx.jslib intercepts channel.set3D, decodes the tag, hands Unity the clean value and routes
    /// the channel. Protocol (mirrored in the jslib, change both together):
    ///   code = 1 + bus + 8 * cutoffIndex  (1..64, 0 = untagged)
    ///   eps = 2^-17;  blend ~ 1 -> 1 - code*eps;  otherwise -> round(blend*64)/64 + code*eps
    /// Max shift 64*eps ~ 0.0005 is inaudible and below SourcePool's 2D threshold (0.001).
    /// WebGL player only; no-op in the Editor and on desktop.
    /// </summary>
    public static partial class WebAudioSourceTag
    {
        public const float EPSILON = 1f / 131072f; // 2^-17
        private const float GRID = 64f;
        private const int MAX_CODE = 64;

        /// <summary>Low-pass levels in Hz; index 0 = no filter. Must match CUTOFFS in the jslib.</summary>
        public static readonly float[] Cutoffs = { 0f, 5000f, 3000f, 2000f, 1400f, 1000f, 700f, 400f };

        [AutoStaticsCleanup]
        private static readonly Dictionary<AudioMixerGroup, WebAudioBus> s_groupBus = new();
        [AutoStaticsCleanup]
        private static Dictionary<string, WebAudioBus> s_busByGroupName;

        public static bool IsActive
        {
            get
            {
#if UNITY_WEBGL && !UNITY_EDITOR
                return s_busByGroupName != null;
#else
                return false;
#endif
            }
        }

        public static void Configure(WebAudioMixerProfileSO profile)
        {
            s_groupBus.Clear();
            s_busByGroupName = new Dictionary<string, WebAudioBus>();
            if (profile == null) return;
            foreach (var g in profile.Groups)
                if (!string.IsNullOrEmpty(g.Group)) s_busByGroupName[g.Group] = g.Bus;
        }

        /// <summary>
        /// Tags the source from its mixer group and AudioLowPassFilter. Call after spatialBlend/group/filter are set
        /// and before Play so the first frame is routed correctly; a late tag also works (the jslib reroutes).
        /// </summary>
        public static void Apply(AudioSource source)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            if (s_busByGroupName == null || source == null) return;

            int code = 1 + (int)ResolveBus(source.outputAudioMixerGroup) + 8 * ResolveCutoffIndex(source);
            float current = source.spatialBlend;
            float tagged = Encode(Decode(current, out _), code);
            if (current != tagged) source.spatialBlend = tagged;
#endif
        }

        public static float Encode(float clean, int code)
        {
            code = Mathf.Clamp(code, 0, MAX_CODE);
            if (clean >= 1f - 0.5f / GRID) return 1f - code * EPSILON;
            float q = Mathf.Round(Mathf.Clamp01(clean) * GRID) / GRID;
            if (q >= 1f) return 1f - code * EPSILON;
            return q + code * EPSILON;
        }

        /// <summary>Returns the clean blend; code = 0 when untagged.</summary>
        public static float Decode(float value, out int code)
        {
            code = 0;
            if (value > 1f - (MAX_CODE + 8) * EPSILON)
            {
                int c = Mathf.RoundToInt((1f - value) / EPSILON);
                if (c >= 1 && c <= MAX_CODE) code = c;
                return code > 0 || value >= 1f ? 1f : value;
            }

            float q = Mathf.Floor(value * GRID) / GRID;
            float rest = (value - q) / EPSILON;
            int r = Mathf.RoundToInt(rest);
            if (r >= 1 && r <= MAX_CODE && Mathf.Abs(rest - r) < 0.25f)
            {
                code = r;
                return q;
            }
            return value;
        }

        private static WebAudioBus ResolveBus(AudioMixerGroup group)
        {
            if (group == null) return WebAudioBus.Master;
            if (s_groupBus.TryGetValue(group, out var bus)) return bus;
            bus = s_busByGroupName.TryGetValue(group.name, out var b) ? b : WebAudioBus.Master;
            s_groupBus[group] = bus;
            return bus;
        }

        private static int ResolveCutoffIndex(AudioSource source)
        {
            if (!source.TryGetComponent(out AudioLowPassFilter filter) || !filter.enabled) return 0;
            float hz = filter.cutoffFrequency;
            if (hz >= 12000f) return 0;

            // Nearest level on a log scale, matching how the ear hears.
            int best = 1;
            float bestDist = float.MaxValue;
            float logHz = Mathf.Log(hz);
            for (int i = 1; i < Cutoffs.Length; i++)
            {
                float d = Mathf.Abs(Mathf.Log(Cutoffs[i]) - logHz);
                if (d < bestDist) { bestDist = d; best = i; }
            }
            return best;
        }
    }
}
