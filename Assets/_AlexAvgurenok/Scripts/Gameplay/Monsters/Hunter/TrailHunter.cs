using Avgurenok.API;
using Cysharp.Threading.Tasks;
using System;
using Unity.Netcode;
using UnityEngine;
using Random = UnityEngine.Random;

namespace Avgurenok.Gameplay
{
    public enum HuntEndReason { CaughtTarget, TargetReachedTrain, TargetLost, TimedOut, TargetAdrenalized }

    /// <summary>
    /// The thing that comes down your own trail. The server drives a TrailWalker along the target's
    /// recorded path and replicates position via NetworkTransform (no physics, no NavMesh).
    /// On contact it strikes the target with cold (PlayerWarmth.Server_ApplyHunterStrike) and dissolves.
    /// Registered on every peer so client-local FX (HunterFXAudioService) can find it.
    /// </summary>
    [RequireComponent(typeof(NetworkObject))]
    [RequireComponent(typeof(TrailHunterVoice))]
    [RequireComponent(typeof(TrailHunterFootsteps))]
    public class TrailHunter : NetworkBehaviour, IRuntimable
    {
        [Header("Movement")]
        [Tooltip("Speed along the trail. Faster than player walking but SLOWER than sprint: sprinting home must work.")]
        [SerializeField] private float _followSpeed = 1.5f;
        [Tooltip("Speed of the final straight-line lunge.")]
        [SerializeField] private float _lungeSpeed = 8.5f;
        [SerializeField] private float _lungeEnterDistance = 10f;
        [Tooltip("Local HUD threat arc shows on the hunted client only while the hunter is this close (m).")]
        [SerializeField, Min(1f)] private float _threatArcDistance = 20.4f;
        [Tooltip("Heartbeat + vignette start on the hunted client at this range (m); intensity grows toward contact.")]
        [SerializeField, Min(1f)] private float _heartbeatDistance = 35f;
        [Tooltip("The lunge is inevitable: it reaches the victim within this many seconds regardless of their speed.")]
        [SerializeField, Min(0.3f)] private float _maxLungeSeconds = 2.5f;
        [SerializeField] private float _catchDistance = 0.9f;
        [Tooltip("Never comes closer than this. Keep below catch distance, or the monster clips into the player's camera.")]
        [SerializeField] private float _stopDistance = 0.55f;
        [Tooltip("How far above/below itself it can reach. A player on a rock or mid-jump must still be caught.")]
        [SerializeField, Min(0.5f)] private float _verticalReach = 2.5f;
        [SerializeField] private float _groundOffset = 0.05f;
        [SerializeField, RequiredValue] private LayerMask _groundMask;
        [Tooltip("What blocks the lunge. Empty = lunge through any geometry.")]
        [SerializeField] private LayerMask _lungeBlockingMask;
        [SerializeField] private float _turnDegreesPerSecond = 540f;

        [Header("Long Hunt Ramp")]
        [Tooltip("Seconds the hunt runs before speed starts ramping.")]
        [SerializeField, Min(0f)] private float _rampDelaySeconds = 20f;
        [Tooltip("Every N seconds the trail speed grows by one step (arithmetic progression).")]
        [SerializeField, Min(0.5f)] private float _rampIntervalSeconds = 6f;
        [Tooltip("Speed added per step (m/s). 1.5 + 0.3x17 ~ 6.6 (sprint) by ~2 minutes: it catches up eventually.")]
        [SerializeField, Min(0f)] private float _rampStepSpeed = 0.3f;
        [Tooltip("The lunge is always this many times faster than the ramped walk.")]
        [SerializeField, Min(1f)] private float _lungeOverFollow = 1.3f;

        [Header("Erratic Pace (same average speed)")]
        [Tooltip("Steady walk between antics, seconds.")]
        [SerializeField] private Vector2 _steadySeconds = new(2.5f, 6f);
        [Tooltip("Freeze, seconds. Followed by a surge that makes up the lost distance.")]
        [SerializeField] private Vector2 _pauseSeconds = new(0.5f, 1.6f);
        [Tooltip("Unprovoked surge, seconds. Followed by a sluggish walk that gives back the gained distance.")]
        [SerializeField] private Vector2 _surgeSeconds = new(0.6f, 1.4f);
        [SerializeField, Min(1.1f)] private float _surgeMultiplier = 2f;
        [SerializeField, Range(0.1f, 0.9f)] private float _lagMultiplier = 0.5f;
        [SerializeField, Range(0f, 1f)] private float _pauseChance = 0.5f;

