using Unity.Scripting.LifecycleManagement;
using Avgurenok.API;
using System;
using Unity.Netcode;
using UnityEngine;
using Random = UnityEngine.Random;

namespace Avgurenok.Gameplay
{
    /// <summary>What makes a player stand out to the owl. Shared by the director (exposure) and the owl (target lottery).</summary>
    public static class OwlExposure
    {
        /// <summary>
        /// <paramref name="far"/>: farther than <paramref name="farDistance"/> from the train. <paramref name="big"/>: a Big
        /// item in hand. <paramref name="lit"/>: a burning light in hand. Valid on the server for every player.
        /// </summary>
        public static void Factors(PlayerComponentsContainer player, TrainAuthority train, float farDistance,
            out bool far, out bool big, out bool lit)
        {
            Vector3 feet = player.Root.position;
            far = false;
            if (train != null)
            {
                Vector3 d = feet - train.transform.position;
                d.y = 0f;
                far = d.sqrMagnitude > farDistance * farDistance;
            }

            PlayerAnimationSync sync = player.GetComponentInChildren<PlayerAnimationSync>(true);
            HeldItemBase hand = sync != null ? sync.ResolveHandItem() : null;
            big = hand != null && hand.Size == ItemSize.Big;
            lit = hand is IEmissiveLightSource light && light.CurrentBrightnessFactor > 0.2f;
        }
    }

    /// <summary>
    /// Server-side owl spawner on RunSystems/Monsters (recreated with the run on in-place restart).
    /// While players are outside the train and stations during a leg, team exposure accumulates per second:
    /// sum over exposed players of 1 × far × big item × light. When it passes a threshold rolled per visit, an owl
    /// spawns far from the exposed players and starts its count. All aboard: exposure melts. After a visit: cooldown.
    /// So the dominant "stop and scatter" play calls the owl fast, while short careful sorties rarely do.
    /// A deep sortie (POI range) weighs a bit more, a lone survivor fills exposure faster (x1.4), and the leg tension
    /// shapes the threshold (slow early, small bonus late), shrinks the cooldown and the head start before the first attack.
    /// </summary>
    public class OwlDirector : NetworkBehaviour, IRuntimable
    {
        [SerializeField, RequiredValue] private OwlMonster _owlPrefab;

        [Header("Exposure")]
        [SerializeField, Min(0f)] private float _farFromTrain = 60f;
        [SerializeField, Min(1f)] private float _farWeight = 1.6f;
        [SerializeField, Min(1f)] private float _bigItemWeight = 1.6f;
        [SerializeField, Min(1f)] private float _lightWeight = 1.3f;
        [Tooltip("Exposure needed for a visit, rolled per visit. One player outside ≈ seconds; four players fill it 4× faster.")]
        [SerializeField] private Vector2 _threshold = new(150f, 300f);
        [Tooltip("Exposure lost per second while nobody is outside.")]
        [SerializeField, Min(0f)] private float _decayPerSecond = 3f;
        [SerializeField] private Vector2 _cooldownSeconds = new(150f, 240f);
        [Tooltip("No exposure this long after the leg starts (s).")]
        [SerializeField, Min(0f)] private float _departureQuietSeconds = 40f;
        [SerializeField, Min(0.1f)] private float _tickInterval = 0.5f;

        [Header("Exposure: close to the train")]
        [Tooltip("Effective distance to the train body (PlayerTrainProximity.DistanceMeters, direction-weighted) within which " +
                 "a player counts as right by the train (the Safe tier itself is 60 m).")]
        [SerializeField, Min(1f)] private float _nearTrainMeters = 30f;
        [Tooltip("A player within _nearTrainMeters of the train body and not 'far' is right by the train: " +
                 "their exposure weighs this much. Scouts ahead of the train and anyone far keep full weight.")]
        [SerializeField, Range(0f, 1f)] private float _nearTrainWeight = 0.5f;
        [Tooltip("Spawn buffer: while every exposed player is right by the train, exposure cannot grow past this share of " +
                 "the threshold, so someone has to move farther from the train to call the owl. 1 = no buffer.")]
        [SerializeField, Range(0.3f, 1f)] private float _nearOnlyCapShare = 0.8f;

        [Header("Exposure: POI trips and small crews")]
        [Tooltip("Deep sortie (landmarks lie 140-260 m out): farther than this from the train weighs _deepWeight on top of far.")]
        [SerializeField, Min(0f)] private float _deepFromTrain = 130f;
        [SerializeField, Min(1f)] private float _deepWeight = 1.25f;
        [Tooltip("Exposure rate multiplier for a lone survivor (x1 from two players up): a group already fills exposure " +
                 "faster, a solo player used to never see the owl.")]
        [SerializeField, Min(1f)] private float _soloRateBoost = 1.4f;

