using Avgurenok.API;
using System.Collections.Generic;
using Unity.Netcode;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Server: once the train is docked and the station interior is built, hides a few cheap items on the platform
    /// (StationHiddenLootSO). Spots are probed against static colliders (solid flat platform around, nothing within the
    /// clear radius, away from the side wall and the coping), never alongside the docked train, kept apart, anchored (by
    /// the side wall or among props, open floor only as a last resort) and ranked by cover, by being out of sight from
    /// the coping and mid-platform lanes, by wall hugging and by distance from the train. Loose items behind a
    /// station are despawned by StationDirector as usual. Recreated with the run.
    /// </summary>
    public class StationHiddenLoot : NetworkBehaviour
    {
        [SerializeField, RequiredValue] private StationHiddenLootSO _settings;

        private const float GroundProbeUp = 1.5f;
        private const float GroundProbeDown = 3f;
        private const float PlatformHeightTolerance = 0.2f;
        private const float MinGroundNormalY = 0.95f;
        private const int RingPoints = 8;
        private const float ItemHeight = 0.4f;
        private const float EyeHeight = 1.6f;
        private const float EyeOffPlatformEdge = 0.6f;

        [NoAutoStaticsCleanup] private static readonly RaycastHit[] HitBuffer = new RaycastHit[32];
        [NoAutoStaticsCleanup] private static readonly Collider[] OverlapBuffer = new Collider[32];

        private StationDirector _stations;
        private int _spawnedFor = -1;

        private struct Spot
        {
            public Vector3 Point;
            public float Score;
            public bool Anchored; // by the side wall or among props, not open floor
        }

        private RunSystems _systems;

        private void Awake()
        {
            _systems = RunSystems.Of(this);
            _stations = RunSystems.Find<StationDirector>(this);
        }

        private void Update()
        {
            if (!IsServer || !IsSpawned || _settings == null || _systems == null || _systems.Train == null) return;
            if (!_stations.IsStopping) return;
            int station = _stations.StationIndex;
            if (station == _spawnedFor) return;
            StationSite site = _stations.GetSite(station);
            if (site == null || site.Plan == null || !site.HasParts(StationParts.Interior)) return;

            _spawnedFor = station;
            Server_Spawn(station, site);
        }

        private void Server_Spawn(int station, StationSite site)
        {
            ulong seed = ServiceLocator.TryResolve(out IWorldSeedService seeds) && seeds.HasSeed ? seeds.Seed : 0UL;
            var rng = new DeterministicRNG(DeterministicRNG.Derive(DeterministicRNG.Derive(seed, (ulong)(station + 1)), "StationHiddenLoot"));
            int count = rng.Range(_settings.Count.x, _settings.Count.y + 1);
            if (count <= 0) return;

            Physics.SyncTransforms();
            List<Spot> all = ScoreSpots(station, site, rng);
            List<Spot> spots = all.FindAll(s => s.Anchored);
            if (spots.Count == 0 && all.Count > 0)
            {
                // No prop or wall band to hide by: one item on the best open spot rather than a row of them.
                Debug.LogWarning($"[{nameof(StationHiddenLoot)}] Station {station}: no anchored hiding spot of {all.Count}, one item on open floor.", this);
                spots = all;
                count = 1;
            }
            spots.Sort((a, b) => b.Score.CompareTo(a.Score));
            List<Vector3> chosen = Choose(spots, count, _settings.Spacing);
            if (chosen.Count < count)
            {
                foreach (Vector3 p in Choose(spots, count, _settings.SpacingFallback))
                    if (chosen.Count < count && !chosen.Contains(p) && FarFrom(chosen, p, _settings.SpacingFallback)) chosen.Add(p);
            }
            if (chosen.Count < count)
                Debug.LogWarning($"[{nameof(StationHiddenLoot)}] Station {station}: only {chosen.Count} of {count} hiding spots found " +
                                 $"({spots.Count} candidates).", this);

            var names = new List<string>(chosen.Count);
            foreach (Vector3 at in chosen)
            {
                HeldItemBase prefab = _settings.Pick(rng);
                if (prefab == null)
                {
                    Debug.LogError($"[{nameof(StationHiddenLoot)}] Empty loot table in {_settings.name}.", this);
                    return;
                }
                HeldItemBase item = Instantiate(prefab, at + Vector3.up * _settings.DropHeight, Quaternion.Euler(0f, rng.Range(0f, 360f), 0f) * prefab.transform.rotation);
                item.NetworkObject.Spawn(destroyWithScene: true);
                item.NoWorldMark.Value = true; // hidden on purpose: aim outline only; a NetworkVariable is writable only after Spawn
                item.Server_ReleaseAsFreshSpawnSettled(1.5f, 0.5f);
                Vector3 local = site.transform.InverseTransformPoint(at);
                names.Add($"{prefab.name} (x {local.x:F0}, z {local.z:F0})");
            }
            Debug.Log($"[{nameof(StationHiddenLoot)}] Station {station}: hid {string.Join(", ", names)}.", this);
        }

        private static List<Vector3> Choose(List<Spot> sorted, int count, float spacing)
        {
            var chosen = new List<Vector3>(count);
            foreach (Spot s in sorted)
            {
                if (chosen.Count >= count) break;
                if (FarFrom(chosen, s.Point, spacing)) chosen.Add(s.Point);
            }
            return chosen;
        }

        private static bool FarFrom(List<Vector3> points, Vector3 p, float distance)
        {
            foreach (Vector3 q in points)
                if ((q - p).sqrMagnitude < distance * distance) return false;
            return true;
        }

        private List<Spot> ScoreSpots(int station, StationSite site, DeterministicRNG rng)
        {
            var spots = new List<Spot>();
            StationPlan plan = site.Plan;
            Transform t = site.transform;
            float xMin = StationLayout.WallLeftX + _settings.WallMargin;
            float xMax = -StationLayout.PlatformEdgeX - _settings.EdgeMargin;
            float zMin = plan.Hall0 + _settings.WallMargin;
            float zMax = plan.Hall1 - _settings.WallMargin;
            if (xMax <= xMin || zMax <= zMin) return spots;
            if (_systems == null || _systems.Train == null)
            {
                Debug.LogWarning($"[{nameof(StationHiddenLoot)}] No train bound: station {site.name} gets no hidden loot.", this);
                return spots;
            }

            // The whole span where the train WILL stand (on arrival it is still outside), at every platform depth:
            // the crew steps off anywhere along it, so a stash opposite the cab is no stash.
            TrainAuthority train = _systems.Train;
            float trainZ0, trainZ1;
            if (_stations.Server_TryGetDockOffset(station, out float dockOffset) && train.Path != null)
            {
                float nose = t.InverseTransformPoint(train.Path.GetPosition(dockOffset + _stations.NoseOffset)).z;
                float tail = t.InverseTransformPoint(train.Path.GetPosition(dockOffset + _stations.TailOffset)).z;
                trainZ0 = Mathf.Min(nose, tail);
                trainZ1 = Mathf.Max(nose, tail);
            }
            else
            {
                float root = t.InverseTransformPoint(train.transform.position).z;
                float half = Mathf.Max(Mathf.Abs(_stations.NoseOffset), Mathf.Abs(_stations.TailOffset));
                trainZ0 = root - half;
                trainZ1 = root + half;
            }
            trainZ0 -= _settings.TrainGap;
            trainZ1 += _settings.TrainGap;

            // Lookouts on two lanes (coping and mid-platform): hidden means the props shield it from where people walk.
            float copingX = -StationLayout.PlatformEdgeX - EyeOffPlatformEdge;
            float midX = 0.5f * (StationLayout.WallLeftX - StationLayout.PlatformEdgeX);
            var eyeZ = new List<float>();
            var eyePos = new List<Vector3>();
            for (float z = plan.Hall0; z <= plan.Hall1; z += _settings.EyeStep)
            {
                foreach (float laneX in new[] { copingX, midX })
                {
                    eyeZ.Add(z);
                    eyePos.Add(t.TransformPoint(new Vector3(laneX, StationLayout.PlatformTop + EyeHeight, z)));
                }
            }
            Vector3[] eyes = eyePos.ToArray();
            List<Vector2> propZones = PropZones(plan);

            float step = _settings.GridStep;
            for (float z = zMin; z <= zMax; z += step)
            {
                if (InZones(propZones, z)) continue;
                if (z >= trainZ0 && z <= trainZ1) continue;
                float far = Mathf.Clamp01(Mathf.Max(trainZ0 - z, z - trainZ1) / _settings.FarReach);
                for (float x = xMin; x <= xMax; x += step)
                {
                    if (!TryProbe(t, new Vector2(x, z), out Vector3 ground)) continue;

                    float cover = Cover(t, ground);
                    float hug = 1f - Mathf.Clamp01((x - xMin) / _settings.WallHugReach);
                    bool anchored = hug > 0f || cover >= _settings.MinCover;
                    // Sight lines are the expensive part: open floor never gets them (it is only a last resort).
                    float hidden = anchored ? Hidden(ground, z, eyes, eyeZ, _settings.EyeReach) : 0f;
                    float end = 1f - Mathf.Clamp01(Mathf.Min(z - zMin, zMax - z) / _settings.WallHugReach);
                    float score = cover * _settings.CoverWeight + hidden * _settings.HiddenWeight
                                  + hug * (1f + 0.5f * end) * _settings.WallHugWeight + far * _settings.FarWeight
                                  + rng.NextFloat() * _settings.NoiseWeight;
                    spots.Add(new Spot { Point = ground, Score = score, Anchored = anchored });
                }
            }
            return spots;
        }

        /// <summary>Local z ranges of the shop and altar bays, widened by the margin: players crowd there anyway.</summary>
        private List<Vector2> PropZones(StationPlan plan)
        {
            var zones = new List<Vector2>(2);
            float m = _settings.PropZoneMargin;
            if (plan.ShopFirstBay >= 0 && plan.ShopLastBay >= plan.ShopFirstBay)
                zones.Add(new Vector2(plan.Hall0 + StationLayout.Bay * plan.ShopFirstBay - m, plan.Hall0 + StationLayout.Bay * (plan.ShopLastBay + 1) + m));
            if (plan.CarrierShopFirstBay >= 0 && plan.CarrierShopLastBay >= plan.CarrierShopFirstBay)
                zones.Add(new Vector2(plan.Hall0 + StationLayout.Bay * plan.CarrierShopFirstBay - m, plan.Hall0 + StationLayout.Bay * (plan.CarrierShopLastBay + 1) + m));
            if (plan.AltarBay >= 0)
                zones.Add(new Vector2(plan.Hall0 + StationLayout.Bay * plan.AltarBay - m, plan.Hall0 + StationLayout.Bay * (plan.AltarBay + 2) + m));
            return zones;
        }

        private static bool InZones(List<Vector2> zones, float z)
        {
            foreach (Vector2 r in zones)
                if (z >= r.x && z <= r.y) return true;
            return false;
        }

        /// <summary>Solid flat platform under and around the item, nothing static within the clear radius.</summary>
        private bool TryProbe(Transform t, Vector2 xz, out Vector3 ground)
        {
            Vector3 up = t.up;
            float r = _settings.ClearRadius;
            if (!TryGround(t.TransformPoint(new Vector3(xz.x, StationLayout.PlatformTop, xz.y)), up, out ground, out float normalY)) return false;
            if (normalY < MinGroundNormalY) return false;
            if (Mathf.Abs(t.InverseTransformPoint(ground).y - StationLayout.PlatformTop) > PlatformHeightTolerance) return false;

            for (int i = 0; i < RingPoints; i++)
            {
                float a = i * Mathf.PI * 2f / RingPoints;
                Vector3 ring = ground + t.TransformDirection(new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a))) * r;
                if (!TryGround(ring, up, out Vector3 g, out float n) || n < MinGroundNormalY) return false;
                if (Mathf.Abs(Vector3.Dot(g - ground, up)) > PlatformHeightTolerance) return false;
            }

            Vector3 center = ground + up * (r + 0.05f);
            int count = Physics.OverlapSphereNonAlloc(center, r, OverlapBuffer, ~0, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
                if (IsSolid(OverlapBuffer[i])) return false;
            return true;
        }

        /// <summary>0..1: share of horizontal rays that meet a station prop (not the side wall) within reach.</summary>
        private float Cover(Transform t, Vector3 ground)
        {
            Vector3 origin = ground + t.up * ItemHeight;
            int rays = _settings.CoverRays, hits = 0;
            float wallX = StationLayout.WallLeftX + 0.5f;
            for (int i = 0; i < rays; i++)
            {
                float a = i * Mathf.PI * 2f / rays;
                Vector3 dir = t.TransformDirection(new Vector3(Mathf.Cos(a), 0f, Mathf.Sin(a)));
                if (!TryFirstSolid(origin, dir, _settings.CoverReach, out RaycastHit hit)) continue;
                if (t.InverseTransformPoint(hit.point).x < wallX) continue;
                hits++;
            }
            return (float)hits / rays;
        }

        /// <summary>0..1: share of the nearby coping lookouts that cannot see the item.</summary>
        private static float Hidden(Vector3 ground, float localZ, Vector3[] eyes, List<float> eyeZ, float reach)
        {
            Vector3 target = ground + Vector3.up * ItemHeight;
            int blocked = 0, used = 0;
            for (int i = 0; i < eyes.Length; i++)
            {
                if (Mathf.Abs(eyeZ[i] - localZ) > reach) continue;
                used++;
                Vector3 d = target - eyes[i];
                if (TryFirstSolid(eyes[i], d.normalized, d.magnitude - 0.1f, out _)) blocked++;
            }
            return used == 0 ? 1f : (float)blocked / used;
        }

        private static bool TryFirstSolid(Vector3 origin, Vector3 dir, float distance, out RaycastHit first)
        {
            first = default;
            int count = Physics.RaycastNonAlloc(origin, dir, HitBuffer, distance, ~0, QueryTriggerInteraction.Ignore);
            float best = float.PositiveInfinity;
            for (int i = 0; i < count; i++)
            {
                if (!IsSolid(HitBuffer[i].collider) || HitBuffer[i].distance >= best) continue;
                best = HitBuffer[i].distance;
                first = HitBuffer[i];
            }
            return !float.IsPositiveInfinity(best);
        }

        private static bool TryGround(Vector3 around, Vector3 up, out Vector3 ground, out float normalY)
        {
            ground = default;
            normalY = 0f;
            if (!TryFirstSolid(around + up * GroundProbeUp, -up, GroundProbeUp + GroundProbeDown, out RaycastHit hit)) return false;
            ground = hit.point;
            normalY = Vector3.Dot(hit.normal, up);
            return true;
        }

        // Static world only: players, items and the train are movable.
        private static bool IsSolid(Collider col) =>
            col != null && !(col is CharacterController) && col.attachedRigidbody == null;

#if UNITY_EDITOR
        public void EditorSetup(StationHiddenLootSO settings) => _settings = settings;
#endif
    }
}
