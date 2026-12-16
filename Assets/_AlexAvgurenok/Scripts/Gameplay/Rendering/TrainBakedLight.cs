using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Baked train interior light that never drops out. Realtime interior lamps can be culled by URP's
    /// per-frame light limit or clipped by InteriorLightVolumes, so their light is baked into a lightmap
    /// (IRON MAW/Train/Bake Interior Light) and fed to PSX Lit without a MaterialPropertyBlock (which would
    /// take every renderer out of the SRP Batcher): the lightmap is a global texture and the UV2 scale/offset
    /// rides in the built-in per-draw Renderer.lightmapScaleOffset (unity_LightmapST) with a NEGATIVE x scale
    /// marking a baked renderer (default (1,1,0,0) = not baked). The shader adds the lightmap and skips realtime interior lamps on these
    /// renderers; those lamps remain for guests and their shadows (see Shaders/Lighting/TrainBakedLight.hlsl).
    /// Data is written only by LocomotiveLightBaker; rebake when the model's UV2 changes.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    public class TrainBakedLight : MonoBehaviour
    {
        [Serializable]
        public struct Entry
        {
            public Renderer Renderer;
            public int Lightmap; // Index into _lightmaps.
            public Vector4 ScaleOffset;
        }

        [SerializeField] private Texture2D[] _lightmaps = Array.Empty<Texture2D>();
        [SerializeField] private Entry[] _entries = Array.Empty<Entry>();

        private static readonly int LightmapId = Shader.PropertyToID("_PSX_TrainLightmap");
        private static readonly Vector4 NotBaked = new(1f, 1f, 0f, 0f);

        private void OnEnable() => Apply(true);

        private void OnDisable() => Apply(false);

        /// <summary>Shader encoding of a baked renderer's UV2 scale/offset (see TrainBakedLight.hlsl).</summary>
        public static Vector4 Encode(Vector4 scaleOffset) => new(-scaleOffset.x, scaleOffset.y, scaleOffset.z, scaleOffset.w);

        private void Apply(bool on)
        {
            if (_lightmaps.Length > 1)
                Debug.LogError($"[TrainBakedLight] {_lightmaps.Length} lightmaps baked, the shader reads one; raise the bake atlas size.", this);
            if (on && _lightmaps.Length > 0 && _lightmaps[0] != null)
                Shader.SetGlobalTexture(LightmapId, _lightmaps[0]);

            foreach (Entry e in _entries)
            {
                if (e.Renderer == null || e.Lightmap != 0) continue;
                Vector4 st = on ? Encode(e.ScaleOffset) : NotBaked;
                // Not serialized by Unity for unlit-baked renderers, so this never dirties a scene.
                e.Renderer.lightmapScaleOffset = st;
            }
        }
    }
}
