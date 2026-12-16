using Avgurenok.API;
using Cysharp.Threading.Tasks;
using Unity.Scripting.LifecycleManagement;
using System;
using System.Collections.Generic;
using System.Text;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Server-only spawner for TrailHunter. Listens to ITrainProximityService and sends a hunter
    /// after players who stay far from the train — by default only ISOLATED ones, so the mechanic
    /// teaches "don't wander alone" instead of "don't go far", rewarding coordination.
    /// The hunter doesn't kill or freeze on its own: on catching up it takes warmth (PlayerWarmth.Server_ApplyHunterStrike:
    /// warmth loss, stun, scattered items). Heat loss kills. Lives in the Game scene next to TrainProximityService.
    /// Leg pacing: no hunts below _minTensionToHunt (the first third of a leg); just above it the hunter is rare, then
    /// grows bolder toward the station (shorter trail, sustain and cooldown, smaller isolation radius).
    /// </summary>
    [DefaultExecutionOrder(150)] // after TrainProximityService (100)
    public class TrailHuntDirector : MonoBehaviour, IRuntimable
    {
        [Header("Prefab")]
        [SerializeField, RequiredValue] private GameObject _hunterPrefab;

        [Header("Trigger")]
        [Tooltip("Minimum tier from TrainProximityConfig. 2 = Danger with the default config (110 m).")]
        [SerializeField, Min(1)] private int _minTierToHunt = 2;
        [Tooltip("Seconds in tier before a hunt. Randomized per player in this range so it doesn't read as a timer.")]
        [SerializeField] private Vector2 _sustainedSecondsRange = new(15f, 35f);

        [Header("Isolation")]
        [Tooltip("Hunt only isolated players. Disabling turns the monster into a plain distance penalty.")]
        [SerializeField] private bool _requireIsolation = true;
        [Tooltip("No hunt if a living teammate is closer than this.")]
        [SerializeField] private float _isolationRadius = 45f;

        [Header("Spawn")]
        [Tooltip("Minimum trail length for a hunt to start. Shorter would spawn the monster in the player's face.")]
        [SerializeField] private float _minTrailLengthMeters = 25f;
        [Tooltip("How many meters BEHIND along the trail the monster appears. Clamped by trail length.")]
        [SerializeField] private float _spawnBehindMeters = 45f;
        [Tooltip("Straight-line (planar) minimum from the player to the spawn point; looped trails are searched further back.")]
        [SerializeField, Min(10f)] private float _minSpawnClearanceMeters = 40f;
        [Tooltip("Delay between the telegraph (FX/audio) and the actual spawn.")]
        [SerializeField] private float _telegraphSeconds = 6f;

        [Header("Limits")]
        [SerializeField, Min(1)] private int _maxConcurrentHunts = 2;
        [Tooltip("A second hunt may run alongside another (active or telegraphing) only if the two victims are at least this " +
                 "far apart, m (planar). 0 = no restriction.")]
        [SerializeField, Min(0f)] private float _minVictimSeparationMeters = 130f;
        [SerializeField] private float _perPlayerCooldownSeconds = 260f;

        [Header("Leg pacing (StationDirector.Server_Tension)")]
        [Tooltip("Trail a player must lay away from home before a hunt can trigger, m: x at _minTensionToHunt, y at full " +
                 "tension (never below the spawn distance). Landmarks lie 140-260 m out, so walking to one is not enough: " +
                 "it is the long stay or the wander past it that calls the hunter.")]
        [SerializeField] private Vector2 _triggerTrailMeters = new(220f, 170f);
        [Tooltip("Sustained-seconds multiplier: x at _minTensionToHunt (rare), y at full tension (quick).")]
        [SerializeField] private Vector2 _sustainedScale = new(1.5f, 0.5f);
        [Tooltip("At full tension the isolation radius and the cooldown shrink to these shares (from x1 at the minimum).")]
        [SerializeField, Range(0.1f, 1f)] private float _isolationAtFullTension = 0.6f;
        [SerializeField, Range(0.1f, 1f)] private float _cooldownAtFullTension = 0.5f;

        [Header("Temperament (character)")]
        [Tooltip("The hunter's mood, rolled per player at the start of each sortie (and re-rolled after a hunt). " +
                 "Sleeper never comes (until the player overstays), Drowsy is late, Steady is the baseline, Eager comes early. " +
                 "Weight = relative chance; Sustain/Trail scale the waiting time and the needed trail; TensionShift moves the " +
                 "leg-tension threshold (negative = may start earlier in the leg).")]
        [SerializeField] private Temperament[] _temperaments =
        {
            new(HunterMood.Sleeper, 12f, 1f, 1f, 0.1f),
            new(HunterMood.Drowsy, 25f, 2f, 1.3f, 0.08f),
            new(HunterMood.Steady, 38f, 1f, 1f, 0f),
            new(HunterMood.Eager, 25f, 0.55f, 0.8f, -0.1f),
        };
        [Tooltip("Mood weights right after a hunt (the hunter is sated): Sleeper, Drowsy, Steady, Eager.")]
        [SerializeField] private Vector4 _satedWeights = new(25f, 35f, 30f, 10f);
        [Tooltip("A Sleeper wakes up (becomes Drowsy) once the player has stayed out this long without going home, s.")]
        [SerializeField] private float _sleeperWakeSeconds = 360f;
        [Tooltip("Per-sortie random multiplier on the waiting time, on top of the mood.")]
        [SerializeField] private Vector2 _sustainJitter = new(0.75f, 1.35f);
        [Tooltip("Random multiplier on the cooldown after a hunt and on the telegraph length.")]
        [SerializeField] private Vector2 _cooldownJitter = new(0.8f, 1.4f);
        [SerializeField] private Vector2 _telegraphJitter = new(0.6f, 1.5f);
        [Tooltip("Time spent in the Safe tier after which the next time outside counts as a new sortie, s.")]
        [SerializeField] private float _sortieGapSeconds = 10f;

        public enum HunterMood { Sleeper, Drowsy, Steady, Eager }

        [Serializable]
        public struct Temperament
        {
            public HunterMood Mood;
            [Min(0f)] public float Weight;
            [Min(0.05f)] public float SustainScale;
            [Min(0.05f)] public float TrailScale;
            public float TensionShift;

            public Temperament(HunterMood mood, float weight, float sustainScale, float trailScale, float tensionShift)
            {
                Mood = mood;
                Weight = weight;
                SustainScale = sustainScale;
                TrailScale = trailScale;
                TensionShift = tensionShift;
            }
        }

        /// <summary>lobbyPlayerId. Hook the warning FX/audio orchestra here — fires _telegraphSeconds before the spawn.</summary>
        public event Action<string> OnHuntTelegraphed;
        public event Action<string> OnHuntStarted;
        public event Action<string, HuntEndReason> OnHuntFinished;

        private sealed class HuntState
        {
            public float SustainedThreshold;
            public float SustainJitter = 1f;
            public HunterMood Mood = HunterMood.Steady;
            public float LastAwayTime = float.NegativeInfinity;
            public float CooldownUntil;
            public bool IsPending;
            public TrailHunter ActiveHunter;
        }

        private readonly Dictionary<string, HuntState> _stateByLobbyId = new();
        private readonly Dictionary<TrailHunter, string> _lobbyIdByHunter = new();

        private IRuntimeRegistry _runtimeRegistry;
        private ITrainProximityService _proximityService;
        private IPlayerRegistry _playerRegistry;
        private IDisposable _serviceSubscription;

        private bool _prefabCheckDone;
        private bool _isPrefabRegistered;

        private void Awake()
        {
            _runtimeRegistry = ServiceLocator.Resolve<IRuntimeRegistry>();
            _runtimeRegistry.Register(this);
            _runtimeRegistry.Slot<StationDirector>().Bind(stations =>
            {
                stations.OnPhaseChanged += HandlePhaseChanged;
                return () => stations.OnPhaseChanged -= HandlePhaseChanged;
            }).AddTo(this);
        }

        // Docking ends every hunt: the station never has monsters, and a hunter must not straddle a world rebase.
        private void HandlePhaseChanged(StationPhase phase, int station)
        {
            if (phase != StationPhase.Docked || NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer) return;
            int ended = 0;
            foreach (TrailHunter hunter in new List<TrailHunter>(_lobbyIdByHunter.Keys))
            {
                if (hunter == null || !hunter.IsSpawned) continue;
                hunter.Server_Abort(HuntEndReason.TargetReachedTrain);
                ended++;
            }
            if (ended > 0) Debug.Log($"[{nameof(TrailHuntDirector)}] Docked at station {station}: ended {ended} hunt(s).", this);
        }

        private void OnEnable()
        {
            _serviceSubscription = _runtimeRegistry.Subscribe<ITrainProximityService>(
                onAdd: HandleProximityServiceAdded,
                onRemove: HandleProximityServiceRemoved);
        }

        private void OnDisable()
        {
            _serviceSubscription?.Dispose();
            _serviceSubscription = null;
            HandleProximityServiceRemoved(_proximityService);
        }

        private void OnDestroy() => _runtimeRegistry?.Unregister(this);

        private void HandleProximityServiceAdded(ITrainProximityService service)
        {
            _proximityService = service;
            service.OnPlayerSustainedTier += HandlePlayerSustainedTier;
        }

        private void HandleProximityServiceRemoved(ITrainProximityService service)
        {
            if (service == null || _proximityService != service) return;
            service.OnPlayerSustainedTier -= HandlePlayerSustainedTier;
            _proximityService = null;
        }

        private void HandlePlayerSustainedTier(string lobbyPlayerId, int tierIndex, float sustainedSeconds)
        {
            if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer) return;

            HuntState state = GetOrCreateState(lobbyPlayerId);
            if (sustainedSeconds > 0f) TrackSortie(state, sustainedSeconds);
            if (Server_CheatDisabled) return;
            if (!_runtimeRegistry.TryGetFirst(out StationDirector stations) || !stations.CurrentLegRules.Hunter) return;
            if (state.Mood == HunterMood.Sleeper) return;
            Temperament mood = TemperamentOf(state.Mood);
            float boldness = Boldness(stations.Server_Tension, mood.TensionShift);
            if (boldness < 0f) return;

            if (tierIndex < _minTierToHunt) return;
            // Executive boots (ThreatAttention, soft: more hunts overall would hit the crew): wakes a bit sooner, shorter trail.
            PlayerComponentsContainer player = ResolvePlayer(lobbyPlayerId);
            float sustainNeeded = ThreatAttention.SoftDelay(player, state.SustainedThreshold * state.SustainJitter * mood.SustainScale
                                  * Mathf.Lerp(_sustainedScale.x, _sustainedScale.y, boldness));
            if (sustainedSeconds < sustainNeeded) return;
            if (state.IsPending || state.ActiveHunter != null) return;
            if (Time.time < state.CooldownUntil) return;
            if (ActiveOrPendingHunts() >= _maxConcurrentHunts) return;

            if (!TryResolveRecorder(lobbyPlayerId, out PlayerTrailRecorder recorder)) return;
            if (IsAdrenalized(recorder)) return;
            if (IsNearOtherVictim(lobbyPlayerId, recorder)) return;

            // Trail must be long enough to hide the spawn point, or the hunter materialises in
            // the player's face — the trail only exists beyond the safe tier, so it starts short.
            float trailNeeded = Mathf.Max(_spawnBehindMeters,
                ThreatAttention.SoftDelay(player, Mathf.Lerp(_triggerTrailMeters.x, _triggerTrailMeters.y, boldness) * mood.TrailScale));
            if (recorder.Trail == null || recorder.Trail.TotalLengthMeters < trailNeeded) return;
            if (_requireIsolation && !IsIsolated(recorder, _isolationRadius * Mathf.Lerp(1f, _isolationAtFullTension, boldness))) return;

            state.IsPending = true;
            OnHuntTelegraphed?.Invoke(lobbyPlayerId);
            SpawnAfterTelegraphAsync(lobbyPlayerId, recorder).Forget();
        }

        /// <summary>
        /// Server-only. Starts a hunt immediately, skipping tier, isolation, telegraph and cooldown, but only for a living
        /// player away from home with a trail of at least _minTrailLengthMeters. Used by cheats (Boot/Cheats/HunterCheats)
        /// and future scripted events. Returns true if the hunt started.
        /// </summary>
        public bool Server_ForceHunt(PlayerTrailRecorder recorder)
        {
            if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer) return false;
            if (recorder == null || !recorder.IsSpawned || !recorder.IsAlive || recorder.IsHome) return false;
            if (recorder.Trail == null || recorder.Trail.TotalLengthMeters < _minTrailLengthMeters) return false;

            string lobbyId = recorder.Player != null ? recorder.Player.LobbyPlayerId : null;
            if (string.IsNullOrEmpty(lobbyId)) return false;

            HuntState state = GetOrCreateState(lobbyId);
            if (state.ActiveHunter != null || state.IsPending) return false;

            Server_SpawnHunter(lobbyId, recorder, state);
            return state.ActiveHunter != null;
        }

        /// <summary>Cheats: no automatic hunts and no telegraphed ones (Server_ForceHunt still works). Survives restarts.</summary>
        [NoAutoStaticsCleanup]
        public static bool Server_CheatDisabled { get; set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => Server_CheatDisabled = false;

        /// <summary>Server-only. Despawns every live hunter (their end handler frees the slots). Returns the count.</summary>
        public int Server_DespawnAll()
        {
            if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer) return 0;
            int count = 0;
            foreach (TrailHunter hunter in new List<TrailHunter>(_lobbyIdByHunter.Keys))
            {
                if (hunter == null || hunter.NetworkObject == null || !hunter.NetworkObject.IsSpawned) continue;
                hunter.NetworkObject.Despawn();
                count++;
            }
            return count;
        }

        /// <summary>An Adrenalin boost blocks every hunt start on the player (trigger, telegraph end, cheats).</summary>
        private static bool IsAdrenalized(PlayerTrailRecorder recorder) =>
            recorder != null && recorder.Player != null
            && (recorder.Player.AdrenalinBoost.IsBoosted || (recorder.Player.Health != null && recorder.Player.Health.IsShielded));

        private int ActiveOrPendingHunts()
        {
            int pending = 0;
            foreach (HuntState state in _stateByLobbyId.Values)
                if (state.IsPending) pending++;

            return _lobbyIdByHunter.Count + pending;
        }

        /// <summary>True if another player is being hunted (or about to be) closer than _minVictimSeparationMeters.</summary>
        private bool IsNearOtherVictim(string lobbyPlayerId, PlayerTrailRecorder candidate)
        {
            if (_minVictimSeparationMeters <= 0f) return false;

            float sqrMin = _minVictimSeparationMeters * _minVictimSeparationMeters;
            Vector3 candidatePos = candidate.transform.position;
            foreach (var kvp in _stateByLobbyId)
            {
                if (kvp.Key == lobbyPlayerId) continue;
                if (!kvp.Value.IsPending && kvp.Value.ActiveHunter == null) continue;
                if (!TryResolveRecorder(kvp.Key, out PlayerTrailRecorder victim)) continue;

                Vector3 delta = victim.transform.position - candidatePos;
                delta.y = 0f;
                if (delta.sqrMagnitude < sqrMin) return true;
            }
            return false;
        }

        private HuntState GetOrCreateState(string lobbyPlayerId)
        {
            if (_stateByLobbyId.TryGetValue(lobbyPlayerId, out var existing)) return existing;

            var state = new HuntState();
            RollMood(state, sated: false);
            _stateByLobbyId[lobbyPlayerId] = state;
            return state;
        }

        /// <summary>A new sortie = the first time outside Safe after at least _sortieGapSeconds at home; the mood is re-rolled.
        /// A Sleeper wakes up if the player overstays.</summary>
        private void TrackSortie(HuntState state, float sustainedSeconds)
        {
            if (Time.time - state.LastAwayTime > _sortieGapSeconds) RollMood(state, sated: false);
            state.LastAwayTime = Time.time;
            if (state.Mood == HunterMood.Sleeper && sustainedSeconds > _sleeperWakeSeconds) state.Mood = HunterMood.Drowsy;
        }

        private void RollMood(HuntState state, bool sated)
        {
            state.SustainedThreshold = UnityEngine.Random.Range(_sustainedSecondsRange.x, _sustainedSecondsRange.y);
            state.SustainJitter = UnityEngine.Random.Range(_sustainJitter.x, _sustainJitter.y);

            float total = 0f;
            foreach (Temperament t in _temperaments) total += WeightOf(t, sated);
            float pick = UnityEngine.Random.value * total;
            foreach (Temperament t in _temperaments)
            {
                float weight = WeightOf(t, sated);
                if (weight <= 0f) continue;
                state.Mood = t.Mood;
                pick -= weight;
                if (pick <= 0f) return;
            }
        }

        private float WeightOf(Temperament t, bool sated) => !sated ? t.Weight : t.Mood switch
        {
            HunterMood.Sleeper => _satedWeights.x,
            HunterMood.Drowsy => _satedWeights.y,
            HunterMood.Steady => _satedWeights.z,
            _ => _satedWeights.w,
        };

        private Temperament TemperamentOf(HunterMood mood)
        {
            foreach (Temperament t in _temperaments)
                if (t.Mood == mood) return t;
            return new Temperament(mood, 1f, 1f, 1f, 0f);
        }

        /// <summary>Diagnostics for cheats: "name=Mood(sustain x, jitter x)" per tracked player.</summary>
        public string Server_DescribeMoods()
        {
            var sb = new System.Text.StringBuilder();
            foreach (var kvp in _stateByLobbyId)
            {
                if (sb.Length > 0) sb.Append("; ");
                sb.Append(kvp.Key).Append('=').Append(kvp.Value.Mood)
                  .Append(" (needs ").Append(Mathf.RoundToInt(kvp.Value.SustainedThreshold * kvp.Value.SustainJitter * TemperamentOf(kvp.Value.Mood).SustainScale))
                  .Append(" s base)");
            }
            return sb.ToString();
        }

        private bool TryResolveRecorder(string lobbyPlayerId, out PlayerTrailRecorder recorder)
        {
            recorder = null;
            PlayerComponentsContainer container = ResolvePlayer(lobbyPlayerId);
            if (container == null) return false;

            recorder = container.GetComponentInChildren<PlayerTrailRecorder>(true);
            return recorder != null && recorder.IsAlive;
        }

        private PlayerComponentsContainer ResolvePlayer(string lobbyPlayerId)
        {
            if (_playerRegistry == null && !_runtimeRegistry.TryGetFirst(out _playerRegistry)) return null;
            return _playerRegistry.TryResolveContainer(lobbyPlayerId, out PlayerComponentsContainer container) ? container : null;
        }

        /// <summary>
        /// A dead or despawned companion cannot help, so they don't count as company — otherwise
        /// a player whose only partner froze to death is effectively alone yet permanently
        /// shielded from the hunt. A stunned teammate still counts: they're nearby and will get up.
        /// </summary>
        /// <summary>-1 below _minTensionToHunt (no hunts), else 0..1 from that threshold to full tension.</summary>
        private float Boldness(float tension, float shift = 0f)
        {
            float min = Mathf.Clamp(MinTensionToHunt() + shift, 0.02f, 0.95f);
            return tension < min ? -1f : Mathf.InverseLerp(min, 1f, tension);
        }

        /// <summary>
        /// No hunts below this leg tension (route difficulty: the first third of an early leg, less later). Just above
        /// it the hunter is rare (long sustain, long trail); toward the station it grows bold.
        /// </summary>
        private float MinTensionToHunt() =>
            _runtimeRegistry.TryGetFirst(out StationDirector stations) && stations.Difficulty != null
                ? stations.Difficulty.HunterMinTension(stations.StationIndex) : DefaultMinTensionToHunt;

        private const float DefaultMinTensionToHunt = 0.2f;

        private bool IsIsolated(PlayerTrailRecorder candidate, float radius)
        {
            float sqrRadius = radius * radius;

            foreach (PlayerTrailRecorder other in _runtimeRegistry.GetAll<PlayerTrailRecorder>())
            {
                if (other == null || other == candidate) continue;
                if (!other.IsSpawned) continue;
                if (other.IsHome || !other.IsAlive) continue; // home or dead means not nearby
                if ((other.transform.position - candidate.transform.position).sqrMagnitude > sqrRadius) continue;

                return false;
            }
            return true;
        }

        private async UniTaskVoid SpawnAfterTelegraphAsync(string lobbyPlayerId, PlayerTrailRecorder recorder)
        {
            float telegraph = _telegraphSeconds * UnityEngine.Random.Range(_telegraphJitter.x, _telegraphJitter.y);
            bool canceled = await UniTask.Delay(TimeSpan.FromSeconds(telegraph),
                cancellationToken: destroyCancellationToken).SuppressCancellationThrow();

            HuntState state = GetOrCreateState(lobbyPlayerId);
            state.IsPending = false;
            if (canceled || Server_CheatDisabled) return;

            // Player may have run home during the telegraph — that's a legitimate escape.
            if (recorder == null || recorder.IsHome || !recorder.IsAlive || recorder.Trail == null) return;
            if (recorder.Trail.TotalLengthMeters < _minTrailLengthMeters) return;

            Server_SpawnHunter(lobbyPlayerId, recorder, state);
        }

        private void Server_SpawnHunter(string lobbyPlayerId, PlayerTrailRecorder recorder, HuntState state)
        {
            if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer) return;

            if (IsAdrenalized(recorder)) return;
            // The station never has monsters (and the world may rebase while Docked).
            if (_runtimeRegistry.TryGetFirst(out StationDirector stations) && stations.Phase == StationPhase.Docked) return;

            Server_ValidatePrefabRegistration();

            GameObject instance = Instantiate(_hunterPrefab);
            var networkObject = instance.GetComponent<NetworkObject>();
            var hunter = instance.GetComponent<TrailHunter>();

            if (networkObject == null || hunter == null)
            {
                Debug.LogError($"[{nameof(TrailHuntDirector)}] Prefab needs NetworkObject and TrailHunter.", instance);
                Destroy(instance);
                return;
            }

            if (!hunter.Server_PrepareHunt(recorder, _spawnBehindMeters, _minSpawnClearanceMeters)) { Destroy(instance); return; }
            // Route difficulty: the long-hunt ramp (its main difficulty switch) grows a little per leg.
            // Executive boots (ThreatAttention): the ramp toward that victim climbs x attention.
            float attention = ThreatAttention.Of(PlayerComponentsContainer.Of(recorder));
            if (_runtimeRegistry.TryGetFirst(out StationDirector route) && route.Difficulty != null)
                hunter.Server_SetRampStepSpeed(route.Difficulty.HunterRampStepSpeed(route.StationIndex) * attention);
            else if (attention > 1f)
                hunter.Server_SetRampStepSpeed(hunter.RampStepSpeed * attention);

            networkObject.Spawn(destroyWithScene: true);

            hunter.OnHuntEnded += HandleHuntEnded;
            state.ActiveHunter = hunter;
            _lobbyIdByHunter[hunter] = lobbyPlayerId;
            OnHuntStarted?.Invoke(lobbyPlayerId);
        }

        private void HandleHuntEnded(TrailHunter hunter, HuntEndReason reason)
        {
            hunter.OnHuntEnded -= HandleHuntEnded;

            if (!_lobbyIdByHunter.Remove(hunter, out string lobbyPlayerId)) return;

            HuntState state = GetOrCreateState(lobbyPlayerId);
            state.ActiveHunter = null;
            float boldness = _runtimeRegistry.TryGetFirst(out StationDirector stations) ? Boldness(stations.Server_Tension) : 0f;
            // No ThreatAttention here on purpose: a shorter cooldown per wearer would chain hunts across a crew in boots.
            state.CooldownUntil = Time.time + _perPlayerCooldownSeconds * Mathf.Lerp(1f, _cooldownAtFullTension, Mathf.Max(0f, boldness))
                                  * UnityEngine.Random.Range(_cooldownJitter.x, _cooldownJitter.y);
            RollMood(state, sated: true);

            OnHuntFinished?.Invoke(lobbyPlayerId, reason);
        }

        /// <summary>
        /// Diagnostics, NOT a gate. Checks exactly the table clients use to create the object on spawn:
        /// NetworkPrefabOverrideLinks by GlobalObjectIdHash.
        /// </summary>
        private void Server_ValidatePrefabRegistration()
        {
            if (_prefabCheckDone) return;
            _prefabCheckDone = true;

            NetworkManager manager = NetworkManager.Singleton;
            NetworkObject prefabObject = _hunterPrefab != null ? _hunterPrefab.GetComponent<NetworkObject>() : null;

            if (manager == null || prefabObject == null)
            {
                Debug.LogError($"[{nameof(TrailHuntDirector)}] No NetworkManager, or no NetworkObject on the prefab root.", _hunterPrefab);
                return;
            }

            if (prefabObject.PrefabIdHash == 0)
            {
                Debug.LogError($"[{nameof(TrailHuntDirector)}] PrefabIdHash = 0: not a prefab asset " +
                               $"or NetworkObject not initialized.", _hunterPrefab);
                return;
            }

            if (manager.NetworkConfig.Prefabs.NetworkPrefabOverrideLinks.ContainsKey(prefabObject.PrefabIdHash))
                return;

            Server_DumpRegisteredPrefabs(manager, prefabObject);
        }

        private static void Server_DumpRegisteredPrefabs(NetworkManager manager, NetworkObject expected)
        {
            var builder = new StringBuilder();
            builder.AppendLine($"[{nameof(TrailHuntDirector)}] Hash '{expected.name}' = {expected.PrefabIdHash} — " +
                               $"NOT found in NetworkPrefabOverrideLinks.");
            builder.AppendLine($"Active NetworkManager: '{manager.name}', scene '{manager.gameObject.scene.name}', " +
                               $"total prefabs: {manager.NetworkConfig.Prefabs.Prefabs.Count}");

            foreach (var pair in manager.NetworkConfig.Prefabs.NetworkPrefabOverrideLinks)
                builder.AppendLine($"  {pair.Key} → {(pair.Value.Prefab != null ? pair.Value.Prefab.name : "<null>")}");

            Debug.LogWarning(builder.ToString());
        }
    }
}