        [Header("Lifetime")]
        [Tooltip("Emergency fuse. Must be noticeably SHORTER than the trail's HuntableLifetime.")]
        [SerializeField] private float _maxHuntSeconds = 180f;
        [SerializeField] private float _dissolveSeconds = 1.5f;

        [Header("Diagnostics")]
        [SerializeField] private bool _logClaimFailures;

        /// <summary>Server-side. TrailHuntDirector listens to release its slot.</summary>
        public event Action<TrailHunter, HuntEndReason> OnHuntEnded;

        /// <summary>Fires on every client when the hunter starts dissolving; hook VFX here.</summary>
        public event Action OnDissolveStarted;

        // Replicated so client-local audio can react to the lunge without an extra RPC per frame.
        private readonly NetworkVariable<bool> _isLungingNet = new(
            false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<ulong> _targetClientIdNet = new(
            ulong.MaxValue, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        /// <summary>Victim's client id, on every peer. Its camera snaps to the hunter during the lunge.</summary>
        public ulong TargetClientId => _targetClientIdNet.Value;

        /// <summary>Readable on every peer. HunterFXAudioService drops the hum out on it.</summary>
        public bool IsLunging => _isLungingNet.Value;

        /// <summary>Server-only. Planar distance to the hunted player, -1 when no hunt is running.</summary>
        public float Server_DistanceToTarget { get; private set; } = -1f;

        // Server: set before Spawn, copied into the NetworkVariable in OnNetworkSpawn (writing it earlier warns).
        private ulong _pendingTargetClientId = ulong.MaxValue;

        private TrailWalker _walker;
        private PlayerTrailRecorder _targetRecorder;
        private bool _caughtCuePlayed;
        private PlayerWarmth _targetWarmth;
        private NetworkObject _targetNetworkObject;
        private TrailHunterFootsteps _footsteps;
        private TrailHunterVoice _voice;
        private float _huntElapsed;
        private bool _isEnding;
        private bool _hasNotifiedEnd;
        private Vector3 _previousPosition;

        private enum Pace { Steady, Pause, Surge, Lag }
        private Pace _pace;
        private float _paceTimeLeft;
        private float _paceMultiplier = 1f;

        private readonly Lazy<IRuntimeRegistry> _registry =
            new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        private void Awake()
        {
            _footsteps = GetComponent<TrailHunterFootsteps>();
            _voice = GetComponent<TrailHunterVoice>();
        }

        /// <summary>
        /// The freeze burst uses the scene-wide FreezeBurstDirector pool; per-carrier pools
        /// created over a thousand AudioSources across all frost zones.
        /// </summary>
        private void Server_PlayFreezeBurst(ulong victimNetworkObjectId)
        {
            if (!FreezeBurstDirector.TryResolve(_registry.Value, out FreezeBurstDirector burst)) return;
            burst.Server_PlayBurst(victimNetworkObjectId);
        }

        /// <summary>
        /// Server-only. Called by TrailHuntDirector BEFORE NetworkObject.Spawn(): NGO recommends
        /// applying the transform at spawn time, otherwise clients interpolate in from the prefab
        /// position. Returns false if the hunt can't start; the caller must destroy the instance.
        /// </summary>
        /// <summary>Server-only, before Spawn: the long-hunt ramp step for this hunt (route difficulty).</summary>
        public void Server_SetRampStepSpeed(float stepSpeed) => _rampStepSpeed = Mathf.Max(0f, stepSpeed);
        public float RampStepSpeed => _rampStepSpeed;

        public bool Server_PrepareHunt(PlayerTrailRecorder targetRecorder, float spawnBehindMeters, float minSpawnClearance)
        {
            if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsServer) return false;
            if (targetRecorder == null || targetRecorder.Trail == null) return false;

            _targetNetworkObject = targetRecorder.GetComponent<NetworkObject>();
            if (_targetNetworkObject == null) return false;

            _targetRecorder = targetRecorder;
            _pendingTargetClientId = _targetNetworkObject.OwnerClientId;
            _targetWarmth = targetRecorder.Player != null ? targetRecorder.Player.Warmth : null;
            if (_targetWarmth == null) return false;
            _walker = new TrailWalker(targetRecorder.Trail, BuildWalkerSettings());
            // Never inside lunge range: the strike would be instant and unescapable.
            float clearance = Mathf.Max(minSpawnClearance, _lungeEnterDistance + 5f);
            if (!_walker.PlaceBehindHead(spawnBehindMeters, targetRecorder.transform.position, clearance))
            {
                if (_logClaimFailures)
                    Debug.Log($"[{nameof(TrailHunter)}] No trail point >= {clearance:F0} m from the target; hunt skipped.", this);
                _walker = null;
                return false;
            }
            EnterPace(Pace.Steady, Random.Range(_steadySeconds.x, _steadySeconds.y));

            transform.SetPositionAndRotation(_walker.CurrentPosition, FacingTarget(_walker.CurrentPosition));
            _previousPosition = transform.position;
            Server_DistanceToTarget = Vector3.Distance(transform.position, targetRecorder.transform.position);
            return true;
        }

        private TrailWalker.Settings BuildWalkerSettings() => new()
        {
            FollowSpeed = _followSpeed,
            LungeSpeed = _lungeSpeed,
            LungeEnterDistance = _lungeEnterDistance,
            MaxLungeSeconds = _maxLungeSeconds,
            CatchDistance = _catchDistance,
            StopDistance = _stopDistance,
            VerticalReach = _verticalReach,
            GroundOffset = _groundOffset,
            GroundMask = _groundMask,
            LungeBlockingMask = _lungeBlockingMask,
        };

        private Quaternion FacingTarget(Vector3 from)
        {
            Vector3 delta = _targetRecorder.transform.position - from;
            Vector3 flat = new(delta.x, 0f, delta.z);
            return flat.sqrMagnitude > 0.0001f ? Quaternion.LookRotation(flat) : Quaternion.identity;
        }

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            _registry.Value.Register(this);
            if (IsServer) _targetClientIdNet.Value = _pendingTargetClientId;

            // The hunter roams far from players and raycasts the ground under itself (TrailWalker.GroundProbe).
            // Without a focus source, items and frost zones near the hunter would stay dormant.
            if (GetComponent<ProximityFocusSource>() == null)
                gameObject.AddComponent<ProximityFocusSource>();

            if (DevBuild.IsEnabled)
                Debug.Log($"[{nameof(TrailHunter)}] Spawn: IsServer={IsServer} IsClient={IsClient} " +
                          $"NOID={NetworkObjectId} pos={transform.position}");

            if (IsServer) _voice?.Server_PlaySpawnCue();
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            _registry.Value.Unregister(this);
            NotifyEnded(HuntEndReason.TargetLost);
        }

