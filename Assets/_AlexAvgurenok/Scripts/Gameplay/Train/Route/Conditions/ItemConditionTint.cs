using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Local: every item (HeldItemBase) gets its materials swapped for tinted copies, one copy per source material
    /// (batching survives; never MaterialPropertyBlock). Anomalous Remnants keep their own color. Rescans the spawned
    /// objects on a slow timer, so items spawned later and materials swapped by an item itself (paper reading) are
    /// picked up; clearing restores only slots that still hold one of our copies.
    /// </summary>
    public sealed class ItemConditionTint
    {
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private const float RescanSeconds = 1f;

        private readonly Dictionary<Material, Material> _copies = new();
        private readonly HashSet<Material> _ours = new();
        private readonly Dictionary<Renderer, Material[]> _originals = new();
        private readonly List<Renderer> _scratch = new();
        private Color _tint;
        private bool _active;
        private float _nextScan;

        public bool IsActive => _active;
        public int TintedRenderers => _originals.Count;

        /// <summary>Turns the tint on (or changes it); alpha = strength. Rescans at once.</summary>
        public void Apply(Color tint)
        {
            if (_active && tint == _tint) return;
            if (_active) Clear();
            _tint = tint;
            _active = true;
            _nextScan = 0f;
        }

        public void Tick()
        {
            if (!_active || Time.unscaledTime < _nextScan) return;
            _nextScan = Time.unscaledTime + RescanSeconds;
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || network.SpawnManager == null) return;
            foreach (NetworkObject obj in network.SpawnManager.SpawnedObjectsList)
            {
                if (obj == null || !obj.TryGetComponent(out HeldItemBase item)) continue;
                if (item is Remnant remnant && remnant.Anomaly != AnomalyType.None) continue;
                item.GetComponentsInChildren(true, _scratch);
                foreach (Renderer r in _scratch)
                    if (r is MeshRenderer or SkinnedMeshRenderer) TintRenderer(r);
            }
            _scratch.Clear();
        }

        private void TintRenderer(Renderer renderer)
        {
            Material[] current = renderer.sharedMaterials;
            if (!_originals.TryGetValue(renderer, out Material[] originals) || originals.Length != current.Length)
            {
                originals = (Material[])current.Clone();
                _originals[renderer] = originals;
            }
            bool changed = false;
            for (int i = 0; i < current.Length; i++)
            {
                Material m = current[i];
                if (m == null || _ours.Contains(m) || !m.HasProperty(BaseColorId)) continue;
                originals[i] = m; // the item may have swapped it since (paper reading, stuck): that is the original now
                current[i] = CopyOf(m);
                changed = true;
            }
            if (changed) renderer.sharedMaterials = current;
        }

        private Material CopyOf(Material source)
        {
            if (_copies.TryGetValue(source, out Material copy) && copy != null) return copy;
            copy = new Material(source) { name = $"{source.name} (condition tint)" };
            Color baseColor = source.GetColor(BaseColorId);
            Color tinted = Color.Lerp(baseColor, new Color(_tint.r, _tint.g, _tint.b, baseColor.a), _tint.a);
            tinted.a = baseColor.a;
            copy.SetColor(BaseColorId, tinted);
            _copies[source] = copy;
            _ours.Add(copy);
            return copy;
        }

        /// <summary>Restores every slot that still holds our copy and frees the copies.</summary>
        public void Clear()
        {
            foreach (KeyValuePair<Renderer, Material[]> pair in _originals)
            {
                Renderer r = pair.Key;
                if (r == null) continue;
                Material[] current = r.sharedMaterials;
                bool changed = false;
                for (int i = 0; i < current.Length && i < pair.Value.Length; i++)
                {
                    if (current[i] == null || !_ours.Contains(current[i])) continue;
                    current[i] = pair.Value[i];
                    changed = true;
                }
                if (changed) r.sharedMaterials = current;
            }
            _originals.Clear();
            foreach (Material copy in _ours)
                if (copy != null) Object.Destroy(copy);
            _ours.Clear();
            _copies.Clear();
            _active = false;
        }
    }
}