        [Header("Leg pacing (StationDirector.Server_Tension)")]
        [Tooltip("Visit threshold multiplier by leg tension: slow at the start of a leg, a small bonus late (x0.85 at 0.8).")]
        [SerializeField] private AnimationCurve _thresholdByTension = new(
            new Keyframe(0f, 1.3f), new Keyframe(0.5f, 1f), new Keyframe(0.8f, 0.85f), new Keyframe(1f, 0.8f));
        [Tooltip("Cooldown after a visit shrinks to this share at full tension.")]
        [SerializeField, Range(0.1f, 1f)] private float _cooldownAtFullTension = 0.6f;
        [Tooltip("Head start before the first attack shrinks to this share of the owl's rolled grace at full tension " +
                 "(never below 0.4: at most a 60 % cut).")]
        [SerializeField, Range(0.4f, 1f)] private float _graceAtFullTension = 0.4f;

        [Header("Spawn")]
        [SerializeField, Min(30f)] private float _spawnDistance = 140f;
        [SerializeField, Min(5f)] private float _spawnAltitude = 40f;

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        private RunSystems _systems;
        private TrainAuthority Train => _systems != null ? _systems.Train : null; // Null until the train spawns here.
        private float _exposure;
        private float _currentThreshold;
        private float _cooldownUntil;
        private float _cruisingSince = -1f;
        private float _nextTickAt;
        private OwlMonster _owl;

        /// <summary>Cheats: no automatic visits (cheat visits still spawn). Survives restarts.</summary>
        [NoAutoStaticsCleanup]
        public static bool Server_CheatAutoDisabled { get; set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => Server_CheatAutoDisabled = false;

        public float Server_Exposure => _exposure;
        /// <summary>Visit threshold now: the rolled one scaled down by the leg tension.</summary>
        public float Server_Threshold => _currentThreshold * ThresholdScale(Tension()) * RouteThresholdScale();

        /// <summary>Route difficulty: later legs call the owl a little sooner (x1 without a difficulty asset).</summary>
        private float RouteThresholdScale() =>
            _registry.Value.TryGetFirst(out StationDirector stations) && stations.Difficulty != null
                ? stations.Difficulty.OwlThreshold(stations.StationIndex) : 1f;

        private float ThresholdScale(float tension) =>
            _thresholdByTension != null && _thresholdByTension.length > 0
                ? Mathf.Max(0.1f, _thresholdByTension.Evaluate(Mathf.Clamp01(tension)))
                : 1f;
        public float Server_CooldownLeft => Mathf.Max(0f, _cooldownUntil - Time.time);
        public OwlMonster Server_ActiveOwl => _owl != null && _owl.IsSpawned ? _owl : null;

        private void Awake() => _systems = RunSystems.Of(this);

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            _registry.Value.Register(this);
            _currentThreshold = Random.Range(_threshold.x, _threshold.y);
        }

