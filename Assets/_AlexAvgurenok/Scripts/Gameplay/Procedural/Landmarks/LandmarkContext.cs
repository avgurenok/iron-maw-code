using System.Collections.Generic;
using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// What a recipe builds into: positions are in the SITE frame (meters, XZ, +Z away from the track, origin at the
    /// landmark center). Meshes go to the instanced layer, anything with a script stays a GameObject, loot becomes spots.
    /// </summary>
    public sealed class LandmarkContext
    {
        private readonly ChunkScatterLayer _layer;
        private readonly LegLandmarks _data;
        private readonly List<Vector3> _obstacles = new(); // site-frame x, z, radius

        public readonly LandmarkKitSO Kit;
        public readonly DeterministicRNG Rng;
        public readonly LandmarkSite Site;
        public readonly int Index;
        public int Objects { get; private set; }

        public LandmarkContext(LandmarkKitSO kit, ChunkScatterLayer layer, LegLandmarks data, DeterministicRNG rng, LandmarkSite site, int index)
        {
            Kit = kit;
            _layer = layer;
            _data = data;
            Rng = rng;
            Site = site;
            Index = index;
        }

        public Quaternion Frame => Quaternion.Euler(0f, Site.Yaw, 0f);

        /// <summary>Site frame to layer-local (route space, ground y = 0).</summary>
        public Vector3 Local(Vector2 p, float y = 0f) =>
            new Vector3(Site.Center.x, y, Site.Center.y) + Frame * new Vector3(p.x, 0f, p.y);

        /// <summary>Route space point to site frame.</summary>
        public Vector2 ToSite(Vector2 route)
        {
            Vector3 v = Quaternion.Inverse(Frame) * new Vector3(route.x - Site.Center.x, 0f, route.y - Site.Center.y);
            return new Vector2(v.x, v.z);
        }

        public void Block(Vector2 p, float radius) => _obstacles.Add(new Vector3(p.x, p.y, radius));

        public bool IsFree(Vector2 p, float radius)
        {
            foreach (Vector3 o in _obstacles)
            {
                float reach = o.z + radius;
                if ((new Vector2(o.x, o.y) - p).sqrMagnitude < reach * reach) return false;
            }
            return true;
        }

        /// <summary>Instanced mesh; <paramref name="rotation"/> is in the site frame.</summary>
        public void Scatter(GameObject prefab, Vector2 p, Quaternion rotation, float scale, float y = 0f)
        {
            if (prefab == null) return;
            if (_layer.Add(prefab, Local(p, y), Frame * rotation, prefab.transform.localScale * scale)) Objects++;
        }

        /// <summary>A real GameObject (building, beacon, light); its LandmarkLootPoint children become loot spots.</summary>
        public GameObject Place(GameObject prefab, Vector2 p, float yaw, float scale = 1f, float y = 0f)
        {
            if (prefab == null) return null;
            GameObject go = Object.Instantiate(prefab, _layer.transform);
            go.name = $"{prefab.name}_{Index}";
            go.transform.SetLocalPositionAndRotation(Local(p, y), Frame * Quaternion.Euler(0f, yaw, 0f) * prefab.transform.localRotation);
            go.transform.localScale = prefab.transform.localScale * scale;
            foreach (LandmarkLootPoint point in go.GetComponentsInChildren<LandmarkLootPoint>(true))
                _data.AddSpot(new LandmarkLootSpot
                {
                    Kind = LandmarkLootKind.Loot, Landmark = Index, Position = point.transform.position,
                    Yaw = Rng.Range(0f, 360f),
                });
            Objects++;
            return go;
        }

        public void Loot(Vector2 p, float y = 0f) =>
            _data.AddSpot(new LandmarkLootSpot
            {
                Kind = LandmarkLootKind.Loot, Landmark = Index, Position = _layer.transform.TransformPoint(Local(p, y)),
                Yaw = Rng.Range(0f, 360f),
            });

        /// <summary>Always-spawned item; <paramref name="yaw"/> in the site frame.</summary>
        public void Fixed(HeldItemBase prefab, Vector2 p, float yaw, bool tumble, string note = null)
        {
            if (prefab == null) return;
            _data.AddSpot(new LandmarkLootSpot
            {
                Kind = LandmarkLootKind.Fixed, Landmark = Index, Prefab = prefab, Tumble = tumble, Note = note,
                Position = _layer.transform.TransformPoint(Local(p)),
                Yaw = Site.Yaw + yaw + _layer.transform.eulerAngles.y,
            });
        }
    }
}
