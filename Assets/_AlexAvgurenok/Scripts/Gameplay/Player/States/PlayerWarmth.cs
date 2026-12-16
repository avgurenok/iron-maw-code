using Unity.Scripting.LifecycleManagement;
using Avgurenok.API;
using System;
using System.Collections;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Warmth: the second hidden stat next to HP. 100 = warm, 0 = death by heat loss.
    /// It acts as a leash deciding how far and how long a player can stray from the train.
    /// Server computes and writes it; only server and owner see it. The owner uses it for the screen
    /// (HeatLossScreenFX) and the frosted heart (HealthIndicator). At zero warmth HP drains in random ticks.
    /// Server-side each frame: a station restores warmth fast, the train only while its boiler is alive (BoilerHeatRate);
    /// the current leg's rules scale every loss by the player's warmth (tutorial leg); an active Adrenalin boost suspends all loss
    /// and warms the player back, loss resumes only once it ends; the Safe tier loses it very slowly;
    /// Warning and beyond lose it faster with distance; FrostAnomalyZone adds loss; a Hunter strike removes a chunk.
    /// Moving toward the train gets a hidden loss discount: a player who already made the right call should
    /// make it back, since dying three steps from the door feels unfair rather than instructive.
    /// </summary>
    public class PlayerWarmth : NetworkBehaviour
    {
        public const float Max = 100f;

        /// <summary>Number of frost stages across the scale; one stage per Max / FrostStages of lost warmth.</summary>
        public const int FrostStages = 10;

        [Header("Warm-up")]
        [Tooltip("Units/sec restored by the train or a station. 25 = from the brink of death to full in 4 s.")]
        [SerializeField, Min(0f)] private float _warmUpRate = 25f;

        [Tooltip("Units/sec restored while an Adrenalin boost is active. Heat loss is fully suspended meanwhile; " +
                 "it resumes only after the boost ends. 12 = from the brink of death to full in ~8 s.")]
        [SerializeField, Min(0f)] private float _adrenalinWarmUpRate = 12f;

        [Header("Boiler heat")]
        [Tooltip("Aboard a train with a dead boiler the player still loses warmth, this share of the Safe tier loss " +
                 "(out of the wind, so slower than outside). Above the critical zone the train heats at _warmUpRate; " +
                 "between 0 and the critical pressure its heat fades linearly. Stations always heat in full.")]
        [SerializeField, Range(0f, 1f)] private float _deadBoilerHeatLossShare = 0.5f;

        [Header("Heat loss by distance from the train (units/sec)")]
        [Tooltip("Safe tier: flat, no ramp. 0.15 = ~11 minutes from full warmth to death.")]
        [SerializeField, Min(0f)] private float _safeHeatLoss = 0.15f;

        [Tooltip("Loss at the THRESHOLD of each tier from the first (Warning, Danger, Critical...). " +
                 "Linear by distance between thresholds; past the last one it keeps growing up to _maxHeatLoss.")]
        [SerializeField] private float[] _tierHeatLoss = { 0.6f, 1.1f, 1.8f };

        [Tooltip("Loss cap far past the last threshold. 2.8 = ~36 s from full warmth to death at the worst.")]
        [SerializeField, Min(0f)] private float _maxHeatLoss = 2.8f;

        [Tooltip("Meters past the last threshold over which loss reaches _maxHeatLoss.")]
        [SerializeField, Min(1f)] private float _beyondLastTierMeters = 60f;

        [Header("Frost anomaly")]
        [Tooltip("Extra loss in units/sec while inside a FrostAnomalyZone. Adds to distance loss.")]
        [SerializeField, Min(0f)] private float _frostAnomalyHeatLoss = 5f;

        [Header("Heading to the train discount")]
        [Tooltip("LOSS multiplier while moving toward the train. Does not warm, only slows the loss.")]
        [SerializeField, Range(0f, 1f)] private float _headingDiscount = 0.35f;

        [Tooltip("Minimum velocity component toward the train (m/s) to count as heading home.")]
        [SerializeField, Min(0.1f)] private float _headingMinSpeed = 1.5f;

        [Header("Freezing (warmth 0)")]
        [Tooltip("Seconds between freeze damage ticks, random in [x, y]. The first tick comes one interval after warmth hits 0.")]
        [SerializeField] private Vector2 _freezeTickSeconds = new(2f, 3f);

        [Tooltip("HP per freeze tick, random integer in [x, y] inclusive. 3-6 at 2-3 s = ~40 s from full HP to death.")]
        [SerializeField] private Vector2Int _freezeTickDamage = new(3, 6);

        [Header("Hunter strike")]
        [SerializeField, Min(0f)] private float _hunterStrikeHeatLoss = 25f;
        [SerializeField, Min(0f)] private float _stunSeconds = 3f;

        [Tooltip("Speed multiplier while stunned: critical slowdown, not paralysis.")]
        [SerializeField, Range(0f, 1f)] private float _stunSpeedMultiplier = 0.15f;
        [Tooltip("Stun slowdown recovery curve exponent: >1 = speed returns slowly at first, then faster toward the end.")]
        [SerializeField, Min(1f)] private float _stunRecoveryExponent = 2.5f;

        [Tooltip("Screen, breath and shake of a Hunter strike or a hat-survived Owl blow. Fade and breath last as long as the server's stun.")]
        [SerializeField] private StunProfile _strikeStun = new() { ShakeAmplitude = 0.12f, ShakeSeconds = 0.9f };

        [Tooltip("Speed at which items scatter from hands and pockets (m/s).")]
        [SerializeField, Min(0f)] private float _scatterImpulse = 7f;

        [Header("Hunter strike knockaway")]
        [Tooltip("Teleport the victim to a random point around the train after the strike.")]
        [SerializeField] private bool _strikeTeleport = true;

        [Tooltip("TrainProximityConfig tier index whose band is the target (1 = Warning, 2 = Danger, 3 = Critical). " +
                 "The band spans from this tier's threshold to the next.")]
        [SerializeField, Min(1)] private int _teleportTier = 2;

        [Tooltip("Inset from both band edges (m) to avoid landing exactly on a tier threshold.")]
        [SerializeField, Min(0f)] private float _teleportBandInset = 5f;

        [Tooltip("Band width when the last tier is chosen (it has no upper threshold), m.")]
        [SerializeField, Min(1f)] private float _teleportLastTierWidth = 40f;

        [Tooltip("Allow the side parts of the band.")]
        [SerializeField] private bool _teleportSides = true;

        [Tooltip("Allow the front part of the band (ahead of the nose). Never behind.")]
        [SerializeField] private bool _teleportFront = true;

        [Tooltip("Delay after the strike before teleporting (sec, unscaled). The screen is already black by then.")]
        [SerializeField, Min(0f)] private float _teleportDelay = 0.1f;

        [Tooltip("Ground layers for the downward ray. Points without ground are rejected.")]
        [SerializeField] private LayerMask _teleportGroundMask = ~0;

        [SerializeField, Min(1)] private int _teleportAttempts = 24;

        // HP-like visibility: server writes, owner reads, not replicated to others.
        private readonly NetworkVariable<float> _value = new(
            Max, NetworkVariableReadPermission.Owner, NetworkVariableWritePermission.Server);

        // Body frost stage goes to EVERYONE (PlayerFrostTint), coarse enough not to leak the warmth value.
        private readonly NetworkVariable<byte> _frostStage = new(
            0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        /// <summary>Warmth 0..100 (100 = full). Valid on server and owner.</summary>
        public float Value => _value.Value;

        /// <summary>Warmth 0..1. Valid on server and owner.</summary>
        public float Normalized => _value.Value / Max;

        /// <summary>Lost warmth 0..100 (Max - Value).</summary>
        public float HeatLoss => Max - _value.Value;

        /// <summary>Frost stage 0..FrostStages, visible on all machines. FrostStages = no warmth left.</summary>
        public int FrostStage => _frostStage.Value;

        /// <summary>
        /// Server: cold disabled for everyone; warmth stays full (Hunter strikes still stun and scatter).
        /// Set by cheats (WarmthCheats.EternalWarmth). Static so it survives respawn, restart and new joiners.
        /// </summary>
        [NoAutoStaticsCleanup]
        public static bool Server_ColdDisabled { get; set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => Server_ColdDisabled = false;

        /// <summary>Frost stage for a warmth value: one stage per Max / FrostStages of lost warmth.</summary>
        public static int StageFor(float warmth) =>
            Mathf.Clamp(Mathf.FloorToInt((Max - warmth) / (Max / FrostStages)), 0, FrostStages);

        /// <summary>Owner: stunned by a Hunter strike.</summary>
        public bool IsStunned => Time.time < _stunUntil;

        /// <summary>Owner: freezing (warmth 0, HP draining). Drives the frosted heart.</summary>
        public bool IsFreezing => _value.Value <= 0f;

        /// <summary>Owner: walk speed multiplier of a Hunter stun. Read by PlayerController.</summary>
        public float SpeedMultiplier
        {
            get
            {
                if (!IsStunned) return 1f;
                float progress = Mathf.InverseLerp(_stunStartedAt, _stunUntil, Time.time);
                return Mathf.Lerp(_stunSpeedMultiplier, 1f, Mathf.Pow(progress, _stunRecoveryExponent));
            }
        }

        /// <summary>Server: currently warming (train/station). Used for debug and PlayerTrailRecorder.IsHome.</summary>
        public bool IsWarming { get; private set; }

        /// <summary>Server: heading-home discount is active. Debug only.</summary>
        public bool IsHeadingHome { get; private set; }

        /// <summary>Server: current warmth rate (units/sec), positive = warming. Debug only.</summary>
        public float CurrentRate { get; private set; }

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        private PlayerComponentsContainer _player;
        private PlayerHealth _health;
        private PlayerTrainProximity _proximity;
        private TrainProximityConfig _config;

        private TrainAuthority _train;
        private TrainPressureSystem _boiler;
        private StationDirector _stations;
        private IDisposable _trainSubscription;
        private IDisposable _stationSubscription;

        private float _serverValue = Max;
        private float _frostAnomalyUntil = -1f;
        private Vector3 _previousPosition;
        private Vector3 _smoothedVelocity;
        private bool _hasPreviousPosition;
        private Vector3[] _bodySamples;

        private float _stunUntil = -1f;
        private float _stunStartedAt = -1f;
        private float _nextFreezeTick = -1f;

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();

            _player = PlayerComponentsContainer.Of(this);
            _health = _player.Health;
            _proximity = _player.TrainProximity;
            _config = _player.WarmthDirector != null ? _player.WarmthDirector.Config : null;

            if (!IsServer) return;

            _serverValue = Max;
            _value.Value = Max;
            _frostStage.Value = 0;
            _health.OnRevived += HandleRevivedServer;

            _trainSubscription = _registry.Value.Slot<TrainAuthority>().Bind(t =>
            {
                _train = t;
                _boiler = null;
                return () => { _train = null; _boiler = null; };
            });
            _stationSubscription = _registry.Value.Slot<StationDirector>().Bind(s => { _stations = s; return () => _stations = null; });
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            if (!IsServer) return;

            _health.OnRevived -= HandleRevivedServer;
            _trainSubscription?.Dispose();
            _stationSubscription?.Dispose();
            _trainSubscription = null;
            _stationSubscription = null;
        }

        private void Update()
        {
            if (IsServer && IsSpawned) Server_Tick(Time.deltaTime);
            if (IsOwner && IsSpawned && !_frostHintShown) Owner_TickFrostHint(Time.deltaTime);
        }

        private const float FrostHintDelay = 2f;
        private const float FrostHintSeconds = 6f;
        private const string FrostHint = "AVOID ANOMALOUSLY COLD AREAS.";
        private static readonly Color FrostHintInk = new(0.5f, 0.64f, 0.78f);

        private bool _frostHintShown;
        private float _frostHintTimer;

        private readonly Lazy<IRuntimeRegistry> _runtimeRegistry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        // Owner-only, local geometry (the zone trigger runs on the server): once per life of this player object,
        // after 2 s straight inside a frost zone; stepping out resets the timer.
        private void Owner_TickFrostHint(float dt)
        {
            if (_health.IsDead || !IsInsideFrostZone(_player.Root.position))
            {
                _frostHintTimer = 0f;
                return;
            }
            _frostHintTimer += dt;
            if (_frostHintTimer < FrostHintDelay) return;
            if (!_runtimeRegistry.Value.TryGetFirst(out ContributorNotice notice)) return; // retry next frame
            notice.ShowAlarm(Loc.T(FrostHint), FrostHintInk, FrostHintSeconds);
            _frostHintShown = true;
        }

        private static bool IsInsideFrostZone(Vector3 position)
        {
            var zones = FrostAnomalyZone.All;
            for (int i = 0; i < zones.Count; i++)
                if (zones[i].ContainsPlanar(position)) return true;
            return false;
        }

        /// <summary>Server-only. Called by FrostAnomalyZone every physics step while the player is inside.</summary>
        public void Server_MarkInFrostAnomaly()
        {
            if (!IsServer) return;
            _frostAnomalyUntil = Time.time + 0.25f; // survives a few skipped physics steps and trigger disable on exit
        }

        /// <summary>Server-only. One-off warmth change (cheats, future sources). Positive warms, negative chills.</summary>
        public void Server_AddWarmth(float amount)
        {
            if (!IsServer || !IsSpawned || _health.IsDead) return;
            SetServerValue(_serverValue + amount);
        }

        /// <summary>
        /// Server-only. The Hunter caught the victim: warmth loss, stun, and everything held scatters away from
        /// the Hunter. Collecting it again is the punishment.
        /// </summary>
        public void Server_ApplyHunterStrike(Vector3 strikerPosition)
        {
            if (!IsServer || !IsSpawned || _health.IsDead) return;
            if (!Server_ColdDisabled) SetServerValue(_serverValue - _hunterStrikeHeatLoss);
            if (_health.IsDead) return;
            Vector3 target = default;
            bool teleport = _strikeTeleport && Server_TryPickStrikeTeleport(out target);
            StrikeStunRpc(strikerPosition, _stunSeconds, _scatterImpulse, teleport, target,
                RpcTarget.Single(OwnerClientId, RpcTargetUse.Temp));
        }

        /// <summary>
        /// Server-only. A blow that stuns without the Hunter's heat loss or teleport (an Owl strike survived thanks to a
        /// hat): black screen, slowed legs, everything held scatters away from the striker.
        /// </summary>
        public void Server_ApplyStun(Vector3 strikerPosition, float seconds, float scatterImpulse)
        {
            if (!IsServer || !IsSpawned || _health.IsDead) return;
            StrikeStunRpc(strikerPosition, seconds, scatterImpulse, false, Vector3.zero,
                RpcTarget.Single(OwnerClientId, RpcTargetUse.Temp));
        }

        private void Server_Tick(float dt)
        {
            if (_health.IsDead || dt <= 0f) return;

            if (Server_ColdDisabled)
            {
                IsWarming = false;
                IsHeadingHome = false;
                CurrentRate = 0f;
                if (_serverValue < Max) SetServerValue(Max);
                return;
            }

            Vector3 position = _player.Root.position;
            TrackVelocity(position, dt);

            if (_train == null) return; // menu, loading, restart: no world, no heat loss

            bool inStation = _stations != null && _stations.IsInsideStation(position);
            IsWarming = inStation || _train.IsInsideAnyBoardingZone(position);
            float legMultiplier = _stations != null ? _stations.CurrentLegRules.HeatLossMultiplier(_serverValue) : 1f;
            // Route difficulty: later legs are colder (losses only, never the warm-up).
            if (_stations != null && _stations.Difficulty != null) legMultiplier *= _stations.Difficulty.HeatLoss(_stations.StationIndex);

            float rate;
            if (IsWarming)
            {
                IsHeadingHome = false;
                rate = inStation ? _warmUpRate : BoilerHeatRate(legMultiplier);
            }
            else if (_health.IsShielded)
            {
                IsHeadingHome = false;
                rate = 0f;
            }
            else if (_player.AdrenalinBoost.IsBoosted)
            {
                // Adrenalin: no loss at all (distance, frost anomaly), fast warm-up instead.
                IsHeadingHome = false;
                rate = _adrenalinWarmUpRate;
            }
            else
            {
                float loss = DistanceHeatLoss(_proximity != null ? _proximity.DistanceMeters : 0f);
                if (Time.time < _frostAnomalyUntil) loss += _frostAnomalyHeatLoss;

                IsHeadingHome = IsMovingTowardTrain(position);
                if (IsHeadingHome) loss *= _headingDiscount;
                if (_player.HatWearer != null) loss *= _player.HatWearer.Perks.HeatLossMultiplier;
                loss *= AnomalyEffects.HeatLossMultiplier(_registry.Value, _player);
                rate = -loss * legMultiplier;
            }

            CurrentRate = rate;
            SetServerValue(_serverValue + rate * dt);
            Server_TickFreezeDamage();
        }

        private void Server_TickFreezeDamage()
        {
            if (_serverValue > 0f)
            {
                _nextFreezeTick = -1f;
                return;
            }
            if (_nextFreezeTick < 0f) _nextFreezeTick = Time.time + NextFreezeInterval();
            if (Time.time < _nextFreezeTick) return;
            _nextFreezeTick = Time.time + NextFreezeInterval();
            _health.Server_ApplyDamage(UnityEngine.Random.Range(_freezeTickDamage.x, _freezeTickDamage.y + 1), PlayerDeathCause.HeatLoss);
        }

        private float NextFreezeInterval() => UnityEngine.Random.Range(_freezeTickSeconds.x, _freezeTickSeconds.y);

        /// <summary>
        /// Aboard: the boiler is the heater. Full warm-up above the critical zone, fading toward 0, and a slow loss once the
        /// fire is dead, so a crew idling with an empty furnace feels the cabin go cold before anything else happens.
        /// </summary>
        private float BoilerHeatRate(float legMultiplier)
        {
            if (_boiler == null && !_train.TryGetComponent(out _boiler)) return _warmUpRate;
            float pressure = _boiler.CurrentPressure;
            if (pressure <= 0f)
            {
                float loss = _safeHeatLoss * _deadBoilerHeatLossShare * legMultiplier;
                if (_player.HatWearer != null) loss *= _player.HatWearer.Perks.HeatLossMultiplier;
                return -loss;
            }
            float critical = Mathf.Max(0.01f, _boiler.CriticalThreshold);
            return _warmUpRate * Mathf.Clamp01(pressure / critical);
        }

        private void SetServerValue(float next)
        {
            _serverValue = Mathf.Clamp(next, 0f, Max);

            // 0.1 quantum is enough for the screen and avoids sending tiny deltas every tick.
            bool atBound = _serverValue <= 0f || _serverValue >= Max;
            if (_value.Value != _serverValue && (atBound || Mathf.Abs(_value.Value - _serverValue) >= 0.1f))
                _value.Value = _serverValue;

            byte stage = (byte)StageFor(_serverValue);
            if (_frostStage.Value != stage) _frostStage.Value = stage;
        }

        /// <summary>Continuous by distance: flat in Safe, threshold to threshold beyond, ramping to the cap past the last.</summary>
        private float DistanceHeatLoss(float distance)
        {
            if (_config == null || _tierHeatLoss == null || _tierHeatLoss.Length == 0) return _safeHeatLoss;

            int tierCount = Mathf.Min(_config.Tiers.Count, _tierHeatLoss.Length); // tiers excluding 0 (Safe)
            if (tierCount == 0 || distance < _config.GetTierMinDistance(1)) return _safeHeatLoss;

            for (int i = 0; i < tierCount - 1; i++)
            {
                float from = _config.GetTierMinDistance(i + 1);
                float to = _config.GetTierMinDistance(i + 2);
                if (distance < to) return Mathf.Lerp(_tierHeatLoss[i], _tierHeatLoss[i + 1], Mathf.InverseLerp(from, to, distance));
            }

            float last = _config.GetTierMinDistance(tierCount);
            float beyond = Mathf.InverseLerp(last, last + _beyondLastTierMeters, distance);
            return Mathf.Lerp(_tierHeatLoss[tierCount - 1], Mathf.Max(_maxHeatLoss, _tierHeatLoss[tierCount - 1]), beyond);
        }

        private void TrackVelocity(Vector3 position, float dt)
        {
            if (!_hasPreviousPosition)
            {
                _hasPreviousPosition = true;
                _previousPosition = position;
                _smoothedVelocity = Vector3.zero;
                return;
            }

            Vector3 raw = WorldOrigin.IsJump(position - _previousPosition) ? Vector3.zero : (position - _previousPosition) / dt;
            _previousPosition = position;
            raw.y = 0f;
            if (raw.sqrMagnitude > 30f * 30f) raw = Vector3.zero; // teleport (cage, respawn), not running
            _smoothedVelocity = Vector3.Lerp(_smoothedVelocity, raw, 1f - Mathf.Exp(-4f * dt));
        }

        private bool IsMovingTowardTrain(Vector3 position)
        {
            if (_config == null) return false;
            _bodySamples ??= new Vector3[Mathf.Max(2, _config.TrainBodySampleCount)];

            int count = TrainDistanceSampler.SampleBody(
                _train, _config.TrainBodyLengthMeters, _config.OffsetAnchorAlongBody, _bodySamples);
            Vector3 toTrain = TrainDistanceSampler.Resolve(_bodySamples, count, position).ClosestPoint - position;
            toTrain.y = 0f;
            if (toTrain.sqrMagnitude < 0.01f) return false;

            return Vector3.Dot(_smoothedVelocity, toTrain.normalized) >= _headingMinSpeed;
        }

        private void HandleRevivedServer(PlayerHealth _)
        {
            _serverValue = Max;
            _value.Value = Max;
            _frostStage.Value = 0;
            _frostAnomalyUntil = -1f;
            _nextFreezeTick = -1f;
            _hasPreviousPosition = false;
        }

        [Rpc(SendTo.SpecifiedInParams, InvokePermission = RpcInvokePermission.Server)]
        private void StrikeStunRpc(Vector3 strikerPosition, float stunSeconds, float scatterImpulse,
                                     bool teleport, Vector3 teleportTarget, RpcParams rpcParams = default)
        {
            if (!IsStunned) _stunStartedAt = Time.time;
            _stunUntil = Mathf.Max(_stunUntil, Time.time + stunSeconds);
            _player.HeldItems.Owner_ScatterEverything(strikerPosition, scatterImpulse);
            if (!IsOwner) return;

            // Black screen first (held longer than the delay), then the jump, so the player never sees the world jerk.
            if (_player.StunFeedback != null) _player.StunFeedback.Play(_strikeStun.Timed(stunSeconds, _teleportDelay + 0.1f));
            else Debug.LogError($"[{nameof(PlayerWarmth)}] No PlayerStunFeedback on {name}: strike stun feedback skipped.", this);
            if (teleport) StartCoroutine(Owner_StrikeTeleportRoutine(teleportTarget));
        }

        /// <summary>
        /// The owner moves itself (owner-authoritative NetworkTransform), no server round trip.
        /// Teleport state is ReliableSequenced, so others see a jump rather than a flight across the map.
        /// </summary>
        private IEnumerator Owner_StrikeTeleportRoutine(Vector3 target)
        {
            if (_teleportDelay > 0f) yield return new WaitForSecondsRealtime(_teleportDelay);
            if (!IsSpawned || _health.IsDead || !ScreenStunFX.IsActive) yield break;

            if (_player.LadderClimb.IsClimbing) _player.LadderClimb.Owner_TearOffLadder();
            _player.TrainPassenger.Disembark();

            Transform root = _player.Root;
            CharacterController cc = _player.CharacterController;

            cc.enabled = false;
            root.position = target;
            cc.enabled = true;
            _player.PlayerController.ResetVelocities();
            Physics.SyncTransforms();

            if (root.TryGetComponent(out NetworkTransform nt) && nt.enabled && nt.CanCommitToTransform)
                nt.Teleport(target, root.rotation, root.localScale);
        }

        /// <summary>
        /// Random point in the _teleportTier band beside the train and/or ahead of the nose, NEVER behind
        /// (the train leaves you behind: a sentence, not a punishment). Uses the tier metric, so curves count.
        /// </summary>
        private bool Server_TryPickStrikeTeleport(out Vector3 target)
        {
            target = default;
            if (_train == null || _config == null || (!_teleportSides && !_teleportFront)) return false;

            _bodySamples ??= new Vector3[Mathf.Max(2, _config.TrainBodySampleCount)];
            int count = TrainDistanceSampler.SampleBody(
                _train, _config.TrainBodyLengthMeters, _config.OffsetAnchorAlongBody, _bodySamples);
            if (count < 2) return false;

            int tier = Mathf.Clamp(_teleportTier, 1, Mathf.Max(1, _config.MaxTierIndex));
            float bandMin = _config.GetTierMinDistance(tier);
            float bandMax = tier < _config.MaxTierIndex
                ? _config.GetTierMinDistance(tier + 1)
                : bandMin + _teleportLastTierWidth;
            float inset = Mathf.Min(_teleportBandInset, (bandMax - bandMin) * 0.25f);
            float min = bandMin + inset;
            float max = bandMax - inset;
            float ahead = _config.AheadAllowanceMultiplier;
            float behind = _config.BehindAllowanceMultiplier;

            Vector3 nose = _bodySamples[count - 1];
            Vector3 noseForward = Flat(_bodySamples[count - 1] - _bodySamples[count - 2]);

            for (int attempt = 0; attempt < _teleportAttempts; attempt++)
            {
                bool front = _teleportFront && (!_teleportSides || UnityEngine.Random.value < 0.5f);
                Vector3 candidate;

                if (front)
                {
                    // Ahead, effective distance is divided by the multiplier, so the band is physically farther.
                    float along = UnityEngine.Random.Range(0f, max * ahead);
                    float side = UnityEngine.Random.Range(-max, max);
                    candidate = nose + noseForward * along + Vector3.Cross(Vector3.up, noseForward) * side;
                }
                else
                {
                    int segment = UnityEngine.Random.Range(0, count - 1);
                    Vector3 a = _bodySamples[segment];
                    Vector3 b = _bodySamples[segment + 1];
                    float sign = UnityEngine.Random.value < 0.5f ? -1f : 1f;
                    candidate = Vector3.Lerp(a, b, UnityEngine.Random.value)
                                + Vector3.Cross(Vector3.up, Flat(b - a)) * (sign * UnityEngine.Random.Range(min, max));
                }

                TrainRelativePosition relative = TrainDistanceSampler.Resolve(_bodySamples, count, candidate);
                if (relative.BehindMeters > 0.01f) continue;

                float effective = TrainDistanceSampler.ToEffectiveDistance(relative, ahead, behind);
                if (effective < min || effective > max) continue;

                if (!Physics.Raycast(candidate + Vector3.up * 200f, Vector3.down, out RaycastHit hit, 400f,
                        _teleportGroundMask, QueryTriggerInteraction.Ignore)) continue;

                target = hit.point + Vector3.up * 0.05f;
                return true;
            }

            Debug.LogWarning($"[{nameof(PlayerWarmth)}] Strike teleport: no valid point in tier {tier} band after {_teleportAttempts} attempts.", this);
            return false;
        }

        private static Vector3 Flat(Vector3 v)
        {
            v.y = 0f;
            return v.sqrMagnitude < 0.0001f ? Vector3.forward : v.normalized;
        }
    }
}
