using System;
using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Named distance profiles for positional SFX. Numbers are serialized (AudioTuning, prefabs): append new
    /// members at the END, never reorder or reuse a value.
    /// </summary>
    public enum SpatialPreset
    {
        ItemQuiet = 0,   // cigarettes, small clicks
        ItemImpact = 1,  // landings, drops, pouch
        Item = 2,        // default for hand items
        ItemLoud = 3,    // heavy / carrying sounds
        Altar = 4,       // intake, requisition well
        Machinery = 5,   // hums, loops
        Footstep = 6,
        World = 7,       // generic world sound
        Gunshot = 8,     // audible from far away (harpoon shot, explosions)
        ItemHeavy = 9,   // barrels, crates, corpses: a thud carries
        StationGate = 10, // gates are heard across the whole station
        Creature = 11,    // dogs and other small animals
        CreatureLoud = 12, // owl wingbeats, dives, kills: heard from far off
        CreatureCall = 13  // owl call: carries across the whole leg
    }

    /// <summary>
    /// Min/max distance per <see cref="SpatialPreset"/>: one place to make a whole class of sounds carry farther.
    /// Asset: Settings/Audio/SpatialPresets (Preloaded Assets). Missing entries fall back to the built-in defaults.
    /// </summary>
    [CreateAssetMenu(fileName = "SpatialPresets", menuName = "IRON MAW/Audio/Spatial Presets")]
    public class SpatialPresetsSO : PreloadedSettings<SpatialPresetsSO>
    {
        [Serializable]
        public struct Entry
        {
            public SpatialPreset preset;
            [Min(0.1f)] public float minDistance;
            [Min(1f)] public float maxDistance;
            public AudioRolloffMode rolloff;
        }

        [SerializeField] private Entry[] _entries = BuildDefaults();

        public SFXRolloff Get(SpatialPreset preset, float? lowPassCutoffHz = null)
        {
            Entry e = Find(preset);
            return new SFXRolloff(e.minDistance, e.maxDistance, e.rolloff, lowPassCutoffHz);
        }

        public Entry Find(SpatialPreset preset)
        {
            if (_entries != null)
                for (int i = 0; i < _entries.Length; i++)
                    if (_entries[i].preset == preset) return _entries[i];
            return DefaultFor(preset);
        }

        public static Entry DefaultFor(SpatialPreset p)
        {
            (float min, float max) = p switch
            {
                SpatialPreset.ItemQuiet => (1f, 12f),
                SpatialPreset.ItemImpact => (1f, 20f),
                SpatialPreset.Item => (1f, 25f),
                SpatialPreset.ItemLoud => (1f, 30f),
                SpatialPreset.Altar => (4f, 70f),
                SpatialPreset.Machinery => (3f, 35f),
                SpatialPreset.Footstep => (3f, 18f),
                SpatialPreset.World => (4f, 30f),
                SpatialPreset.Gunshot => (2f, 200f),
                SpatialPreset.ItemHeavy => (1f, 45f),
                SpatialPreset.StationGate => (20f, 400f),
                SpatialPreset.Creature => (1f, 60f),
                SpatialPreset.CreatureLoud => (1f, 180f),
                SpatialPreset.CreatureCall => (1f, 320f),
                _ => (1f, 25f)
            };
            return new Entry { preset = p, minDistance = min, maxDistance = max, rolloff = AudioRolloffMode.Linear };
        }

        private static Entry[] BuildDefaults()
        {
            var values = (SpatialPreset[])Enum.GetValues(typeof(SpatialPreset));
            var list = new Entry[values.Length];
            for (int i = 0; i < values.Length; i++) list[i] = DefaultFor(values[i]);
            return list;
        }

#if UNITY_EDITOR
        // A new enum member shows up in the asset on the next inspector touch, with its default numbers.
        private void OnValidate()
        {
            var values = (SpatialPreset[])Enum.GetValues(typeof(SpatialPreset));
            var list = new System.Collections.Generic.List<Entry>(_entries ?? Array.Empty<Entry>());
            foreach (SpatialPreset v in values)
                if (!list.Exists(e => e.preset == v)) list.Add(DefaultFor(v));
            if (_entries == null || list.Count != _entries.Length) _entries = list.ToArray();
        }
#endif
    }
}
