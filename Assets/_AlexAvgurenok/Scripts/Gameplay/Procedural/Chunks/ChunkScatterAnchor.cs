using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Scatter colliders exist only within Radius of an enabled anchor (players, the train, the creature nav grid).
    /// Everything else in a ChunkScatterLayer is render-only.
    /// </summary>
    public sealed partial class ChunkScatterAnchor : MonoBehaviour
    {
        [AutoStaticsCleanup] private static List<ChunkScatterAnchor> _all = new();

        [SerializeField, Min(1f)] private float _radius = 40f;

        public static IReadOnlyList<ChunkScatterAnchor> All => _all;
        public float Radius => _radius;

        public static ChunkScatterAnchor Attach(GameObject host, float radius)
        {
            if (!host.TryGetComponent(out ChunkScatterAnchor anchor)) anchor = host.AddComponent<ChunkScatterAnchor>();
            anchor._radius = radius;
            return anchor;
        }

        private void OnEnable() => _all.Add(this);
        private void OnDisable() => _all.Remove(this);
    }
}
