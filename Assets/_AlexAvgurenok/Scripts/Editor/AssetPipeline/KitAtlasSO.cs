using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Avgurenok.Editor
{
    /// <summary>Glow is retired (glowing parts keep their own Unlit materials); kept so serialized values stay valid.</summary>
    public enum KitAtlasMode { Pixel, Vertex, Glow }

    /// <summary>
    /// Kit atlas table (editor-only asset): one palette entry per former material of the locomotive, station kit and
    /// power line. The models carry the entry index in vertex alpha and use one of three materials (IM_AtlasPixel /
    /// IM_AtlasVertex / IM_AtlasGlow); the entry gives texture slice, tint, snow and the rest (see PSXLitInput, _PSX_ATLAS).
    /// Editing a tint, snow or strength here rewrites the palette texture at once (no re-export).
    /// Texture, ST or mode changes need IRON MAW/Materials/Kit Atlas/Bake and a Blender re-export (ST is baked into UVs).
    /// </summary>
    [CreateAssetMenu(menuName = "IRON MAW/Kit Atlas", fileName = "KitAtlas")]
    public sealed class KitAtlasSO : ScriptableObject
    {
        public const int MaxEntries = 256;

        [Serializable]
        public sealed class Entry
        {
            [Tooltip("Where it came from: <material asset path>|<mode>. Kept for re-collecting; not used at runtime.")]
            public string Key;
            public KitAtlasMode Mode;
            [Tooltip("Base map (null = white). One array slice per distinct texture.")]
            public Texture2D Texture;
            [Tooltip("Base color x texture (linear, HDR allowed for Glow).")]
            [ColorUsage(false, true)] public Color Tint = Color.white;
            [Range(0f, 1f)] public float VertexColor;
            [Range(0f, 1f)] public float Snow;
            [Range(0f, 1f)] public float Affine = 1f;
            [Tooltip("Base map tiling/offset, baked into the UVs by the Blender export.")]
            public Vector4 ST = new(1f, 1f, 0f, 0f);
            [Tooltip("Footstep surface (Avgurenok.Gameplay.GroundSurface as int), -1 = none. Copied into GroundSurfaceMaterials on Bake.")]
            public int Surface = -1;
        }

        [Serializable]
        public sealed class Slot
        {
            [Tooltip("station / loco / pylon")] public string Kit;
            [Tooltip("Blender material slot name in that kit's model.")] public string Name;
            public int Entry;
        }

        public List<Entry> Entries = new();
        public List<Slot> Slots = new();

        private void OnValidate()
        {
            // Tints / snow / strengths go live without a rebake; delayCall: no asset writes inside OnValidate.
            EditorApplication.delayCall += () => { if (this != null) KitAtlasBuilder.WritePalette(this); };
        }
    }
}
