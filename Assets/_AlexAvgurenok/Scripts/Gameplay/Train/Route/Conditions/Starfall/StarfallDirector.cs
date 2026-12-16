using System;
using System.Collections.Generic;
using Avgurenok.API;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>One fall from the sky: where from, where it lands, when (server clock), what curse it carries.</summary>
    public struct StarfallEvent : INetworkSerializable, IEquatable<StarfallEvent>
    {
        public Vector3 From;
        public Vector3 To;
        /// <summary>Server clock (GameClock.ServerNow) of the start of the fall.</summary>
        public double Start;
        public float Duration;
        public AnomalyType Type;
        public uint Seed;

        public double Impact => Start + Duration;

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref From);
            serializer.SerializeValue(ref To);
            serializer.SerializeValue(ref Start);
            serializer.SerializeValue(ref Duration);
            serializer.SerializeValue(ref Type);
            serializer.SerializeValue(ref Seed);
        }

        public bool Equals(StarfallEvent o) => From == o.From && To == o.To && Start.Equals(o.Start) && Seed == o.Seed;
        public override bool Equals(object obj) => obj is StarfallEvent o && Equals(o);
        public override int GetHashCode() => HashCode.Combine(From, To, Start, Seed);
    }

    /// <summary>
    /// Starfall leg condition: during the leg 2-3 anomalous Remnants fall from the sky (LegConditionEffects.Starfalls).
    /// Server: spreads the falls over the leg, each lands only on a valid anomaly spot (Danger tier + margin from every
    /// track tile, beside a waiting field-loot spot), ahead of the train and within sight; at impact it spawns the cursed
    /// Remnant. Every machine draws each fall from the replicated list (StarfallFx: trail, crater, smoke, light column),
    /// late joiners included. The list is cleared when the next leg's condition locks.
    /// </summary>
    public class StarfallDirector : NetworkBehaviour, IRuntimable
    {
        [Tooltip("Falls are spread over this leg progress window.")]
        [SerializeField] private Vector2 _progressWindow = new(0.12f, 0.78f);
        [Tooltip("Landing distance from the train, m (the anomaly rule keeps it at least ~180 m from the track).")]
        [SerializeField] private Vector2 _landingRange = new(150f, 420f);
        [Tooltip("Seconds of the flight across the sky, min..max.")]
        [SerializeField] private Vector2 _flightSeconds = new(7f, 9.5f);
        [Tooltip("Start of the flight: this high above the landing point, m.")]
        [SerializeField] private Vector2 _launchHeight = new(380f, 520f);
        [Tooltip("...this far past the track on the other side from the landing, m (so it always crosses the track)...")]
        [SerializeField] private Vector2 _launchBeyondTrack = new(320f, 520f);
        [Tooltip("...and this far ahead (+) or back (-) along the train's heading from the landing, m.")]
        [SerializeField] private Vector2 _launchAlong = new(-60f, 160f);
        [Tooltip("Preferred landing side of the track, seen along the heading: -1 left (flies right to left), +1 right, 0 any.")]
        [SerializeField, Range(-1, 1)] private int _landingSide = -1;
        [SerializeField] private StarfallFx _fxPrefab;

        private readonly NetworkList<StarfallEvent> _events = new();
        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private readonly Lazy<IAudioWriteService> _audio = new(() => ServiceLocator.Resolve<IAudioWriteService>());
        private readonly List<StarfallFx> _fx = new();
        private readonly List<float> _schedule = new();
        private readonly List<int> _spawnedImpacts = new();
        private StationDirector _stations;
        private LegConditionDirector _conditions;
        private int _plannedLeg = -1;
        private System.Random _rng;

        public int Count => _events.Count;
        public StarfallEvent this[int i] => _events[i];
        /// <summary>Server: falls still waiting on this leg.</summary>
        public int Server_Pending => _schedule.Count;

        private void Awake()
        {
            _stations = RunSystems.Find<StationDirector>(this);
            _conditions = RunSystems.Find<LegConditionDirector>(this);
        }

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            _events.OnListChanged += HandleListChanged;
            _registry.Value.Register(this);
            RebuildFx();
        }

        public override void OnNetworkDespawn()
        {
            _events.OnListChanged -= HandleListChanged;
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry)) registry.Unregister(this);
            ClearFx();
            base.OnNetworkDespawn();
        }

        private void HandleListChanged(NetworkListEvent<StarfallEvent> change) => RebuildFx();

        private void RebuildFx()
        {
            // Few events per leg: rebuild the whole set, keeping FX already running for the same event.
            var keep = new List<StarfallFx>();
            for (int i = 0; i < _events.Count; i++)
            {
                StarfallEvent e = _events[i];
                StarfallFx existing = _fx.Find(f => f != null && f.Event.Equals(e));
                if (existing != null)
                {
                    keep.Add(existing);
                    continue;
                }
                if (_fxPrefab == null)
                {
                    Debug.LogError($"[{nameof(StarfallDirector)}] No FX prefab: run IRON MAW/Route/Setup Leg Conditions.", this);
                    break;
                }
                StarfallFx fx = Instantiate(_fxPrefab);
                fx.Play(e);
                keep.Add(fx);
            }
            foreach (StarfallFx f in _fx)
                if (f != null && !keep.Contains(f)) Destroy(f.gameObject);
            _fx.Clear();
            _fx.AddRange(keep);
        }

        private void ClearFx()
        {
            foreach (StarfallFx f in _fx)
                if (f != null) Destroy(f.gameObject);
            _fx.Clear();
        }

        // ─── Server ──────────────────────────────────────────────────────────────

        private void Update()
        {
            if (!IsServer || !IsSpawned || _stations == null || _conditions == null) return;
            LegConditionState s = _conditions.State;
            if (s.Station != _plannedLeg && s.Locked) Server_PlanLeg(s.Station, _conditions.Current);
            if (_stations.Phase != StationPhase.Cruising || _schedule.Count == 0) { Server_LandDue(); return; }
            if (_stations.TryGetLegProgress(out float progress) && progress >= _schedule[0])
            {
                if (Server_TryLaunch(s.Station)) _schedule.RemoveAt(0);
                else _schedule[0] = progress + 0.03f; // no spot in sight yet: try a little further on
            }
            Server_LandDue();
        }

        private void Server_PlanLeg(int leg, LegConditionSO condition)
        {
            _plannedLeg = leg;
            _schedule.Clear();
            _spawnedImpacts.Clear();
            _events.Clear(); // the previous leg's craters are behind sealed gates
            Vector2Int range = condition != null ? condition.Effects.Starfalls : Vector2Int.zero;
            if (range.y <= 0) return;
            ulong seed = ServiceLocator.TryResolve(out IWorldSeedService seeds) && seeds.HasSeed ? seeds.Seed : 0UL;
            _rng = new System.Random(unchecked((int)(seed ^ (seed >> 32)) ^ (leg * 92821) ^ 0x57A2));
            int count = _rng.Next(Mathf.Max(0, range.x), range.y + 1);
            float span = (_progressWindow.y - _progressWindow.x) / Mathf.Max(1, count);
            for (int i = 0; i < count; i++)
                _schedule.Add(_progressWindow.x + span * (i + 0.2f + 0.6f * (float)_rng.NextDouble()));
            Debug.Log($"[{nameof(StarfallDirector)}] Leg {leg}: {count} falls at {string.Join(", ", _schedule.ConvertAll(p => p.ToString("P0")))}.", this);
        }

        /// <summary>Server (cheats, tests): one fall now, as close to the schedule rules as the leg allows.</summary>
        public bool Server_LaunchNow() => IsServer && _stations != null && Server_TryLaunch(_stations.StationIndex);

        private bool Server_TryLaunch(int leg)
        {
            AnomalySettingsSO settings = _stations.LegRules != null ? _stations.LegRules.Anomalies : null;
            TrainAuthority train = RunSystems.Of(this) != null ? RunSystems.Of(this).Train : null;
            if (settings == null || train == null || !_registry.Value.TryGetFirst(out LandmarkLootSpawner spawner)) return false;
            _rng ??= new System.Random();
            Vector3 viewer = train.transform.position;
            Vector3 forward = train.transform.forward;
            forward.y = 0f;
            forward = forward.sqrMagnitude > 1e-4f ? forward.normalized : Vector3.forward;
            if (!spawner.Server_TryFindStarfallSpot(leg, settings, viewer, forward, _landingRange, _rng, out Vector3 to, _landingSide))
                return false;

            // Launches high on the far side of the track and crosses the whole sky over the train to the landing.
            Vector3 right = Vector3.Cross(Vector3.up, forward);
            float lateral = Vector3.Dot(to - viewer, right);
            Vector3 across = lateral < 0f ? right : -right;
            Vector3 from = to + across * (Mathf.Abs(lateral) + Lerp(_launchBeyondTrack)) + forward * Lerp(_launchAlong)
                + Vector3.up * Lerp(_launchHeight);
            var e = new StarfallEvent
            {
                From = WorldOrigin.ToShared(from), // the list travels in the shared frame (WorldOrigin)
                To = WorldOrigin.ToShared(to),
                Start = GameClock.ServerNow(NetworkManager),
                Duration = Lerp(_flightSeconds),
                Type = settings.PickType((float)_rng.NextDouble()),
                Seed = (uint)_rng.Next(),
            };
            _events.Add(e);
            Debug.Log($"[{nameof(StarfallDirector)}] Fall on leg {leg}: {e.Type} at {to} ({Vector3.Distance(viewer, to):F0} m from the train).", this);
            return true;
        }

        private void Server_LandDue()
        {
            double now = GameClock.ServerNow(NetworkManager);
            for (int i = 0; i < _events.Count; i++)
            {
                if (_spawnedImpacts.Contains(i) || now < _events[i].Impact) continue;
                _spawnedImpacts.Add(i);
                ImpactRpc(_events[i].To);
                Server_SpawnRemnant(_events[i]);
            }
        }

        /// <summary>Every peer hears the comet hit the ground at the landing point (shared frame), a loud far-reaching 3D sound.</summary>
        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void ImpactRpc(Vector3 sharedTo)
        {
            SfxCue cue = AudioTuningSO.Instance.LegConditions.starfallImpact;
            if (!cue.IsSet) return;
            _audio.Value.PlaySFX(cue.sfx, WorldOrigin.FromShared(sharedTo), cue.tune.volume, cue.tune.Rolloff());
        }

        private void Server_SpawnRemnant(in StarfallEvent e)
        {
            AnomalySettingsSO settings = _stations.LegRules != null ? _stations.LegRules.Anomalies : null;
            Remnant prefab = settings != null ? settings.PickPrefab((e.Seed & 0xFFFF) / 65536f) : null;
            if (prefab == null)
            {
                Debug.LogError($"[{nameof(StarfallDirector)}] No anomalous Remnant prefab in the anomaly settings: the fall lands empty.", this);
                return;
            }
            Quaternion yaw = Quaternion.Euler(0f, (e.Seed >> 16) % 360, 0f);
            Remnant item = Instantiate(prefab, WorldOrigin.FromShared(e.To) + Vector3.up * 0.6f, yaw);
            item.Server_SetAnomaly(e.Type, settings, ((e.Seed >> 8) & 0xFFFF) / 65536f);
            try
            {
                item.NetworkObject.Spawn(destroyWithScene: true);
            }
            catch (Exception ex)
            {
                Destroy(item.gameObject);
                Debug.LogError($"[{nameof(StarfallDirector)}] Spawning the fallen {e.Type} Remnant failed: {ex}", this);
            }
        }

        private float Lerp(Vector2 range) => Mathf.Lerp(range.x, range.y, (float)_rng.NextDouble());

#if UNITY_EDITOR
        public void EditorSetup(StarfallFx prefab) => _fxPrefab = prefab;
#endif
    }
}