        // Any despawn path that bypasses Server_EndHunt (scene unload, session end) would
        // otherwise leak the director's concurrency slot forever.
        public override void OnDestroy()
        {
            base.OnDestroy();
            if (_registry.IsValueCreated) _registry.Value.Unregister(this);
            NotifyEnded(HuntEndReason.TargetLost);
        }

        private void Update()
        {
            if (!IsSpawned) return;
            ReportLocalThreat();
            if (!IsServer || _walker == null || _isEnding) return;
            Server_TickHunt(Time.deltaTime);
        }

        /// <summary>Every peer: feeds the HUD arc when THIS machine's player is the prey and the hunter is near.</summary>
        private void ReportLocalThreat()
        {
            NetworkManager manager = NetworkManager;
            if (manager == null || TargetClientId != manager.LocalClientId) return;
            NetworkObject player = manager.LocalClient?.PlayerObject;
            if (player == null) return;
            Vector3 body = transform.position + Vector3.up;
            float sqr = (body - player.transform.position).sqrMagnitude;
            if (DevBuild.IsEnabled && !HunterThreat.IsActive && sqr <= _heartbeatDistance * _heartbeatDistance)
                Debug.Log($"[{nameof(TrailHunter)}] THREAT-DIAG start: hunter NOID={NetworkObjectId} target={TargetClientId} hunter={body} listener={player.transform.position}", this);
            if (sqr <= _heartbeatDistance * _heartbeatDistance) HunterThreat.Report(body, _heartbeatDistance);
            if (sqr <= _threatArcDistance * _threatArcDistance) ThreatArc.Report(body, 0, 0.85f);
        }

