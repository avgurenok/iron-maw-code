using Unity.Scripting.LifecycleManagement;
using Avgurenok.API;
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Avgurenok.Editor
{
    /// <summary>
    /// Bakes per-snapshot AudioMixer effect values into WebAudioMixerProfileSO, the web mirror of the mixer
    /// (WebAudioMixerMirror + IronMawWebAudioFx.jslib). No runtime API exposes these values, so the table is
    /// baked in the editor, from the menu and automatically before every WebGL build, so the web can't drift.
    ///
    /// Values come from the same internal API the Audio Mixer window uses
    /// (AudioMixerEffectController.GetValueForParameter), which includes effect defaults missing from the
    /// snapshot YAML. If Unity renames those internals the baker fails loudly and the old profile stays.
    /// </summary>
    [NoAutoStaticsCleanup]
    public sealed class WebAudioMixerProfileBaker : IPreprocessBuildWithReport
    {
        private const string MENU = "IRON MAW/Build/Bake Web Audio Mixer Profile";
        private const BindingFlags BF = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        // Mixer group → web graph bus. Subgroups inherit the nearest known ancestor.
        private static readonly Dictionary<string, WebAudioBus> s_knownBuses = new()
        {
            { "Master", WebAudioBus.Master },
            { "WorldBus", WebAudioBus.World },
            { "SFX", WebAudioBus.Sfx },
            { "TrainAmbient", WebAudioBus.TrainAmbient },
            { "Void", WebAudioBus.Void },
            { "UI", WebAudioBus.Ui },
            { "BodyBus", WebAudioBus.Master },
            { "Music", WebAudioBus.Master },
            { "VoiceChat", WebAudioBus.Master },
        };

        public int callbackOrder => 0;

        public void OnPreprocessBuild(BuildReport report)
        {
            if (report.summary.platform != BuildTarget.WebGL) return;
            BakeAll(verbose: false);
        }

        [MenuItem(MENU)]
        private static void BakeFromMenu() => BakeAll(verbose: true);

        public static void BakeAll(bool verbose)
        {
            string[] guids = AssetDatabase.FindAssets("t:" + nameof(WebAudioMixerProfileSO));
            if (guids.Length == 0)
            {
                Debug.LogWarning($"[{nameof(WebAudioMixerProfileBaker)}] No {nameof(WebAudioMixerProfileSO)} in the project — web mixer effects will use defaults.");
                return;
            }

            foreach (string guid in guids)
            {
                var profile = AssetDatabase.LoadAssetAtPath<WebAudioMixerProfileSO>(AssetDatabase.GUIDToAssetPath(guid));
                if (profile == null) continue;
                if (profile.SourceMixer == null)
                {
                    Debug.LogError($"[{nameof(WebAudioMixerProfileBaker)}] {profile.name}: SourceMixer is not set.", profile);
                    continue;
                }

                string before = JsonUtility.ToJson(profile);
                Bake(profile);
                string after = JsonUtility.ToJson(profile);

                if (before != after)
                {
                    EditorUtility.SetDirty(profile);
                    AssetDatabase.SaveAssetIfDirty(profile);
                    Debug.Log($"[{nameof(WebAudioMixerProfileBaker)}] {profile.name}: re-baked from {profile.SourceMixer.name}.", profile);
                }
                else if (verbose)
                {
                    Debug.Log($"[{nameof(WebAudioMixerProfileBaker)}] {profile.name}: up to date.", profile);
                }
            }
        }

        private static void Bake(WebAudioMixerProfileSO profile)
        {
            object mixer = profile.SourceMixer;
            object master = Prop(mixer, "masterGroup");
            var snapshots = (Array)Prop(mixer, "snapshots");
            var start = (UnityEngine.Object)Prop(mixer, "startSnapshot");

            // name → group controller
            var groups = new Dictionary<string, object>();
            var mapping = new List<WebAudioMixerProfileSO.GroupBus>();
            Walk(master, WebAudioBus.Master, groups, mapping);

            var fxList = new List<WebAudioMixerProfileSO.SnapshotFx>();
            foreach (var snapshot in snapshots)
            {
                float P(string group, string effect, string param, float fallback) =>
                    ReadParam(mixer, groups, snapshot, group, effect, param, fallback);

                fxList.Add(new WebAudioMixerProfileSO.SnapshotFx
                {
                    Snapshot = ((UnityEngine.Object)snapshot).name,
                    MasterLowpassHz = P("Master", "Lowpass Simple", "Cutoff freq", 22000f),
                    DistortionLevel = P("Master", "Distortion", "Level", 0f),
                    ReverbDryMb = P("Master", "SFX Reverb", "Dry Level", 0f),
                    ReverbRoomMb = P("Master", "SFX Reverb", "Room", -10000f),
                    ReverbLateMb = P("Master", "SFX Reverb", "Reverb", -10000f),
                    ReverbDecaySeconds = P("Master", "SFX Reverb", "Decay Time", 1f),
                    WorldBusLowpassHz = P("WorldBus", "Lowpass Simple", "Cutoff freq", 22000f),
                    SfxLowpassHz = P("SFX", "Lowpass Simple", "Cutoff freq", 22000f),
                    TrainAmbientHighpassHz = P("TrainAmbient", "Highpass Simple", "Cutoff freq", 10f),
                    TrainAmbientLowpassHz = P("TrainAmbient", "Lowpass Simple", "Cutoff freq", 22000f),
                    VoidLowpassHz = P("Void", "Lowpass Simple", "Cutoff freq", 22000f),
                    UiLowpassHz = P("UI", "Lowpass Simple", "Cutoff freq", 22000f),
                });

                if (snapshot == (object)start)
                {
                    profile.CompressorThresholdDb = P("Master", "Compressor", "Threshold", 0f);
                    profile.CompressorAttackMs = P("Master", "Compressor", "Attack", 10f);
                    profile.CompressorReleaseMs = P("Master", "Compressor", "Release", 100f);
                    profile.CompressorMakeupDb = P("Master", "Compressor", "Make up gain", 0f);
                }
            }

            profile.StartSnapshot = start != null ? start.name : (fxList.Count > 0 ? fxList[0].Snapshot : "Clean");
            profile.Snapshots = fxList.ToArray();
            profile.Groups = mapping.ToArray();
            BakeLofi(profile);
        }

        /// <summary>
        /// Clips the player can contain: dependencies of the enabled build scenes, preloaded assets, Resources and Addressable groups.
        /// Clips outside the build would only add false length matches.
        /// </summary>
        internal static IEnumerable<string> CollectBuildClips()
        {
            var roots = new List<string>();
            foreach (EditorBuildSettingsScene s in EditorBuildSettings.scenes)
                if (s.enabled) roots.Add(s.path);
            foreach (var asset in PlayerSettings.GetPreloadedAssets())
                if (asset != null) roots.Add(AssetDatabase.GetAssetPath(asset));
            foreach (string guid in AssetDatabase.FindAssets("", new[] { "Assets" }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (path.Contains("/Resources/") && !AssetDatabase.IsValidFolder(path)) roots.Add(path);
            }
            // Addressable groups shipped with the player (the Music Pool): downloaded later, but they play, so they need lo-fi rates too.
            var addressables = UnityEditor.AddressableAssets.AddressableAssetSettingsDefaultObject.Settings;
            if (addressables != null)
                foreach (var group in addressables.groups)
                    if (group != null && group.GetSchema<UnityEditor.AddressableAssets.Settings.GroupSchemas.BundledAssetGroupSchema>() is { IncludeInBuild: true })
                        foreach (var entry in group.entries)
                            if (!string.IsNullOrEmpty(entry.AssetPath)) roots.Add(entry.AssetPath);

            var seen = new HashSet<string>();
            foreach (string dep in AssetDatabase.GetDependencies(roots.ToArray(), true))
                if (AssetDatabase.GetMainAssetTypeAtPath(dep) == typeof(AudioClip) && seen.Add(dep))
                    yield return dep;
        }

        // Matching tolerance of the jslib (seconds) plus margin: a default-rate clip this close to an exception is ambiguous.
        private const float LofiMatchSeconds = 0.25f;

        /// <summary>
        /// Desktop (Standalone) import rate per clip → default rate + exceptions by length, for the web lo-fi
        /// resampler. WebGL ignores import rates, so this is the only place the web learns them.
        /// </summary>
        private static void BakeLofi(WebAudioMixerProfileSO profile)
        {
            var clips = new List<(string path, float seconds, int rate)>();
            foreach (string path in CollectBuildClips())
            {
                if (AssetImporter.GetAtPath(path) is not AudioImporter importer) continue;
                var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(path);
                if (clip == null) continue;

                var s = importer.ContainsSampleSettingsOverride("Standalone")
                    ? importer.GetOverrideSampleSettings("Standalone")
                    : importer.defaultSampleSettings;
                int rate = s.sampleRateSetting == AudioSampleRateSetting.OverrideSampleRate ? (int)s.sampleRateOverride : 0;
                clips.Add((path, clip.length, rate));
            }

            var counts = new Dictionary<int, int>();
            foreach (var c in clips) counts[c.rate] = counts.TryGetValue(c.rate, out int n) ? n + 1 : 1;
            int defaultRate = 0, best = -1;
            foreach (var kv in counts)
                if (kv.Value > best) { best = kv.Value; defaultRate = kv.Key; }

            var exceptions = new List<WebAudioMixerProfileSO.LofiClip>();
            foreach (var c in clips)
                if (c.rate != defaultRate)
                    exceptions.Add(new WebAudioMixerProfileSO.LofiClip { Seconds = (float)Math.Round(c.seconds, 3), RateHz = c.rate, Path = c.path });
            exceptions.Sort((a, b) => a.Seconds.CompareTo(b.Seconds));

            foreach (var c in clips)
            {
                foreach (var e in exceptions)
                {
                    if (e.Path == c.path || e.RateHz == c.rate || Math.Abs(e.Seconds - c.seconds) > LofiMatchSeconds) continue;
                    Debug.LogWarning($"[{nameof(WebAudioMixerProfileBaker)}] Web lo-fi: '{c.path}' ({c.seconds:0.00} s, {c.rate} Hz) " +
                                     $"is as long as '{e.Path}' ({e.Seconds:0.00} s, {e.RateHz} Hz); the web will resample both at {e.RateHz} Hz. " +
                                     "Trim one of them by a fraction of a second to tell them apart.");
                }
            }

            profile.LofiDefaultRateHz = defaultRate;
            profile.LofiExceptions = exceptions.ToArray();
        }

        private static void Walk(object group, WebAudioBus inherited, Dictionary<string, object> groups, List<WebAudioMixerProfileSO.GroupBus> mapping)
        {
            string name = ((UnityEngine.Object)group).name;
            WebAudioBus bus = s_knownBuses.TryGetValue(name, out var known) ? known : inherited;
            groups[name] = group;
            mapping.Add(new WebAudioMixerProfileSO.GroupBus { Group = name, Bus = bus });

            foreach (var child in (Array)Prop(group, "children"))
                Walk(child, bus, groups, mapping);
        }

        private static float ReadParam(object mixer, Dictionary<string, object> groups, object snapshot,
            string groupName, string effectName, string param, float fallback)
        {
            if (!groups.TryGetValue(groupName, out var group)) return fallback;

            foreach (var effect in (Array)Prop(group, "effects"))
            {
                if ((string)Prop(effect, "effectName") != effectName) continue;
                if ((bool)Prop(effect, "bypass")) return fallback; // bypassed effect = neutral
                var method = effect.GetType().GetMethod("GetValueForParameter", BF)
                    ?? throw new MissingMethodException("AudioMixerEffectController.GetValueForParameter");
                return (float)method.Invoke(effect, new[] { mixer, snapshot, param });
            }
            return fallback;
        }

        private static object Prop(object target, string name)
        {
            var p = target.GetType().GetProperty(name, BF)
                ?? throw new MissingMemberException(target.GetType().Name, name);
            return p.GetValue(target);
        }
    }
}
