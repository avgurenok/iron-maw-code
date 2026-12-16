using Avgurenok.API;
using System;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>Owl brain state. Sent over the network as a byte: only append new values.</summary>
    public enum OwlState : byte
    {
        /// <summary>Flying in from afar, calling the count (one call per attack).</summary>
        Arrive,
        /// <summary>Grace, search, waiting for someone to step outside, or a pause between attacks.</summary>
        Circle,
        /// <summary>Flying to the lock spot of the chosen target.</summary>
        Approach,
        /// <summary>Hovering and staring at the target: high and close for a dive, low and far for a skim.</summary>
        Lock,
        /// <summary>Diving at the target, homing until the commit.</summary>
        Dive,
        /// <summary>Head-height approach, homing until the commit.</summary>
        Skim,
        /// <summary>Committed: the strike line is locked, impact at the plan time.</summary>
        Strike,
        /// <summary>On the ground after the impact. Vulnerable to the knife.</summary>
        Recover,
        /// <summary>Took a knife hit: flinches in place, still vulnerable.</summary>
        Flinch,
        /// <summary>Fake attack or a horn startle: everything flares open, then it climbs away.</summary>
        Feint,
        /// <summary>Climbing back after a strike.</summary>
        PullUp,
        /// <summary>Visit over: flying away to despawn.</summary>
        Leave,
        /// <summary>Killed by the knife; the corpse replaces it.</summary>
        Dead,
    }

    /// <summary>Attack kind. Sent over the network as a byte: only append new values.</summary>
    public enum OwlAttack : byte
    {
        /// <summary>From above: sidestep out of the line.</summary>
        Dive,
        /// <summary>At head height: crouch under it.</summary>
        Skim,
    }

    /// <summary>
    /// One committed strike. The server fixes it at the commit; every machine evaluates the owl's pose from it on the
    /// shared clock, and the victim's own machine decides the hit against its own position.
    /// Equality is by Id only, so every new strike must take a new Id.
    /// </summary>
    public struct OwlStrikePlan : INetworkSerializable, IEquatable<OwlStrikePlan>
    {
        public ushort Id;
        public OwlAttack Attack;
        /// <summary>Owl root at the commit.</summary>
        public Vector3 CommitRoot;
        /// <summary>Owl root at the impact.</summary>
        public Vector3 ImpactRoot;
        /// <summary>Owl root while recovering on the ground.</summary>
        public Vector3 LandRoot;
        /// <summary>Where the hands close at the impact.</summary>
        public Vector3 Aim;
        /// <summary>Planar unit direction of the strike.</summary>
        public Vector3 Direction;
        /// <summary>Ground height under the aim.</summary>
        public float Ground;
        public double CommitTime;
        public double ImpactTime;

        public bool IsValid => Id != 0;
        public float Window => (float)(ImpactTime - CommitTime);

        /// <summary>Start of the strike line: the grab point at the commit, ignoring the dive pitch.</summary>
        public Vector3 CommitGrab => CommitRoot + (Aim - ImpactRoot);

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref Id);
            serializer.SerializeValue(ref Attack);
            serializer.SerializeValue(ref CommitRoot);
            serializer.SerializeValue(ref ImpactRoot);
            serializer.SerializeValue(ref LandRoot);
            serializer.SerializeValue(ref Aim);
            serializer.SerializeValue(ref Direction);
            serializer.SerializeValue(ref Ground);
            serializer.SerializeValue(ref CommitTime);
            serializer.SerializeValue(ref ImpactTime);
        }

        public bool Equals(OwlStrikePlan other) => Id == other.Id;
        public override bool Equals(object obj) => obj is OwlStrikePlan other && Equals(other);
        public override int GetHashCode() => Id;
    }

    /// <summary>
    /// The owl: a lethal flying skill check that lives for one visit. OwlDirector spawns it when the crew has been
    /// outside long enough; it calls its count (one call per attack), gives a grace period to run for the train, then
    /// hunts exposed players until the attacks or the visit time run out. Design: Docs/Owl_Design.md.
    ///
    /// Rule: the dice set the task, the hands decide the outcome. Count, target, lock length, attack kind and feints
    /// are random; the strike itself is not. A dive is dodged by stepping out of the line, a skim by crouching, and
    /// cover between the commit point and the player stops both. A hit always kills.
    ///
    /// Network: the server simulates the brain and flight (NetworkTransform). At the commit it writes an
    /// <see cref="OwlStrikePlan"/>; clients render the strike from the plan on the shared clock instead of the
    /// interpolated transform, and each victim's machine judges the hit against its own position (with a ping
    /// allowance) and claims it. The server validates the claim and kills.
    ///
    /// Health: <see cref="_hitsToKill"/> HP for the whole visit, never healing. A knife stab costs 1 but lands only
    /// while the owl is near the ground (just before the impact until the pull-up). A harpoon hit costs 1 at any time:
    /// a hit that doesn't kill makes the launcher reel the harpoon back at once and startles an owl that was hunting;
    /// the killing hit re-sticks the harpoon into the corpse, which can then be reeled home and butchered (OwlCorpse).
    /// </summary>
    [RequireComponent(typeof(NetworkObject))]
    public partial class OwlMonster : NetworkBehaviour, IKnifeTarget, IHarpoonLethal, IRuntimable
    {
        [Header("References")]
        [SerializeField, RequiredValue] private OwlVisual _visual;
        [Tooltip("OwlCorpse prefab spawned on death.")]
        [SerializeField, RequiredValue] private NetworkObject _corpsePrefab;

        [Header("Visit")]
        [Tooltip("Odds of 1, 2, 3… attacks per visit. The count is called aloud on arrival.")]
        [SerializeField] private int[] _attackCountWeights = { 10, 25, 30, 20, 10, 5 };
        [SerializeField, Min(0f)] private float _firstCallDelay = 1.2f;
        [SerializeField, Min(0.2f)] private float _callInterval = 1.1f;
        [Tooltip("Warning-only head start after the last call before the first attack (s); the owl just circles and calls.")]
        [SerializeField] private Vector2 _graceSeconds = new(27f, 42f);
        /// <summary>Rolled head start range (OwlDirector scales it by leg tension).</summary>
        public Vector2 GraceSeconds => _graceSeconds;
        [Tooltip("Visit length after the grace (s); hiding aboard outlasts it.")]
        [SerializeField, Min(10f)] private float _visitSeconds = 120f;

        [Header("Flight")]
        [SerializeField, Min(1f)] private float _cruiseSpeed = 12f;
        [SerializeField, Min(1f)] private float _approachSpeed = 16f;
        [SerializeField, Min(1f)] private float _diveSpeed = 24f;
        [SerializeField, Min(1f)] private float _skimSpeed = 17f;
        [Tooltip("Speed while folding into a dive or dropping into a skim (s of DiveEnter/SkimEnter).")]
        [SerializeField, Min(0.5f)] private float _enterSpeed = 6f;
        [SerializeField, Min(1f)] private float _acceleration = 14f;
        [Tooltip("Body pitch limit outside dives (°).")]
        [SerializeField, Range(0f, 45f)] private float _maxGlidePitch = 12f;
        [SerializeField, Min(5f)] private float _circleRadius = 34f;
        [Tooltip("Circling altitude above the ground (m).")]
        [SerializeField, Min(5f)] private float _circleAltitude = 24f;
        [SerializeField, Min(20f)] private float _leaveAltitude = 70f;
        [SerializeField, Min(50f)] private float _leaveDistance = 260f;
        [Tooltip("Ground the owl measures altitude from.")]
        [SerializeField] private LayerMask _groundMask = 1;

        [Header("Attack")]
        [SerializeField] private Vector2 _lockSeconds = new(1f, 3f);
        [Tooltip("Dive lock: height above the target's ground (m).")]
        [SerializeField, Min(3f)] private float _diveHoverHeight = 18f;
        [Tooltip("Dive lock: planar distance from the target (m).")]
        [SerializeField, Min(2f)] private float _diveHoverDistance = 16f;
        [Tooltip("Skim lock: planar distance from the target (m).")]
        [SerializeField, Min(5f)] private float _skimHoverDistance = 32f;
        [Tooltip("Skim lock: root height above the ground (m).")]
        [SerializeField, Min(0f)] private float _skimHoverAltitude = 1.2f;
        [Tooltip("Root height above the ground in SkimLoop (hands at head height).")]
        [SerializeField, Min(0f)] private float _skimRootAltitude = 0.75f;
        [Tooltip("Root height above the ground at a skim impact.")]
        [SerializeField, Min(0f)] private float _skimImpactLift = 0.55f;
        [Tooltip("Hands at the contact frame of DiveStrike, in root space (measured by the setup builder).")]
        [SerializeField] private Vector3 _diveGrabOffset = new(0f, 1.66f, 1.37f);
        [Tooltip("Hands at the contact frame of SkimStrike, in root space (measured by the setup builder).")]
        [SerializeField] private Vector3 _skimGrabOffset = new(0f, 1.12f, 1.40f);
        [Tooltip("Length of DiveEnter/SkimEnter (s).")]
        [SerializeField, Min(0.1f)] private float _enterSeconds = 0.7f;
        [Tooltip("Commit-to-impact window at the start of a visit (s). Player inertia (accel 8, turn 12 m/s²) plus a " +
                 "~0.25 s reaction needs about this much to leave a 1.1 m line.")]
        [SerializeField, Min(0.2f)] private float _windowStart = 1f;
        [Tooltip("Window shrink per dodge within the visit (s).")]
        [SerializeField, Min(0f)] private float _windowStep = 0.05f;
        [Tooltip("Late attacks become near coin flips for a player in the open: the train is the answer.")]
        [SerializeField, Min(0.2f)] private float _windowMin = 0.8f;
        [Tooltip("Aim where the target will be at the impact: velocity × time × this. Running straight must not dodge.")]
        [SerializeField, Range(0f, 1.5f)] private float _leadFactor = 1f;
        [Tooltip("Longest lead (m).")]
        [SerializeField, Min(0f)] private float _maxLead = 8f;
        [Tooltip("Turn rate the lead follows (°/s): running in circles is predicted too.")]
        [SerializeField, Min(0f)] private float _maxPredictedTurn = 120f;
        [Tooltip("Smoothing of the target velocity estimate (s).")]
        [SerializeField, Min(0.01f)] private float _velocitySmoothing = 0.2f;
        [Tooltip("Longest homing before a forced commit (s).")]
        [SerializeField, Min(0.5f)] private float _maxHomingSeconds = 4f;
        [SerializeField, Range(0f, 1f)] private float _feintChance = 0.25f;
        [SerializeField, Range(0f, 1f)] private float _skimShare = 0.45f;
        [Tooltip("Pause between attacks at full anger (s).")]
        [SerializeField] private Vector2 _pauseBetweenAttacks = new(0.8f, 3f);
        [Tooltip("Pause between attacks when calm, right after the grace (s).")]
        [SerializeField] private Vector2 _calmPauseBetweenAttacks = new(6f, 10f);
        [Tooltip("Seconds of crew outside the train (after the grace) to reach full anger.")]
        [SerializeField, Min(1f)] private float _angerRampSeconds = 60f;
        [Tooltip("Anger lost per second while nobody is exposed (fraction of full).")]
        [SerializeField, Min(0f)] private float _angerDecayPerSecond = 0.02f;
        [Tooltip("While the whole crew is sheltered, the visit timer runs this many times faster (owl loses interest).")]
        [SerializeField, Min(1f)] private float _hiddenVisitBurn = 5f;
        [Tooltip("Lock duration multiplier at full anger.")]
        [SerializeField, Range(0.1f, 1f)] private float _angryLockScale = 0.5f;
        [Tooltip("Anger added by each dodged strike (fraction of full).")]
        [SerializeField, Range(0f, 1f)] private float _angerPerMiss = 0.15f;
        [Tooltip("Extra pause after a strike that hit someone (s): a breather.")]
        [SerializeField, Min(0f)] private float _pauseAfterHit = 4f;
        [SerializeField] private Vector2 _pauseAfterFeint = new(0.8f, 1.6f);
        [SerializeField] private Vector2 _pauseAfterStartle = new(2f, 3f);
        [SerializeField, Min(0.1f)] private float _recoverMissSeconds = 0.5f;
        [Tooltip("Lingering over a fresh kill: the teammates' revenge window (s).")]
        [SerializeField, Min(0.1f)] private float _recoverKillSeconds = 2.2f;
        [SerializeField, Min(0.1f)] private float _pullUpSeconds = 0.6f;
        [SerializeField, Min(0.1f)] private float _feintSeconds = 1.2f;
        [Tooltip("Vulnerable this long before the impact (s).")]
        [SerializeField, Min(0f)] private float _vulnerableLead = 0.3f;
        [Tooltip("What stops a strike between the commit point and the player.")]
        [SerializeField] private LayerMask _coverMask = 1;

        [Header("Hit volumes (judged on the victim's machine)")]
        [SerializeField, Min(0.1f)] private float _diveHitRadius = 1.1f;
        [SerializeField, Min(0.1f)] private float _skimHitHalfWidth = 2f;
        [Tooltip("A skim misses a player whose head is below ground + this (crouched height is 1.0).")]
        [SerializeField, Min(0.1f)] private float _skimCrouchClearance = 1.25f;
        [Tooltip("The victim's machine judges no earlier than this fraction of the window after receiving the plan.")]
        [SerializeField, Range(0f, 1f)] private float _pingAllowance = 0.8f;
        [Tooltip("Server: a hit claim is refused if the player is farther than this from the aim (m).")]
        [SerializeField, Min(1f)] private float _claimSlack = 6f;

        [Header("Targeting")]
        [SerializeField, Min(20f)] private float _huntRadius = 220f;
        [SerializeField, Min(0f)] private float _farFromTrain = 60f;
        [SerializeField, Min(1f)] private float _farWeight = 1.6f;
        [SerializeField, Min(1f)] private float _bigItemWeight = 1.6f;
        [SerializeField, Min(1f)] private float _lightWeight = 1.3f;
        [SerializeField, Min(0f)] private float _aloneRadius = 15f;
        [SerializeField, Min(1f)] private float _aloneWeight = 1.3f;
        [SerializeField, Range(0.05f, 1f)] private float _repeatTargetWeight = 0.6f;

        [Header("Kill")]
        [SerializeField, Min(0f)] private float _corpseSpeed = 9f;
        [SerializeField, Min(0f)] private float _corpseLift = 3f;
        [SerializeField, Min(0f)] private float _scatterImpulse = 10f;
        [Tooltip("Strike damage, rolled uniformly (HP of 100). Kills only when it reaches the victim's HP.")]
        [SerializeField] private Vector2Int _strikeDamage = new(25, 75);
        [Tooltip("HP within this of max never dies to a strike (unhurt or one knife cut of 26); keeps 1 HP.")]
        [SerializeField, Min(0)] private int _sparedHealthMargin = 30;
        [Tooltip("Heavy stun after surviving a strike, s.")]
        [SerializeField, Min(0f)] private float _survivedStunSeconds = 12f;

        [Header("Health")]
        [Tooltip("HP for the whole visit, arrival to leaving; never heals. A knife stab (only while it is down) or a " +
                 "harpoon hit (any time, server-checked) costs 1.")]
        [SerializeField, Min(1)] private int _hitsToKill = 3;
        [Tooltip("Server: a harpoon hit is refused if it lands farther than this from the owl's body collider (m).")]
        [SerializeField, Min(0f)] private float _harpoonHitSlack = 1.5f;
        [SerializeField, Min(0.1f)] private float _flinchSeconds = 0.46f;
        [Tooltip("A flinch keeps the owl down at least this long after it (s): room for the next stab.")]
        [SerializeField, Min(0f)] private float _flinchExtend = 0.6f;
        [SerializeField] private Vector2Int _woundPools = new(4, 7);
        [SerializeField] private Vector2 _woundPoolRadius = new(0.3f, 2.2f);
        [SerializeField, Min(0.1f)] private float _woundPoolScale = 1.6f;
        [SerializeField, Min(1)] private int _woundSplatterBursts = 3;
        [SerializeField, Min(0.1f)] private float _woundSplatterAmount = 3f;

        // Sounds: AudioTuning -> Owl.

        private readonly NetworkVariable<OwlState> _state = new(
            OwlState.Arrive, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<double> _stateSince = new(
            0d, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<OwlAttack> _attack = new(
            OwlAttack.Dive, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<ulong> _targetId = new(
            NoTarget, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<byte> _attacksLeft = new(
            0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<byte> _wounds = new(
            0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<OwlStrikePlan> _plan = new(
            default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        public const ulong NoTarget = ulong.MaxValue;

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private readonly Lazy<IAudioWriteService> _audio = new(() => ServiceLocator.Resolve<IAudioWriteService>());

        // All machines: hit judgment and the target's lock tick.
        private OwlStrikePlan _pendingJudgment;
        private double _judgeAt = double.MaxValue;
        private float _nextLockTickAt;

        /// <summary>Server-only. Fires once when the owl despawns, for the director's cooldown.</summary>
        public event Action<OwlMonster> Server_OnVisitEnded;

        /// <summary>Server-only. A validated hit, fired before the kill (also under god mode, which blocks the kill).</summary>
        public event Action<PlayerComponentsContainer, OwlStrikePlan> Server_OnPlayerStruck;

        public OwlState State => _state.Value;
        public OwlAttack Attack => _attack.Value;
        public OwlStrikePlan Plan => _plan.Value;
        public ulong TargetId => _targetId.Value;
        public int AttacksLeft => _attacksLeft.Value;
        public int Wounds => _wounds.Value;
        public int HitsToKill => _hitsToKill;
        public float EnterSeconds => _enterSeconds;

        /// <summary>Shared clock time the current state began (GameClock.ServerNow).</summary>
        public double StateSince => _stateSince.Value;

        public double Now => GameClock.ServerNow(NetworkManager);
        public float StateAge => (float)(Now - _stateSince.Value);

        /// <summary>Vulnerable to the knife: near the ground, from just before the impact until the pull-up.</summary>
        public bool IsVulnerable
        {
            get
            {
                if (!IsSpawned) return false;
                OwlState s = _state.Value;
                if (s is OwlState.Recover or OwlState.Flinch) return true;
                return s == OwlState.Strike && _plan.Value.IsValid && Now >= _plan.Value.ImpactTime - _vulnerableLead;
            }
        }

        /// <summary>The player this owl is after, on any machine; null if none.</summary>
        public PlayerComponentsContainer ResolveTarget()
        {
            ulong id = _targetId.Value;
            if (id == NoTarget || NetworkManager == null) return null;
            return NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(id, out NetworkObject obj)
                ? obj.GetComponent<PlayerComponentsContainer>()
                : null;
        }

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            _registry.Value.Register(this);
            _spawnedAt = Time.time;
            _plan.OnValueChanged += HandlePlanChanged;
            _state.OnValueChanged += HandleStateChanged;
            if (IsServer) Server_OnSpawned();
        }

        public override void OnNetworkDespawn()
        {
            _plan.OnValueChanged -= HandlePlanChanged;
            _state.OnValueChanged -= HandleStateChanged;
            if (IsServer) Server_OnDespawned();
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry)) registry.Unregister(this);
            Server_OnVisitEnded?.Invoke(this);
            Server_OnVisitEnded = null;
            base.OnNetworkDespawn();
        }

        private void Update()
        {
            if (!IsSpawned) return;
            if (IsServer) Server_Tick(Time.deltaTime);
            TickJudgment();
            TickLockAudio();
            ReportLocalThreat();
        }

        /// <summary>
        /// Owl root pose for a strike plan at shared time <paramref name="now"/>: a straight line from the commit to the
        /// impact (the dive pitch eases out by the impact), then settling onto the landing spot.
        /// </summary>
        public static void PlanPose(in OwlStrikePlan plan, double now, out Vector3 position, out Quaternion rotation)
        {
            Vector3 path = plan.ImpactRoot - plan.CommitRoot;
            Quaternion yaw = Quaternion.LookRotation(plan.Direction.sqrMagnitude > 0.0001f ? plan.Direction : Vector3.forward, Vector3.up);
            float window = Mathf.Max(0.01f, plan.Window);
            float t = (float)((now - plan.CommitTime) / window);

            if (t < 1f)
            {
                float f = Mathf.Clamp01(t);
                position = plan.CommitRoot + path * f;
                float slope = path.sqrMagnitude > 0.0001f ? -Mathf.Asin(Mathf.Clamp(path.normalized.y, -1f, 1f)) * Mathf.Rad2Deg : 0f;
                rotation = yaw * Quaternion.Euler(slope * (1f - f) * (1f - f), 0f, 0f);
                return;
            }

            float settle = Mathf.Clamp01((float)(now - plan.ImpactTime) / 0.15f);
            position = Vector3.Lerp(plan.ImpactRoot, plan.LandRoot, settle);
            rotation = yaw;
        }

        private static bool IsSheltered(IRuntimeRegistry registry, Vector3 position)
        {
            if (registry.TryGetFirst(out TrainAuthority train) && train.IsInsideAnyBoardingZone(position)) return true;
            return registry.TryGetFirst(out StationDirector stations) && stations.IsInsideStation(position);
        }

        private static bool IsAlivePlayer(PlayerComponentsContainer player) =>
            player != null && player.IsSpawned && player.Health != null && !player.Health.IsDead;

        private PlayerComponentsContainer LocalPlayer()
        {
            foreach (PlayerComponentsContainer player in _registry.Value.GetAll<PlayerComponentsContainer>())
                if (player != null && player.IsSpawned && player.IsOwner) return player;
            return null;
        }

        // --- Presentation (all machines) ---

        private void HandleStateChanged(OwlState previous, OwlState current)
        {
            Vector3 at = _visual != null ? _visual.BodyCenter : transform.position;
            switch (current)
            {
                case OwlState.Feint: PlaySfx(AudioTuningSO.Instance.Owl.feint, at); break;
                case OwlState.Recover when previous == OwlState.Strike: PlaySfx(AudioTuningSO.Instance.Owl.miss, at); break;
                case OwlState.Leave: PlaySfx(AudioTuningSO.Instance.Owl.leave, at); break;
            }
        }

        private void HandlePlanChanged(OwlStrikePlan previous, OwlStrikePlan plan)
        {
            if (!plan.IsValid) return;
            // Normally already sounded by CommitCueRpc at the dive start; this is the fallback (cheats, late join).
            if (Time.time - _cueAt > CueFallbackSeconds)
                PlaySfx(AttackCue(plan.Attack), plan.CommitGrab);
            ScheduleJudgment(plan);
        }

        private const float CueFallbackSeconds = 3f;
        private float _cueAt = -999f;

        /// <summary>The attack cue at the start of a real dive/skim, early enough to react (the commit comes later).</summary>
        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void CommitCueRpc()
        {
            _cueAt = Time.time;
            PlaySfx(AttackCue(_attack.Value),
                _visual != null ? _visual.BodyCenter : transform.position);
        }

        /// <summary>Feeds the local HUD arc and heartbeat while this owl is diving at the local player.</summary>
        private float _spawnedAt;
        private const int OwlArcPriority = 1; // a diving owl beats a hunter for the HUD arc

        private void ReportLocalThreat()
        {
            if (_state.Value is not (OwlState.Dive or OwlState.Skim or OwlState.Strike)) return;
            PlayerComponentsContainer target = ResolveTarget();
            if (target == null || !target.IsOwner) return;
            Vector3 body = _visual != null ? _visual.BodyCenter : transform.position;
            if (DevBuild.IsEnabled && !OwlThreat.IsActive)
                Debug.Log($"[{nameof(OwlMonster)}] THREAT-DIAG start: owl NOID={NetworkObjectId} state={_state.Value} attack={_attack.Value} " +
                          $"target={_targetId.Value} spawned {Time.time - _spawnedAt:F1}s ago owl={body} listener={target.transform.position}", this);
            OwlThreat.Report(body);
            ThreatArc.Report(body, OwlArcPriority, Mathf.Lerp(0.7f, 1f, OwlThreat.Intensity));
        }

        /// <summary>Called by the visual on each downstroke of the Flap clip.</summary>
        public void PlayFlap(Vector3 at) => PlaySfx(AudioTuningSO.Instance.Owl.flap, at);

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void CallRpc(byte index, byte count)
        {
            PlaySfx(AudioTuningSO.Instance.Owl.call, _visual != null ? _visual.BodyCenter : transform.position);
        }

        private void TickLockAudio()
        {
            if (_state.Value != OwlState.Lock || !AudioTuningSO.Instance.Owl.lockTick.IsSet || Time.time < _nextLockTickAt) return;
            PlayerComponentsContainer target = ResolveTarget();
            if (target == null || !target.IsOwner) return;
            _nextLockTickAt = Time.time + AudioTuningSO.Instance.Owl.lockTickInterval;
            PlaySfx(AudioTuningSO.Instance.Owl.lockTick, target.Root.position + Vector3.up * 1.6f);
        }

        private static SfxCue AttackCue(OwlAttack attack) =>
            attack == OwlAttack.Dive ? AudioTuningSO.Instance.Owl.diveCommit : AudioTuningSO.Instance.Owl.skimCommit;

        private void PlaySfx(in SfxCue cue, Vector3 at)
        {
            if (!cue.IsSet) return;
            _audio.Value.PlaySFX(cue.sfx, at, cue.tune.volume, cue.tune.Rolloff());
        }
    }
}