        private void Server_TickHunt(float deltaTime)
        {
            _huntElapsed += deltaTime;

            if (!TryValidateTarget(out HuntEndReason abortReason))
            {
                Server_EndHunt(abortReason);
                return;
            }

            UpdateSpeed(deltaTime);
            _walker.Tick(deltaTime, _targetRecorder.transform.position);
            ApplyMovement(deltaTime);

            Server_DistanceToTarget = Vector3.Distance(transform.position, _targetRecorder.transform.position);
            if (_isLungingNet.Value != _walker.IsLunging) _isLungingNet.Value = _walker.IsLunging;

            // The lunge is inevitable, so the "caught" sting plays at its start, not at the blow.
            if (_walker.IsLunging && !_caughtCuePlayed)
            {
                _caughtCuePlayed = true;
                _voice?.Server_PlayCaught(_targetNetworkObject.OwnerClientId);
            }

            if (_walker.HasCaughtPlayer) Server_StrikeTarget();
        }

        /// <summary>
        /// Speed = erratic pace x ramp. Paces come in equal-area "antic, then payback" pairs:
        /// freeze for t, then surge x2 for t; surge xk for t, then lag xm for t*(k-1)/(1-m).
        /// The average trail speed stays at base; only the rhythm changes. Pace is ignored during the lunge.
        /// </summary>
        private void UpdateSpeed(float deltaTime)
        {
            int rampSteps = Mathf.FloorToInt(Mathf.Max(0f, _huntElapsed - _rampDelaySeconds) / _rampIntervalSeconds);
            float rampedFollow = _followSpeed + rampSteps * _rampStepSpeed;

            if (_walker.IsLunging) EnterPace(Pace.Steady, Random.Range(_steadySeconds.x, _steadySeconds.y));
            else TickPace(deltaTime);

            _walker.FollowSpeedMultiplier = rampedFollow / _followSpeed * _paceMultiplier;
            _walker.LungeSpeedMultiplier = Mathf.Max(_lungeSpeed, rampedFollow * _lungeOverFollow) / _lungeSpeed;
        }

        private void TickPace(float deltaTime)
        {
            _paceTimeLeft -= deltaTime;
            if (_paceTimeLeft > 0f) return;

            switch (_pace)
            {
                case Pace.Steady:
                    if (Random.value < _pauseChance) EnterPace(Pace.Pause, Random.Range(_pauseSeconds.x, _pauseSeconds.y));
                    else EnterPace(Pace.Surge, Random.Range(_surgeSeconds.x, _surgeSeconds.y));
                    break;
                case Pace.Pause:
                    // Lost t*1, repaid by a xk surge over t/(k-1).
                    EnterPace(Pace.Surge, _lastPaceDuration / (_surgeMultiplier - 1f), repay: true);
                    break;
                case Pace.Surge when !_surgeRepays:
                    EnterPace(Pace.Lag, _lastPaceDuration * (_surgeMultiplier - 1f) / (1f - _lagMultiplier));
                    break;
                default:
                    EnterPace(Pace.Steady, Random.Range(_steadySeconds.x, _steadySeconds.y));
                    break;
            }
        }

        private float _lastPaceDuration;
        private bool _surgeRepays;

        private void EnterPace(Pace pace, float seconds, bool repay = false)
        {
            _pace = pace;
            _paceTimeLeft = _lastPaceDuration = seconds;
            _surgeRepays = repay;
            _paceMultiplier = pace switch
            {
                Pace.Pause => 0f,
                Pace.Surge => _surgeMultiplier,
                Pace.Lag => _lagMultiplier,
                _ => 1f,
            };
        }

