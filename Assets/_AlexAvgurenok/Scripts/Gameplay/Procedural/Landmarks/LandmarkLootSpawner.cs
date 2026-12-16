using System;
using System.Collections.Generic;
using Avgurenok.API;
using Unity.Collections;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Server: fills leg landmarks with loot. When a leg's landmarks appear, a seeded random few of their many candidate
    /// spots are picked (Remnants, some coal) plus every fixed item (the meat cross, trail junk). Nothing is spawned yet:
    /// an item becomes a NetworkObject only once a focus point (any player, the train) comes within _spawnRadius, and at
    /// most one per _spawnInterval, so a new leg never floods the host or the clients. Items spawn asleep (AuthoredRest)
    /// exactly on their spot, never through walls; untouched ones go back to waiting once everyone is past _recallRadius. Loose items behind a station are despawned by StationDirector.
    /// Lives beside RailroadGenerator (Game.unity); idles on clients.
    /// </summary>
    [DisallowMultipleComponent]
    public class LandmarkLootSpawner : MonoBehaviour, IRuntimable
    {
        private void Awake() => WorldOrigin.Subscribe(this, OnWorldShifted);

        private void OnEnable() => _registry.Value.Register(this);

        // Snapshotted spots and spawn positions are world space: follow a rebase (LegLandmarks/LegFieldLoot shift their own lists).
        private void OnWorldShifted(Vector3 delta)
        {
            foreach (List<Pending> list in _pending.Values)
                for (int i = 0; i < list.Count; i++)
                {
                    Pending p = list[i];
                    p.Spot.Position += delta;
                    list[i] = p;
                }
            for (int i = 0; i < _live.Count; i++)
            {
                Live live = _live[i];
                live.SpawnPosition += delta;
                live.Pending.Spot.Position += delta;
                _live[i] = live;
            }
        }

        private void OnDisable()
        {
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry)) registry.Unregister(this);
        }

        [Tooltip("An item spawns once a player or the train is this close, m (> item interest radius 150).")]
        [SerializeField, Min(20f)] private float _spawnRadius = 170f;
        [Tooltip("Seconds between two spawns (all landmarks together).")]
        [SerializeField, Min(0.02f)] private float _spawnInterval = 0.12f;
        [Tooltip("Seconds between scans for landmarks of newly built legs.")]
        [SerializeField, Min(0.1f)] private float _scanInterval = 0.5f;
        [Tooltip("Gap between the item's lowest point and its spot, m.")]
        [SerializeField, Min(0f)] private float _groundGap = 0.02f;
        [Tooltip("Extra gap for flat items (paper), m: the PSX vertex snapping of the ground would bury them.")]
        [SerializeField, Min(0f)] private float _flatLift = 0.06f;

        /// <summary>Candidate spots that earn the base LootPerLandmark; more spots scale the count up.</summary>
        private const float LootSpotsPerBaseCount = 25f;

        private struct Pending
        {
            public HeldItemBase Prefab;
            public LandmarkLootSpot Spot;
            /// <summary>Cursed Remnant (AnomalySettingsSO); kept through recalls.</summary>
            public AnomalyType Anomaly;
            public float AnomalyValueRoll;
        }

        [Tooltip("Seconds to wait after a pass found nothing in range.")]
        [SerializeField, Min(0.02f)] private float _idleInterval = 0.25f;
        [Tooltip("An untouched item goes back to waiting once every player and the train are farther than this, m (> spawn radius).")]
        [SerializeField, Min(30f)] private float _recallRadius = 220f;
        [Tooltip("Max items recalled per scan, so walking off never hitches the host.")]
        [SerializeField, Min(1)] private int _recallsPerScan = 8;

        /// <summary>Moved farther than this from its spot, the item counts as touched and stays a real item, m.</summary>
        private const float TouchedDistance = 0.5f;

        private struct Live
        {
            public HeldItemBase Item;
            public MonoBehaviour Source;
            public Pending Pending;
            public Vector3 SpawnPosition;
        }

        // Keyed by LegLandmarks or LegFieldLoot (forest loot of a leg).
        private readonly Dictionary<MonoBehaviour, List<Pending>> _pending = new();
        // Spawned and untouched: recalled into _pending when no focus is near.
        private readonly List<Live> _live = new();
        private readonly List<MonoBehaviour> _gone = new();
        private readonly List<Renderer> _renderers = new();
        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private float _nextSpawn, _nextScan;
        private bool _warnedNoDirector;

        private void Update()
        {
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsServer || !network.IsListening) return;
            if (Time.time >= _nextScan)
            {
                _nextScan = Time.time + _scanInterval;
                Scan();
                RecallFarItems();
            }
            if (Time.time >= _nextSpawn)
                _nextSpawn = Time.time + (SpawnOneNearFocus() ? _spawnInterval : _idleInterval);
        }

        private void Scan()
        {
            _gone.Clear();
            foreach (MonoBehaviour source in _pending.Keys)
                if (source == null) _gone.Add(source);
            foreach (MonoBehaviour source in _gone) _pending.Remove(source);

            // Only finished legs: a leg streams in over many frames and is snapshotted once.
            IReadOnlyList<LegLandmarks> landmarks = LegLandmarks.All;
            for (int i = 0; i < landmarks.Count; i++)
            {
                LegLandmarks leg = landmarks[i];
                if (leg != null && leg.IsReady && !_pending.ContainsKey(leg)) _pending[leg] = Roll(leg);
            }
            _waitingLegs.Clear();
            IReadOnlyList<LegFieldLoot> fields = LegFieldLoot.All;
            for (int f = 0; f < fields.Count; f++)
            {
                LegFieldLoot field = fields[f];
                if (field == null || !field.IsReady || _pending.ContainsKey(field)) continue;
                // The leg condition decides the bonus spots and upgrades: wait until it is final (departure).
                if (!TryResolveCondition(field.Leg, out LegConditionSO condition))
                {
                    _waitingLegs.Add(field.Leg);
                    continue;
                }
                _pending[field] = FieldPending(field, condition);
            }
            ApplyRequisitionFavor();
            AssignAnomalies();
        }

        // ─── Requisition favor ──────────────────────────────────────────────────

        private readonly HashSet<MonoBehaviour> _favored = new(); // sources already leaned toward their leg's order
        private const uint FavorSalt = 0x5EC0FFEEu; // decorrelates the favor roll from the condition upgrade roll

        /// <summary>
        /// The leg gives in a little: once an identical-Remnants order names a leg, a hashed share of that leg's waiting
        /// Remnants (landmarks FavorLandmarkChance, frost field centers FavorFrostChance, other field FavorFieldChance) become the asked kind. Only waiting spots
        /// change (live items stay what they are; recalls keep the swap); cursed and note spots are left alone.
        /// </summary>
        private void ApplyRequisitionFavor()
        {
            _favored.RemoveWhere(source => source == null);
            if (!_registry.Value.TryGetFirst(out RequisitionDirector requisitions) || requisitions.Settings == null) return;
            RequisitionSettingsSO settings = requisitions.Settings;
            foreach (KeyValuePair<MonoBehaviour, List<Pending>> pair in _pending)
            {
                if (_favored.Contains(pair.Key)) continue;
                int leg = LegOf(pair.Key);
                if (!requisitions.Server_TryGetFavored(leg, out Remnant wanted)) continue;
                _favored.Add(pair.Key);
                bool landmark = pair.Key is LegLandmarks;
                List<Pending> list = pair.Value;
                int swapped = 0, remnants = 0, frost = 0;
                for (int i = 0; i < list.Count; i++)
                {
                    Pending p = list[i];
                    if (p.Prefab is not Remnant || p.Spot.Note != null || p.Anomaly != AnomalyType.None) continue;
                    remnants++;
                    if (p.Prefab == wanted) continue;
                    bool frostCenter = p.Spot.Origin == ItemOrigin.FrostCenter; // field list; keeps its origin tag
                    float chance = landmark ? settings.FavorLandmarkChance
                        : frostCenter ? settings.FavorFrostChance : settings.FavorFieldChance;
                    uint h = SpotHash(WorldOrigin.ToShared(p.Spot.Position)) ^ FavorSalt;
                    h ^= h >> 16; h *= 0x7FEB352Du; h ^= h >> 15;
                    if ((h & 0xFFFF) / 65536f >= chance) continue;
                    p.Prefab = wanted;
                    list[i] = p;
                    swapped++;
                    if (frostCenter) frost++;
                }
                Debug.Log($"[{nameof(LandmarkLootSpawner)}] Leg {leg} {(landmark ? "landmarks" : "field")}: requisition favor turned {swapped}/{remnants} waiting Remnants into {wanted.name} ({frost} at frost centers).", this);
            }
        }

        // ─── Leg conditions ─────────────────────────────────────────────────────

        private readonly HashSet<int> _waitingLegs = new(); // legs whose field loot waits for the condition lock
        private int _bonusSpawned, _upgraded;

        private bool TryResolveCondition(int leg, out LegConditionSO condition)
        {
            condition = null;
            if (!_registry.Value.TryGetFirst(out LegConditionDirector conditions)) return true; // no conditions in this run
            return conditions.Server_TryGetResolved(leg, out condition);
        }

        /// <summary>
        /// The field loot of a leg as its condition wants it: bonus spots whose rank fits the condition's bonus share
        /// (FieldLootBonus, plus HookBandBonus in the hook band, over the roll's capacity), and Remnants swapped for an
        /// upgrade-table pick with UpgradeChance (hashed per spot: the same on every restart of the seed).
        /// </summary>
        private List<Pending> FieldPending(LegFieldLoot field, LegConditionSO condition)
        {
            LegConditionEffects fx = condition != null ? condition.Effects : null;
            float capacity = Mathf.Max(0.0001f, field.BonusCapacity);
            var list = new List<Pending>(field.Items.Count);
            int bonus = 0, upgraded = 0;
            foreach (LandmarkLootSpot spot in field.Items)
            {
                if (spot.BonusRank > 0f)
                {
                    float share = fx == null ? 0f : (fx.FieldLootBonus + (spot.HookBand ? fx.HookBandBonus : 0f)) / capacity;
                    if (spot.BonusRank > share) continue;
                    bonus++;
                }
                HeldItemBase prefab = spot.Prefab;
                if (fx != null && fx.UpgradeChance > 0f && prefab is Remnant && fx.UpgradeTable.Length > 0)
                {
                    uint h = SpotHash(WorldOrigin.ToShared(spot.Position)); // unshifted: same pick on every restart of the seed
                    if ((h & 0xFFFF) / 65536f < fx.UpgradeChance)
                    {
                        HeldItemBase pick = PickHashed(fx.UpgradeTable, ((h >> 16) & 0xFFFF) / 65536f);
                        if (pick != null)
                        {
                            prefab = pick;
                            upgraded++;
                        }
                    }
                }
                list.Add(new Pending { Prefab = prefab, Spot = spot });
            }
            _bonusSpawned += bonus;
            _upgraded += upgraded;
            if (condition != null && (bonus > 0 || upgraded > 0))
                Debug.Log($"[{nameof(LandmarkLootSpawner)}] Leg {field.Leg} ({condition.Key}): {bonus} bonus spots, {upgraded} upgraded Remnants, {list.Count} field items.", this);
            return list;
        }

        /// <summary>Server (tests): bonus spots and upgrades applied so far.</summary>
        public (int Bonus, int Upgraded) Server_ConditionLootStats => (_bonusSpawned, _upgraded);

        /// <summary>Server (tests, starfall): waiting field items of a leg (position, prefab).</summary>
        public void Server_GetPendingField(int leg, List<(Vector3 Position, HeldItemBase Prefab)> into)
        {
            into.Clear();
            foreach (KeyValuePair<MonoBehaviour, List<Pending>> pair in _pending)
            {
                if (pair.Key is not LegFieldLoot field || field.Leg != leg) continue;
                foreach (Pending p in pair.Value) into.Add((p.Spot.Position, p.Prefab));
            }
        }

        /// <summary>Server: nearest distance from the track an anomalous Remnant may lie at (Danger tier + margin).</summary>
        public float Server_AnomalyMinDistance(AnomalySettingsSO settings) => DangerRadius(settings) + settings.DangerMargin;

        /// <summary>
        /// Server (starfall): a landing spot for a falling anomalous Remnant on <paramref name="leg"/>: next to a waiting
        /// field-loot spot (already proven flat, open land), at least the anomaly distance from every track tile, within
        /// <paramref name="range"/> of <paramref name="viewer"/> and ahead along <paramref name="forward"/>.
        /// </summary>
        public bool Server_TryFindStarfallSpot(int leg, AnomalySettingsSO settings, Vector3 viewer, Vector3 forward,
            Vector2 range, System.Random rng, out Vector3 spot, int preferSide = 0)
        {
            spot = default;
            if (settings == null || (_railroad == null && !TryGetComponent(out _railroad))) return false;
            float minDistance = Server_AnomalyMinDistance(settings);
            forward.y = 0f;
            forward = forward.sqrMagnitude > 1e-4f ? forward.normalized : Vector3.forward;
            // preferSide: +1 right of the train's heading, -1 left; the other side only when the preferred one is empty.
            var candidates = new List<Vector3>();
            var offSide = new List<Vector3>();
            foreach (KeyValuePair<MonoBehaviour, List<Pending>> pair in _pending)
            {
                if (pair.Key is not LegFieldLoot field || field.Leg != leg) continue;
                foreach (Pending p in pair.Value)
                {
                    Vector3 to = p.Spot.Position - viewer;
                    to.y = 0f;
                    float d = to.magnitude;
                    if (d < range.x || d > range.y || Vector3.Dot(to / Mathf.Max(d, 0.01f), forward) < 0.25f) continue;
                    if (_railroad.DistanceToTrack(p.Spot.Position) < minDistance) continue;
                    if (preferSide != 0 && Mathf.Sign(Vector3.Cross(forward, to).y) != preferSide) offSide.Add(p.Spot.Position);
                    else candidates.Add(p.Spot.Position);
                }
            }
            if (candidates.Count == 0) candidates = offSide;
            if (candidates.Count == 0) return false;
            for (int attempt = 0; attempt < 6; attempt++)
            {
                Vector3 center = candidates[rng.Next(candidates.Count)];
                float angle = (float)rng.NextDouble() * Mathf.PI * 2f;
                Vector3 p = center + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * 2.4f; // beside the item, not on it
                if (!_railroad.IsLandAt(p)) continue;
                spot = p;
                return true;
            }
            return false;
        }

        private static uint SpotHash(Vector3 p)
        {
            unchecked
            {
                uint h = (uint)Mathf.RoundToInt(p.x * 10f) * 0x9E3779B1u ^ (uint)Mathf.RoundToInt(p.z * 10f) * 0x85EBCA77u;
                h ^= h >> 15; h *= 0x2C1B3C6Du; h ^= h >> 12; h *= 0x297A2D39u; h ^= h >> 15;
                return h;
            }
        }

        private static HeldItemBase PickHashed(LandmarkLootEntry[] table, float roll)
        {
            float total = 0f;
            foreach (LandmarkLootEntry e in table) total += e.Prefab != null ? e.Weight : 0f;
            float pick = roll * total;
            foreach (LandmarkLootEntry e in table)
            {
                if (e.Prefab == null) continue;
                pick -= e.Weight;
                if (pick < 0f) return e.Prefab;
            }
            return null;
        }

        // ─── Anomalous Remnants ─────────────────────────────────────────────────

        private readonly Dictionary<int, MonoBehaviour> _anomalyLegs = new(); // leg -> a source of it (a restart drops them)
        private readonly List<(List<Pending> List, int Index, float Distance)> _anomalyCandidates = new();
        private readonly List<(List<Pending> List, int Index, float Distance)> _anomalyLandmarkCandidates = new();
        private RailroadGenerator _railroad;
        private readonly List<int> _staleLegs = new();

        /// <summary>Server: the anomalous Remnants each leg rolled, for cheats and tests.</summary>
        public IReadOnlyCollection<int> Server_AnomalyLegs => _anomalyLegs.Keys;

        /// <summary>
        /// Once a leg is fully built, curses 0-2 of its waiting Remnants (deterministic per seed and leg). Only spots
        /// beyond the Danger tier + a margin from every track tile qualify, so the whole leg path is checked, not where
        /// the train is now; a small Remnant there is swapped for a big one. Recalls keep the curse.
        /// </summary>
        private void AssignAnomalies()
        {
            if (!_registry.Value.TryGetFirst(out StationDirector stations) || stations.LegRules == null) return;
            AnomalySettingsSO settings = stations.LegRules.Anomalies;
            if (settings == null) return;
            if (_railroad == null && !TryGetComponent(out _railroad)) return;
            _staleLegs.Clear();
            foreach (KeyValuePair<int, MonoBehaviour> pair in _anomalyLegs) if (pair.Value == null) _staleLegs.Add(pair.Key);
            foreach (int stale in _staleLegs) _anomalyLegs.Remove(stale);

            foreach (KeyValuePair<MonoBehaviour, List<Pending>> pair in _pending)
            {
                int leg = LegOf(pair.Key);
                if (leg < settings.FirstLeg || _anomalyLegs.ContainsKey(leg) || !_railroad.IsBuiltThrough(leg + 1)) continue;
                if (_waitingLegs.Contains(leg)) continue; // its field loot is not snapshotted yet
                _anomalyLegs[leg] = pair.Key;
                AssignAnomalies(leg, settings);
                return; // the dictionary was not touched, but one leg per scan keeps the hitch small
            }
        }

        /// <summary>
        /// Server (cheats, tests): curses <paramref name="count"/> more waiting Remnants of a built leg with the same
        /// spot rules. Returns how many were placed.
        /// </summary>
        public int Server_ForceAnomalies(int leg, int count)
        {
            if (!_registry.Value.TryGetFirst(out StationDirector stations) || stations.LegRules == null || stations.LegRules.Anomalies == null) return 0;
            if (_railroad == null && !TryGetComponent(out _railroad)) return 0;
            int before = Server_CountPendingAnomalies(out _);
            AssignAnomalies(leg, stations.LegRules.Anomalies, Mathf.Max(0, count), UnityEngine.Random.Range(int.MinValue, int.MaxValue));
            return Server_CountPendingAnomalies(out _) - before;
        }

        /// <summary>Server: every waiting anomalous Remnant (leg, curse, prefab, spot).</summary>
        public void Server_GetPendingAnomalies(List<(int Leg, AnomalyType Type, HeldItemBase Prefab, Vector3 Position)> into)
        {
            into.Clear();
            foreach (KeyValuePair<MonoBehaviour, List<Pending>> pair in _pending)
                foreach (Pending p in pair.Value)
                    if (p.Anomaly != AnomalyType.None) into.Add((LegOf(pair.Key), p.Anomaly, p.Prefab, p.Spot.Position));
        }

        private void AssignAnomalies(int leg, AnomalySettingsSO settings, int forcedCount = -1, int salt = 0)
        {
            ulong seed = ServiceLocator.TryResolve(out IWorldSeedService seeds) && seeds.HasSeed ? seeds.Seed : 0UL;
            var rng = new System.Random(unchecked((int)(seed * 0x9E3779B97F4A7C15UL >> 16) ^ (leg * 7919) ^ 0x4A11 ^ salt));
            int count = settings.CountFor(leg, (float)rng.NextDouble());
            if (forcedCount >= 0) count = forcedCount;
            if (count == 0)
            {
                Debug.Log($"[{nameof(LandmarkLootSpawner)}] Leg {leg}: no anomalous Remnant.", this);
                return;
            }

            float minDistance = DangerRadius(settings) + settings.DangerMargin;
            _anomalyCandidates.Clear();
            _anomalyLandmarkCandidates.Clear();
            float landmarkFar = 0f;
            foreach (KeyValuePair<MonoBehaviour, List<Pending>> pair in _pending)
            {
                if (LegOf(pair.Key) != leg) continue;
                bool landmark = pair.Key is LegLandmarks;
                List<Pending> list = pair.Value;
                for (int i = 0; i < list.Count; i++)
                {
                    Pending p = list[i];
                    bool candidate = p.Prefab is Remnant && p.Spot.Note == null && p.Anomaly == AnomalyType.None;
                    if (!landmark && !candidate) continue;
                    float distance = _railroad.DistanceToTrack(p.Spot.Position);
                    if (landmark) landmarkFar = Mathf.Max(landmarkFar, distance);
                    if (!candidate) continue;
                    // Landmark spots are points of interest: reachable by design, so no Danger minimum for them.
                    if (landmark) _anomalyLandmarkCandidates.Add((list, i, distance));
                    else if (distance >= minDistance) _anomalyCandidates.Add((list, i, distance));
                }
            }
            // Field spots stop just past the farthest landmark spot of the leg, so nothing hides beyond the explored ring.
            float farLimit = landmarkFar > 0f ? landmarkFar + settings.FarBuffer : minDistance + 100f;
            farLimit = Mathf.Max(farLimit, minDistance + 30f);
            _anomalyCandidates.RemoveAll(c => c.Distance > farLimit);

            // Dictionary order is not deterministic: sort by position so the same seed picks the same spots.
            Comparison<(List<Pending> List, int Index, float Distance)> byPosition = (a, b) =>
            {
                Vector3 pa = a.List[a.Index].Spot.Position, pb = b.List[b.Index].Spot.Position;
                int x = pa.x.CompareTo(pb.x);
                return x != 0 ? x : pa.z.CompareTo(pb.z);
            };
            _anomalyLandmarkCandidates.Sort(byPosition);
            _anomalyCandidates.Sort(byPosition);

            // A share goes to landmark spots (any number per landmark); the rest, and whatever landmarks cannot hold, to the forest.
            int toLandmarks = Mathf.Min(Mathf.RoundToInt(count * settings.LandmarkShare), _anomalyLandmarkCandidates.Count);
            int placed = CurseFrom(_anomalyLandmarkCandidates, toLandmarks, rng, settings, leg);
            placed += CurseFrom(_anomalyCandidates, count - placed, rng, settings, leg);
            if (placed < count)
                Debug.Log($"[{nameof(LandmarkLootSpawner)}] Leg {leg}: anomaly candidates ran out ({placed}/{count}; field {minDistance:F0}-{farLimit:F0} m from the track).", this);
            _anomalyCandidates.Clear();
            _anomalyLandmarkCandidates.Clear();
        }

        private int CurseFrom(List<(List<Pending> List, int Index, float Distance)> candidates, int count, System.Random rng,
            AnomalySettingsSO settings, int leg)
        {
            int placed = 0;
            for (int n = 0; n < count && candidates.Count > 0; n++)
            {
                int pick = rng.Next(candidates.Count);
                (List<Pending> list, int index, float distance) = candidates[pick];
                candidates.RemoveAt(pick);
                Pending p = list[index];
                p.Anomaly = settings.PickType((float)rng.NextDouble());
                p.AnomalyValueRoll = (float)rng.NextDouble();
                float prefabRoll = (float)rng.NextDouble();
                if (p.Prefab.Size != ItemSize.Big)
                {
                    Remnant big = settings.PickPrefab(prefabRoll);
                    if (big == null)
                    {
                        Debug.LogError($"[{nameof(LandmarkLootSpawner)}] {settings.name} has no big Remnant prefabs; anomaly skipped.", settings);
                        continue;
                    }
                    p.Prefab = big;
                }
                list[index] = p;
                placed++;
                Debug.Log($"[{nameof(LandmarkLootSpawner)}] Leg {leg}: anomalous {p.Anomaly} {p.Prefab.name} at {p.Spot.Position} " +
                          $"({distance:F0} m from the track).", this);
            }
            return placed;
        }

        /// <summary>Danger tier start of TrainProximityConfig (the "Danger" entry), else the settings fallback.</summary>
        private float DangerRadius(AnomalySettingsSO settings)
        {
            if (_registry.Value.TryGetFirst(out ITrainProximityService proximity) && proximity.Config != null)
            {
                IReadOnlyList<ProximityTierDefinition> tiers = proximity.Config.Tiers;
                for (int i = 0; i < tiers.Count; i++)
                    if (string.Equals(tiers[i].Name, "Danger", StringComparison.OrdinalIgnoreCase)) return tiers[i].MinDistance;
            }
            return settings.FallbackDangerRadius;
        }

        /// <summary>Server: waiting (not yet spawned) anomalous Remnants, for cheats and tests.</summary>
        public int Server_CountPendingAnomalies(out string description)
        {
            int count = 0;
            var text = new System.Text.StringBuilder();
            foreach (KeyValuePair<MonoBehaviour, List<Pending>> pair in _pending)
                foreach (Pending p in pair.Value)
                {
                    if (p.Anomaly == AnomalyType.None) continue;
                    count++;
                    text.Append($"leg {LegOf(pair.Key)} {p.Anomaly} {p.Prefab.name} at {p.Spot.Position:F0} " +
                                $"({(_railroad != null ? _railroad.DistanceToTrack(p.Spot.Position) : -1f):F0} m); ");
                }
            description = text.ToString();
            return count;
        }

        private List<Pending> Roll(LegLandmarks leg)
        {
            LandmarkKitSO kit = leg.Kit;
            DeterministicRNG rng = leg.LootRng;
            var result = new List<Pending>();
            var candidates = new List<LandmarkLootSpot>();
            int remnants = 0, coal = 0, fixedCount = 0;
            // Route difficulty: landmarks are the risky supply, so their loot grows with the leg number.
            float risky = _registry.Value.TryGetFirst(out StationDirector stations) && stations.Difficulty != null
                ? stations.Difficulty.RiskyLoot(leg.Leg) : 1f;
            for (int landmark = 0; landmark < leg.LandmarkCount; landmark++)
            {
                candidates.Clear();
                foreach (LandmarkLootSpot spot in leg.Spots)
                {
                    if (spot.Landmark != landmark) continue;
                    if (spot.Kind == LandmarkLootKind.Fixed)
                    {
                        result.Add(new Pending { Prefab = spot.Prefab, Spot = spot });
                        fixedCount++;
                    }
                    else candidates.Add(spot);
                }

                rng.Shuffle(candidates);
                // Big places (many candidate spots) get more: 4 items lost in a 40 m spike field read as "empty".
                float sizeFactor = Mathf.Max(1f, candidates.Count / LootSpotsPerBaseCount);
                int count = Mathf.Min(candidates.Count,
                    Mathf.RoundToInt(rng.Range(kit.LootPerLandmark.x, kit.LootPerLandmark.y + 1) * sizeFactor * risky));
                for (int i = 0; i < count; i++)
                {
                    bool isCoal = rng.NextFloat() < kit.CoalShare;
                    HeldItemBase prefab = Pick(isCoal ? kit.Coal : kit.Remnants, rng);
                    if (prefab == null)
                    {
                        Debug.LogError($"[{nameof(LandmarkLootSpawner)}] {(isCoal ? "Coal" : "Remnant")} table of {kit.name} has no prefab.", kit);
                        continue;
                    }
                    result.Add(new Pending { Prefab = prefab, Spot = candidates[i] });
                    if (isCoal) coal++; else remnants++;
                }
            }
            Debug.Log($"[{nameof(LandmarkLootSpawner)}] Leg {leg.Leg}: {remnants} Remnants, {coal} coal, {fixedCount} fixed items " +
                      $"wait at {leg.LandmarkCount} landmarks ({leg.Spots.Count} spots).", leg);
            return result;
        }

        private static HeldItemBase Pick(LandmarkLootEntry[] table, DeterministicRNG rng)
        {
            float total = 0f;
            foreach (LandmarkLootEntry e in table) total += e.Prefab != null ? e.Weight : 0f;
            float pick = rng.NextFloat() * total;
            foreach (LandmarkLootEntry e in table)
            {
                if (e.Prefab == null) continue;
                pick -= e.Weight;
                if (pick < 0f) return e.Prefab;
            }
            return null;
        }

        /// <summary>Spawns the pending item nearest to any focus point within the radius (hook loot first).</summary>
        private bool SpawnOneNearFocus()
        {
            if (_pending.Count == 0) return false;
            if (!_registry.Value.TryGetFirst(out WorldItemActivationDirector director) || director == null || director.Focus == null)
            {
                if (!_warnedNoDirector)
                {
                    _warnedNoDirector = true;
                    Debug.LogWarning($"[{nameof(LandmarkLootSpawner)}] No WorldItemActivationDirector focus: leg loot waits.", this);
                }
                return false;
            }

            MonoBehaviour bestSource = null;
            List<Pending> bestList = null;
            int bestIndex = -1;
            float bestSqr = _spawnRadius * _spawnRadius;
            foreach (KeyValuePair<MonoBehaviour, List<Pending>> pair in _pending)
            {
                if (pair.Key == null || !pair.Key.isActiveAndEnabled) continue; // released leg: pruned on the next scan
                List<Pending> list = pair.Value;
                for (int i = 0; i < list.Count; i++)
                {
                    float sqr = director.Focus.NearestSqrDistance(list[i].Spot.Position);
                    if (sqr > bestSqr) continue;
                    bestSqr = sqr;
                    bestSource = pair.Key;
                    bestList = list;
                    bestIndex = i;
                }
            }
            if (bestList == null) return false;

            Pending item = bestList[bestIndex];
            bestList.RemoveAt(bestIndex);
            try
            {
                HeldItemBase spawned = Spawn(item, LegOf(bestSource));
                _live.Add(new Live { Item = spawned, Source = bestSource, Pending = item, SpawnPosition = spawned.transform.position });
            }
            catch (Exception ex)
            {
                // Dropped on purpose: a retry would fail the same way every pass.
                Debug.LogError($"[{nameof(LandmarkLootSpawner)}] Spawn of {(item.Prefab != null ? item.Prefab.name : "null")} at {item.Spot.Position} failed, item dropped: {ex}", this);
            }
            return true;
        }

        /// <summary>
        /// Despawns untouched, sleeping items no focus point is near and puts them back into _pending: a walked-past leg
        /// keeps no NetworkObjects the host would have to track and send to late joiners. Touched items stay real.
        /// </summary>
        private void RecallFarItems()
        {
            if (_live.Count == 0) return;
            if (!_registry.Value.TryGetFirst(out WorldItemActivationDirector director) || director == null || director.Focus == null) return;

            float recallSqr = Mathf.Max(_recallRadius, _spawnRadius + 20f);
            recallSqr *= recallSqr;
            float touchedSqr = TouchedDistance * TouchedDistance;
            int recalled = 0;
            for (int i = _live.Count - 1; i >= 0 && recalled < _recallsPerScan; i--)
            {
                Live live = _live[i];
                HeldItemBase item = live.Item;
                bool sourceGone = live.Source == null || !live.Source.isActiveAndEnabled || !_pending.ContainsKey(live.Source);
                bool consumed = item == null || !item.IsSpawned;
                bool touched = !consumed && (item.IsHeld.Value || item.IsPouchedLocally || item.IsSwallowedLocally
                                             || (item.transform.position - live.SpawnPosition).sqrMagnitude > touchedSqr);
                if (sourceGone || consumed || touched)
                {
                    // Released legs are cleaned by StationDirector; consumed/touched items are players' business now.
                    _live.RemoveAt(i);
                    continue;
                }
                if (!item.IsDormant || director.Focus.NearestSqrDistance(item.transform.position) <= recallSqr) continue;

                _live.RemoveAt(i);
                _pending[live.Source].Add(live.Pending);
                item.Server_RemoveFromWorld();
                recalled++;
            }
        }

        private static int LegOf(MonoBehaviour source) => source switch
        {
            LegLandmarks landmarks => landmarks.Leg,
            LegFieldLoot field => field.Leg,
            _ => -1,
        };

        private HeldItemBase Spawn(Pending pending, int leg)
        {
            LandmarkLootSpot spot = pending.Spot;
            Quaternion rotation = Quaternion.Euler(0f, spot.Yaw, 0f) * pending.Prefab.transform.rotation;
            if (spot.Tumble) rotation = Quaternion.Euler(0f, spot.Yaw, 0f) * Quaternion.Euler(0f, 0f, UnityEngine.Random.value < 0.5f ? 0f : 180f)
                                        * pending.Prefab.transform.rotation;
            HeldItemBase item = Instantiate(pending.Prefab, spot.Position, rotation);
            if (item is Flashlight lamp) lamp.Server_SetLitOnSpawn(true); // prefab default is off (carried); a placed one is a beacon
            // Rest the lowest point of the visual on the spot (renderer bounds are valid right after Instantiate).
            item.GetComponentsInChildren(false, _renderers);
            float bottom = float.MaxValue;
            foreach (Renderer r in _renderers)
                if (r.enabled && r is MeshRenderer or SkinnedMeshRenderer) bottom = Mathf.Min(bottom, r.bounds.min.y);
            // Flat items sink into the PSX-snapped ground: lift them a little.
            float gap = _groundGap + (spot.Tumble ? _flatLift : 0f);
            if (bottom < float.MaxValue) item.transform.position += Vector3.up * (spot.Position.y + gap - bottom);
            if (spot.Note != null && item is PaperSheet sheet)
            {
                string text = PaperSheetArt.SanitizeNote(spot.Note);
                if (text != spot.Note) Debug.LogWarning($"[{nameof(LandmarkLootSpawner)}] Note does not fit a sheet and was cut: '{spot.Note}'.", this);
                sheet.Server_PresetContent(new PaperContent
                {
                    Kind = PaperKind.TrailNote, Seed = text.GetHashCode(), NoteText = new FixedString512Bytes(text),
                });
            }
            // Requisitions recognize these by origin; a recalled item is tagged again on respawn.
            ItemOrigin origin = spot.Note != null && item is PaperSheet ? ItemOrigin.TrailNote : spot.Origin;
            if (origin != ItemOrigin.None) item.Server_SetOrigin(origin, leg);
            if (pending.Anomaly != AnomalyType.None)
            {
                AnomalySettingsSO settings = _registry.Value.TryGetFirst(out StationDirector stations) && stations.LegRules != null
                    ? stations.LegRules.Anomalies : null;
                if (item is Remnant remnant) remnant.Server_SetAnomaly(pending.Anomaly, settings, pending.AnomalyValueRoll);
                else Debug.LogError($"[{nameof(LandmarkLootSpawner)}] Anomaly {pending.Anomaly} on non-Remnant {item.name}.", this);
            }
            try
            {
                item.NetworkObject.Spawn(destroyWithScene: true);
            }
            catch
            {
                Destroy(item.gameObject); // no orphan clone; the caller logs
                throw;
            }
            return item;
        }
    }
}
