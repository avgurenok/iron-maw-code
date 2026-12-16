using Unity.Scripting.LifecycleManagement;
using Avgurenok.API;
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using VolumetricFogAndMist2;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// 🐞 Dev-only hotkeys for bisecting GPU problems in a running player without rebuilding
    /// (born from the WebGL context-loss hunt). Development builds and the Editor only; release
    /// builds don't compile this.
    ///
    ///   Alt+1..Alt+4 — toggle the active renderer's features by index (in the renderer's order),
    ///   Alt+5        — toggle every additional (non-directional) Light in loaded scenes,
    ///   Alt+6..Alt+9 — Volumetric Fog 2 sub-features on every fog volume: native lights,
    ///                  point lights, receive shadows, voids,
    ///   Alt+Minus    — all realtime shadows off/on (URP shadowDistance 0 / restored),
    ///   Alt+0        — log the current state.
    /// Alt+digits, not F-keys: in a browser F5 reloads the page and F11/F12 are taken.
    ///
    /// ⚠️ Several of these write to ASSETS (renderer features, the URP asset, fog profiles), and in
    /// the Editor asset changes outlive Play mode. So every value is recorded on its first change and
    /// ALL of them are put back in OnDestroy (leaving Play mode / quitting). There is exactly one
    /// instance: the first version used HideAndDontSave, which survived leaving Play mode, so each
    /// Play session added another listener. With 20 of them one key press toggled 20 times (an even
    /// count cancels itself out) and nothing could be switched back.
    /// </summary>
    public sealed partial class DevRenderToggles : MonoBehaviour
    {
        private static readonly Key[] FeatureKeys = { Key.Digit1, Key.Digit2, Key.Digit3, Key.Digit4 };

        [AutoStaticsCleanup]
        private static DevRenderToggles _instance;

        // Original values, recorded on the first change, restored on destroy.
        private readonly Dictionary<ScriptableRendererFeature, bool> _featureOriginals = new();
        private readonly Dictionary<VolumetricFogProfile, bool> _profileShadowOriginals = new();
        private readonly Dictionary<VolumetricFog, (bool native, bool point, bool voids)> _fogOriginals = new();
        private readonly List<Light> _disabledLights = new();
        private UniversalRenderPipelineAsset _shadowAsset;
        private float _savedShadowDistance = -1f;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        private static void Install()
        {
            if (!DevBuild.IsEnabled || _instance != null) return;

            var go = new GameObject(nameof(DevRenderToggles)) { hideFlags = HideFlags.HideInHierarchy };
            DontDestroyOnLoad(go); // destroyed when Play mode ends, unlike HideAndDontSave
            _instance = go.AddComponent<DevRenderToggles>();
        }

        private void Awake()
        {
            if (_instance != null && _instance != this) Destroy(gameObject);
        }

        private void OnDestroy()
        {
            if (_instance != this) return;
            RestoreAll();
            _instance = null;
        }

        private void Update()
        {
            Keyboard keyboard = Keyboard.current;
            if (keyboard == null || !keyboard.altKey.isPressed) return;

            for (int i = 0; i < FeatureKeys.Length; i++)
                if (keyboard[FeatureKeys[i]].wasPressedThisFrame)
                    ToggleFeature(i);

            if (keyboard[Key.Digit5].wasPressedThisFrame) ToggleAdditionalLights();
            if (keyboard[Key.Digit6].wasPressedThisFrame) ToggleFogFlag("native lights", f => f.enableNativeLights, (f, v) => f.enableNativeLights = v);
            if (keyboard[Key.Digit7].wasPressedThisFrame) ToggleFogFlag("point lights", f => f.enablePointLights, (f, v) => f.enablePointLights = v);
            if (keyboard[Key.Digit8].wasPressedThisFrame) ToggleFogShadows();
            if (keyboard[Key.Digit9].wasPressedThisFrame) ToggleFogFlag("voids", f => f.enableVoids, (f, v) => f.enableVoids = v);
            if (keyboard[Key.Minus].wasPressedThisFrame) ToggleShadows();
            if (keyboard[Key.Digit0].wasPressedThisFrame) LogState();
        }

        // ─── Renderer features ────────────────────────────────────────────────────

        private static List<ScriptableRendererFeature> Features()
        {
            var renderer = (GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset)?.scriptableRenderer;
            var features = typeof(ScriptableRenderer)
                .GetProperty("rendererFeatures", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                ?.GetValue(renderer) as List<ScriptableRendererFeature>;
            return features ?? new List<ScriptableRendererFeature>();
        }

        private void ToggleFeature(int index)
        {
            List<ScriptableRendererFeature> features = Features();
            if (index >= features.Count)
            {
                Debug.Log($"[DevRenderToggles] No renderer feature #{index} (renderer has {features.Count}).");
                return;
            }

            ScriptableRendererFeature feature = features[index];
            _featureOriginals.TryAdd(feature, feature.isActive);
            feature.SetActive(!feature.isActive);
            Debug.Log($"[DevRenderToggles] Alt+{1 + index}: '{feature.name}' -> {OnOff(feature.isActive)}");
        }

        // ─── Lights / shadows ─────────────────────────────────────────────────────

        private void ToggleAdditionalLights()
        {
            if (_disabledLights.Count > 0)
            {
                int count = ReenableLights();
                Debug.Log($"[DevRenderToggles] Alt+5: re-enabled {count} additional lights");
                return;
            }

            foreach (Light light in FindObjectsByType<Light>(FindObjectsInactive.Exclude))
            {
                if (light.type == LightType.Directional || !light.enabled) continue;
                light.enabled = false;
                _disabledLights.Add(light);
            }
            Debug.Log($"[DevRenderToggles] Alt+5: disabled {_disabledLights.Count} additional lights");
        }

        private int ReenableLights()
        {
            int count = _disabledLights.Count;
            foreach (Light light in _disabledLights)
                if (light != null) light.enabled = true;
            _disabledLights.Clear();
            return count;
        }

        private void ToggleShadows()
        {
            if (GraphicsSettings.currentRenderPipeline is not UniversalRenderPipelineAsset urp) return;

            if (_savedShadowDistance < 0f)
            {
                _shadowAsset = urp;
                _savedShadowDistance = urp.shadowDistance;
                urp.shadowDistance = 0f;
            }
            else
            {
                RestoreShadowDistance();
            }
            Debug.Log($"[DevRenderToggles] Alt+-: realtime shadows {OnOff(urp.shadowDistance > 0f)} (shadowDistance {urp.shadowDistance})");
        }

        private void RestoreShadowDistance()
        {
            if (_shadowAsset != null && _savedShadowDistance >= 0f)
                _shadowAsset.shadowDistance = _savedShadowDistance;
            _savedShadowDistance = -1f;
            _shadowAsset = null;
        }

        // ─── Volumetric Fog 2 ─────────────────────────────────────────────────────

        private void ToggleFogFlag(string what, Func<VolumetricFog, bool> read, Action<VolumetricFog, bool> write)
        {
            VolumetricFog[] fogs = FindObjectsByType<VolumetricFog>(FindObjectsInactive.Exclude);
            if (fogs.Length == 0) { Debug.Log($"[DevRenderToggles] fog {what}: no fog volumes"); return; }

            // One target state for all volumes (taken from the first), so mixed volumes converge.
            bool target = !read(fogs[0]);
            foreach (VolumetricFog fog in fogs)
            {
                _fogOriginals.TryAdd(fog, (fog.enableNativeLights, fog.enablePointLights, fog.enableVoids));
                write(fog, target);
                fog.UpdateMaterialProperties();
            }
            Debug.Log($"[DevRenderToggles] fog {what} -> {OnOff(target)} on {fogs.Length} fog volume(s)");
        }

        // Profiles are shared assets: flip each one once, never per volume.
        private void ToggleFogShadows()
        {
            VolumetricFog[] fogs = FindObjectsByType<VolumetricFog>(FindObjectsInactive.Exclude);
            var profiles = new HashSet<VolumetricFogProfile>();
            foreach (VolumetricFog fog in fogs)
                if (fog.profile != null) profiles.Add(fog.profile);
            if (profiles.Count == 0) { Debug.Log("[DevRenderToggles] fog receive shadows: no fog profiles"); return; }

            bool target = true;
            foreach (VolumetricFogProfile profile in profiles) { target = !profile.receiveShadows; break; }
            foreach (VolumetricFogProfile profile in profiles)
            {
                _profileShadowOriginals.TryAdd(profile, profile.receiveShadows);
                profile.receiveShadows = target;
            }
            foreach (VolumetricFog fog in fogs) fog.UpdateMaterialProperties();
            Debug.Log($"[DevRenderToggles] fog receive shadows -> {OnOff(target)} on {profiles.Count} profile(s)");
        }

        // ─── Restore / state ──────────────────────────────────────────────────────

        private void RestoreAll()
        {
            int restored = 0;
            foreach (var (feature, active) in _featureOriginals)
                if (feature != null) { feature.SetActive(active); restored++; }
            foreach (var (profile, receive) in _profileShadowOriginals)
                if (profile != null) { profile.receiveShadows = receive; restored++; }
            foreach (var (fog, flags) in _fogOriginals)
            {
                if (fog == null) continue;
                fog.enableNativeLights = flags.native;
                fog.enablePointLights = flags.point;
                fog.enableVoids = flags.voids;
                fog.UpdateMaterialProperties();
                restored++;
            }
            if (_savedShadowDistance >= 0f) { RestoreShadowDistance(); restored++; }
            restored += ReenableLights();

            _featureOriginals.Clear();
            _profileShadowOriginals.Clear();
            _fogOriginals.Clear();

            if (restored > 0) Debug.Log($"[DevRenderToggles] restored {restored} toggled value(s) to their originals");
        }

        private void LogState()
        {
            List<ScriptableRendererFeature> features = Features();
            var parts = new List<string>();
            for (int i = 0; i < features.Count; i++)
                parts.Add($"Alt+{1 + i} '{features[i].name}'={OnOff(features[i].isActive)}");
            float shadowDistance = (GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset)?.shadowDistance ?? -1f;
            Debug.Log($"[DevRenderToggles] {string.Join(", ", parts)}; shadowDistance {shadowDistance}; additional lights off: {_disabledLights.Count}");
        }

        private static string OnOff(bool on) => on ? "ON" : "OFF";
    }
}