        public override void OnNetworkDespawn()
        {
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry)) registry.Unregister(this);
            base.OnNetworkDespawn();
        }

        private void Update()
        {
            if (!IsServer || !IsSpawned || Train == null || Time.time < _nextTickAt) return;
            float dt = _tickInterval + (Time.time - _nextTickAt);
            _nextTickAt = Time.time + _tickInterval;

            // A leg without owls (tutorial) counts as never cruising: no exposure builds up.
            bool cruising = _registry.Value.TryGetFirst(out StationDirector stations) && stations.Phase == StationPhase.Cruising
                            && stations.CurrentLegRules.Owl;
            if (!cruising) _cruisingSince = -1f;
            else if (_cruisingSince < 0f) _cruisingSince = Time.time;

            if (Server_ActiveOwl != null || Time.time < _cooldownUntil) return;
            if (!cruising || !Train.HasBegunGameplay || Time.time - _cruisingSince < _departureQuietSeconds) return;

            float rate = ExposureRate(out bool anyBeyondNear);
            float threshold = Server_Threshold;
            if (rate <= 0f) _exposure = Mathf.Max(0f, _exposure - _decayPerSecond * dt);
            else
            {
                // Spawn buffer: a crew that stays right by the train fills exposure only up to a share of the threshold
                // (never lowers what is already there).
                float cap = anyBeyondNear ? float.MaxValue : Mathf.Max(_exposure, threshold * _nearOnlyCapShare);
                _exposure = Mathf.Min(_exposure + rate * dt, cap);
            }
            // Only while someone is outside: leftover exposure must not pass a threshold that tension shrank over
            // a fully sheltered crew (the owl used to spawn and circle the train). A near-train-only crew needs the
            // buffer to be 1 (off) to call it.
            bool mayCall = rate > 0f && (anyBeyondNear || _nearOnlyCapShare >= 1f);
            if (mayCall && _exposure >= threshold && !Server_CheatAutoDisabled) Server_SpawnVisit();
        }

        /// <summary><paramref name="anyBeyondNear"/>: some exposed player is not right by the train (within _nearTrainMeters, not far).</summary>
        private float ExposureRate(out bool anyBeyondNear)
        {
            float rate = 0f, loudest = 1f;
            int alive = 0;
            anyBeyondNear = false;
            foreach (PlayerComponentsContainer player in _registry.Value.GetAll<PlayerComponentsContainer>())
            {
                if (player == null || !player.IsSpawned || player.Health == null || player.Health.IsDead) continue;
                alive++;
                if (IsSheltered(player.Root.position)) continue;

                OwlExposure.Factors(player, Train, _farFromTrain, out bool far, out bool big, out bool lit);
                float w = 1f;
                if (far) w *= _farWeight;
                if (far && IsDeep(player.Root.position)) w *= _deepWeight;
                if (big) w *= _bigItemWeight;
                if (lit) w *= _lightWeight;
                bool near = !far && player.TrainProximity != null
                           && player.TrainProximity.DistanceMeters <= _nearTrainMeters;
                if (near) w *= _nearTrainWeight;
                else anyBeyondNear = true;
                rate += w;
                loudest = Mathf.Max(loudest, ThreatAttention.Of(player));
            }
            // Executive boots: the owl comes a bit sooner for the whole crew, the same for 1 or 4 wearers (no stacking).
            rate *= ThreatAttention.Team(loudest);
            return alive == 1 ? rate * _soloRateBoost : rate;
        }

        private bool IsDeep(Vector3 position)
        {
            Vector3 d = position - Train.transform.position;
            d.y = 0f;
            return d.sqrMagnitude > _deepFromTrain * _deepFromTrain;
        }

        private float Tension() => _registry.Value.TryGetFirst(out StationDirector stations) ? stations.Server_Tension : 0f;

        /// <summary>
        /// Server-only. Spawns an owl visit now, far from the exposed players (or the train). <paramref name="attacks"/>
        /// &lt;= 0 rolls the count; <paramref name="graceSeconds"/> &lt; 0 rolls the head start. Returns null if one is active.
        /// </summary>
        public OwlMonster Server_SpawnVisit(int attacks = -1, float graceSeconds = -1f)
        {
            if (!IsServer || _owlPrefab == null || Train == null || Server_ActiveOwl != null) return null;

            Vector3 center = ExposedCentroid(out bool anyone);
            if (!anyone) center = Train.transform.position;
            float angle = Random.value * Mathf.PI * 2f;
            Vector3 position = center + new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)) * _spawnDistance;
            position.y = center.y + _spawnAltitude;
            Vector3 toward = center - position;
            toward.y = 0f;

            OwlMonster owl = Instantiate(_owlPrefab, position, Quaternion.LookRotation(toward.normalized, Vector3.up));
            owl.NetworkObject.Spawn(destroyWithScene: true);
            owl.Server_OnVisitEnded += HandleVisitEnded;
            if (graceSeconds < 0f)
            {
                Vector2 range = _owlPrefab.GraceSeconds;
                graceSeconds = Random.Range(range.x, range.y) * Mathf.Lerp(1f, _graceAtFullTension, Tension());
            }
            // Route difficulty: a few more attacks per visit on later legs.
            if (attacks <= 0 && _registry.Value.TryGetFirst(out StationDirector route) && route.Difficulty != null)
                attacks = owl.Server_RollAttackCount() + route.Difficulty.OwlExtraAttacks(route.StationIndex);
            owl.Server_BeginVisit(attacks, graceSeconds);
            _owl = owl;
            _exposure = 0f;
            Debug.Log($"[{nameof(OwlDirector)}] Owl visit: {owl.AttacksLeft} attacks, spawned {_spawnDistance:F0} m out.", this);
            return owl;
        }

        private void HandleVisitEnded(OwlMonster owl)
        {
            if (owl != _owl) return;
            _owl = null;
            _exposure = 0f;
            _currentThreshold = Random.Range(_threshold.x, _threshold.y);
            _cooldownUntil = Time.time + Random.Range(_cooldownSeconds.x, _cooldownSeconds.y)
                             * Mathf.Lerp(1f, _cooldownAtFullTension, Tension());
        }

        private Vector3 ExposedCentroid(out bool anyone)
        {
            Vector3 sum = Vector3.zero;
            int count = 0;
            foreach (PlayerComponentsContainer player in _registry.Value.GetAll<PlayerComponentsContainer>())
            {
                if (player == null || !player.IsSpawned || player.Health == null || player.Health.IsDead) continue;
                if (IsSheltered(player.Root.position)) continue;
                sum += player.Root.position;
                count++;
            }
            anyone = count > 0;
            return anyone ? sum / count : Vector3.zero;
        }

        private bool IsSheltered(Vector3 position)
        {
            if (Train.IsInsideAnyBoardingZone(position)) return true;
            return _registry.Value.TryGetFirst(out StationDirector stations) && stations.IsInsideStation(position);
        }
    }
}