        private bool TryValidateTarget(out HuntEndReason reason)
        {
            reason = HuntEndReason.TargetLost;

            if (_targetRecorder == null || _targetNetworkObject == null || !_targetNetworkObject.IsSpawned) return false;
            if (!_targetRecorder.IsAlive) return false;

            // Adrenalin cancels the hunt outright, even mid-lunge.
            // Shield (Persecutor sighting grace) cancels it the same way.
            if (_targetRecorder.Player != null && (_targetRecorder.Player.AdrenalinBoost.IsBoosted
                || (_targetRecorder.Player.Health != null && _targetRecorder.Player.Health.IsShielded)))
            {
                reason = HuntEndReason.TargetAdrenalized;
                return false;
            }

            // Once the lunge starts, neither the train nor the timer saves the target.
            if (_walker.IsLunging) return true;

            if (_huntElapsed >= _maxHuntSeconds) { reason = HuntEndReason.TimedOut; return false; }

            // Reaching the train (or a station) is THE counterplay: the trail is gone, so is the hunter.
            if (_targetRecorder.IsHome)
            {
                reason = HuntEndReason.TargetReachedTrain;
                return false;
            }

            return _walker.HasPath;
        }

        private void ApplyMovement(float deltaTime)
        {
            Vector3 next = _walker.CurrentPosition;
            Vector3 delta = next - _previousPosition;

            transform.position = next;

            if (delta.sqrMagnitude > 0.000001f)
            {
                Vector3 flat = new(delta.x, 0f, delta.z);
                if (flat.sqrMagnitude > 0.000001f)
                    transform.rotation = Quaternion.RotateTowards(transform.rotation,
                        Quaternion.LookRotation(flat), _turnDegreesPerSecond * deltaTime);

                _footsteps?.Server_NotifyMoved(delta.magnitude, transform.forward);
            }

            _previousPosition = next;
        }

        /// <summary>
        /// One strike and the hunter crumbles. It does not kill: the strike costs time (stun, scattered items)
        /// and warmth, and the cold kills if the player doesn't reach the train. Repeat hunts are gated
        /// by the director's cooldown, not by a flag on the target.
        /// </summary>
        private void Server_StrikeTarget()
        {
            Server_PlayFreezeBurst(_targetNetworkObject.NetworkObjectId);
            if (!_caughtCuePlayed) { _caughtCuePlayed = true; _voice?.Server_PlayCaught(_targetNetworkObject.OwnerClientId); }
            _targetWarmth.Server_ApplyHunterStrike(transform.position);

            if (_logClaimFailures)
                Debug.Log($"[{nameof(TrailHunter)}] Struck client {_targetNetworkObject.OwnerClientId}, " +
                          $"warmth {_targetWarmth.Value:F0}.", this);

            Server_EndHunt(HuntEndReason.CaughtTarget);
        }

        /// <summary>Server-only. Ends the hunt from outside (docking): dissolve, then despawn.</summary>
        public void Server_Abort(HuntEndReason reason) => Server_EndHunt(reason);

        private void Server_EndHunt(HuntEndReason reason)
        {
            if (_isEnding) return;
            _isEnding = true;

            Server_DistanceToTarget = -1f;
            if (_isLungingNet.Value) _isLungingNet.Value = false;

            NotifyEnded(reason);
            PlayDissolveRpc();
            Server_DespawnAfterDissolveAsync().Forget();
        }

        private void NotifyEnded(HuntEndReason reason)
        {
            if (_hasNotifiedEnd) return;
            _hasNotifiedEnd = true;
            OnHuntEnded?.Invoke(this, reason);
        }

        private async UniTaskVoid Server_DespawnAfterDissolveAsync()
        {
            await UniTask.Delay(TimeSpan.FromSeconds(_dissolveSeconds),
                cancellationToken: destroyCancellationToken).SuppressCancellationThrow();

            if (IsServer && NetworkObject != null && NetworkObject.IsSpawned)
                NetworkObject.Despawn();
        }

        // Server-only invoke: the default InvokePermission is Everyone, which would let any
        // client trigger the dissolve VFX/event on demand. Only Server_EndHunt calls this.
        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void PlayDissolveRpc() => OnDissolveStarted?.Invoke();
    }
}
