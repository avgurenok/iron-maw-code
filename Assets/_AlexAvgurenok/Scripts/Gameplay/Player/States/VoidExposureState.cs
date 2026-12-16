using Avgurenok.API;
using Cysharp.Threading.Tasks;
using System;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Void exposure for a single player: the only component that reads VoidHorizon and turns
    /// their threat math into gameplay.
    /// The only lethal condition is touching the event horizon sphere (current distance or this frame's swept
    /// segment). Going around the void, however far out, never kills.
    /// Pull is a real acceleration integrated into AccumulatedVelocity: it builds up with exposure, decays after,
    /// and is capped so a decisive counter-input can still escape. There is ONE pull direction, at the void;
    /// the side boundary only amplifies its magnitude and never contributes to death.
    /// The owner detects death and files a claim; the server validates it before killing.
    /// </summary>
    [RequireComponent(typeof(FrozenPlayerState))]
    public class VoidExposureState : NetworkBehaviour, IRuntimable
    {
        [Header("Pull Acceleration (m/s², before integration)")]
        [Tooltip("Max pull acceleration from the void at PullFullRadius, before any side-breach amplification.")]
        [SerializeField] private float _maxVoidPullAccel = 14f;

        [Tooltip("Shapes accel ramp-in — evaluated 0→1 across PullStartRadius→PullFullRadius.")]
        [SerializeField] private AnimationCurve _pullCurve = AnimationCurve.EaseInOut(0f, 0f, 1f, 1f);

        [Header("Forced Surrender")]
        [Tooltip("Seconds at maximum accumulated speed before physical control is stripped. " +
                 "Guards against players wedging a collider corner against geometry where " +
                 "AccumulatedVelocity is real but collision keeps cancelling it out.")]
        [SerializeField] private float _maxPullDurationBeforeSurrender = 4f;
        [Tooltip("Seconds at full pull intensity (inside PullFullRadius, off the train) before surrender, whatever the " +
                 "speed: a body wedged under the Void (it hangs ~22 m up) never reaches max speed, and a jumper who " +
                 "came to be eaten must reach it before the train is devoured.")]
        [SerializeField, Min(0.5f)] private float _fullPullSecondsBeforeSurrender = 4f;
        private float _fullPullTimer;

        [Tooltip("Speed (m/s) transform is force-marched toward the void once surrendered — " +
                 "no collision, no player input. Deliberately ABOVE _maxAccumulatedSpeed: this " +
                 "is the final stage, it must never feel like a slowdown from the pull that " +
                 "triggered it.")]
        [SerializeField] private float _surrenderMarchSpeed = 12f;

        [Tooltip("Seconds for the forced march speed to ramp from its speed at the moment of " +
                 "surrender up to _surrenderMarchSpeed. Short — this should read as a final " +
                 "lurch, not a graceful acceleration.")]
        [SerializeField] private float _surrenderRampTime = 0.4f;

        [Header("Ice Shatter")]
        [Tooltip("PullIntensity at which the ice crust shatters and control returns. " +
         "Deliberately late: freedom comes when it is barely enough.")]
        [SerializeField, Range(0f, 1f)] private float _shatterAtPullIntensity = 0.75f;

        [Header("Ladder Tear-Off")]
        [Tooltip("PullIntensity at which the player is torn off a ladder and can no longer grab one. " +
                 "Deliberately EARLIER than ice shatter and well before surrender, so the player gets a chance to run " +
                 "instead of leaving the rung already surrendered.")]
        [SerializeField, Range(0f, 1f)] private float _tearOffAtPullIntensity = 0.35f;

        [Header("Accumulated Velocity")]
        [Tooltip("Hard cap on accumulated pull speed (m/s). Keeps a fast counter-input " +
                 "capable of fighting free instead of exposure being an instant lost cause.")]
        [SerializeField] private float _maxAccumulatedSpeed = 9f;

        [Tooltip("Seconds for accumulated velocity to decay to zero once ALL pull sources " +
                 "read zero this frame. This lag — the void still has you for a moment — " +
                 "is deliberate; keep it long enough to feel, not so long it feels broken.")]
        [SerializeField] private float _velocityDecayTime = 2.5f;

        [Header("Death Screen")]
        [Tooltip("Death here should feel instant, not a graceful fade — keep this short.")]
        [SerializeField] private float _fadeDuration = 0.35f;

        [Header("Server Verification")]
        [Tooltip("Tolerance (m) for server death-claim validation: how far the claimed position may drift from the " +
                 "server's body position (NetworkTransform lags by ping; the surrender march is 12 m/s) and how far " +
                 "beyond EventHorizonRadius the body may be.")]
        [SerializeField, Min(0f)] private float _serverPositionTolerance = 8f;

        [Header("Dev Auto Respawn")]
        [Tooltip("DevLaunchSettingsSO.AutoRespawn: real seconds of void immunity after returning to the train, " +
                 "so a player revived inside the pull zone doesn't die again before getting oriented.")]
        [SerializeField, Min(0f)] private float _respawnGraceSeconds = 3f;
        [SerializeField, Min(0f)] private float _respawnFadeInDuration = 0.5f;

        /// <summary>
        /// Accumulated pull VELOCITY in world space. PlayerController folds it into its single Move() and multiplies
        /// by deltaTime once, like other velocity terms; it must NOT integrate it again.
        /// </summary>
        public Vector3 AccumulatedVelocity { get; private set; }

        /// <summary>0→1, how deep into the pull zone the player currently is (max of both sources).</summary>
        public float PullIntensity { get; private set; }

        /// <summary>Live distance from player to the void's center. FX layer reads this directly.</summary>
        public float DistanceToVoid { get; private set; }

        /// <summary>
        /// True once physical control is stripped: CC disabled and the transform force-marched toward the void.
        /// </summary>
        public bool IsSurrendered { get; private set; }

        /// <summary>
        /// True once the void owns this body (surrender, death, train doom). Any code toggling the CharacterController
        /// must check this before handing control back (see LadderClimbController.FinishClimb).
        /// </summary>
        public bool IsBodyClaimed => IsSurrendered || _isDead || _lockedToTrain || _gameOverPull;

        /// <summary>
        /// True once the pull is past the point of holding on. Single threshold for both ladder tear-off and refusing
        /// a new grab; split thresholds would let the player re-grab and oscillate forever.
        /// </summary>
        public bool IsGripDenied => IsBodyClaimed || PullIntensity >= _tearOffAtPullIntensity;

        /// <summary>
        /// Dev-only (DevLaunchSettingsSO.AutoRespawn): a horizon death returns the player to the train.
        /// The server still validates the claim (and the persecutor still counts the sacrifice) but PlayerHealth isn't
        /// killed. Train doom ignores auto-respawn.
        /// </summary>
        public void Owner_SetAutoRespawn(bool enabled) => _autoRespawn = enabled;

        // Player position/yaw live on the prefab root, not on this module object.
        private Transform _rootCache;
        private Transform _root => _rootCache != null ? _rootCache : (_rootCache = PlayerComponentsContainer.Of(this).Root);
        private PlayerController _playerController;
        private FrozenPlayerState _frozenState;
        private LadderClimbController _ladderController;
        private CharacterController _cc;

        private VoidHorizon _voidHorizon;
        private IDisposable _horizonSubscription;

        // Train devoured by the persecutor. Decisions come from replicated monster state and StateTime (same everywhere);
        // the owner drives the body: aboard it is pinned to the train, otherwise pulled into the Void after.
        // This death is game over; dev auto-respawn doesn't cancel it.
        private PersecutorMonster _persecutor;
        private IDisposable _persecutorSubscription;
        private bool _doomDecided;
        private bool _lockedToTrain;
        private Transform _lockTrain;
        private Vector3 _lockLocal;
        private bool _gameOverPull;
        private Vector3 _gameOverFrom;

        // Body is out of play on this machine: death claim sent or death already confirmed.
        private bool _isDead;
        private PlayerHealth _health;

        // Server accepts train-doom claims slightly before the timeline ends since client/server StateTime differ by ping.
        private const float ServerDoomSlackSeconds = 1f;

        // Set by CoreGameplayStartFlowCoordinator. Grace uses unscaled time: at x32 dev speed-up, 3 game seconds is one frame.
        private bool _autoRespawn;
        private float _respawnGraceUntil;

        // Previous frame position for the swept segment-vs-sphere horizon check (prevents tunneling on fast frames).
        private Vector3 _previousPosition;
        private bool _hasPreviousPosition;

        // Time at max pull speed; on threshold, CC is disabled and the transform marched by hand. Direction is
        // recomputed every frame because the void moves; with CC off, collision can't interfere anyway.
        private float _maxPullTimer;
        private float _surrenderCurrentSpeed;

        private readonly Lazy<IRuntimeRegistry> _registry =
            new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();

            var player = PlayerComponentsContainer.Of(this);
            _playerController = player.PlayerController;
            _cc = player.CharacterController;
            _frozenState = player.FrozenState;
            _ladderController = player.LadderClimb;
            _health = player.Health;

            if (!IsOwner) return;

            _health.OnDied += HandleDiedOwner;
            _health.OnRevived += HandleRevivedOwner;

            _registry.Value.Register(this);

            _horizonSubscription = _registry.Value.Slot<VoidHorizon>().Bind(v => { _voidHorizon = v; return () => _voidHorizon = null; });

            _persecutorSubscription = _registry.Value.Slot<PersecutorMonster>().Bind(m =>
            {
                _persecutor = m;
                _doomDecided = false;
                return () => _persecutor = null;
            });
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            if (!IsOwner) return;

            _health.OnDied -= HandleDiedOwner;
            _health.OnRevived -= HandleRevivedOwner;
            _registry.Value.Unregister(this);
            _horizonSubscription?.Dispose();
            _persecutorSubscription?.Dispose();
        }

        private void Update()
        {
            if (!IsOwner || _isDead) return;

            if (TickTrainDoom()) return;

            // The train arrived: a body already being marched into the Void is pulled back aboard before it dies.
            if (IsSurrendered && !_lockedToTrain && !_gameOverPull
                && _voidHorizon != null && _voidHorizon.IsAppeased)
            {
                RescueSurrenderedAboard();
                return;
            }

            // The train is a sanctuary: no pull aboard. Otherwise surrender-through-walls ate the crew before the hug
            // timer expired. The threat for those inside is the train itself being devoured.
            if (IsSheltered())
            {
                ClearPullState();
                _hasPreviousPosition = false;
                return;
            }

            // Before BeginGameplay() the void is set dressing and must not pull or kill. Also covers despawn, which
            // would otherwise leave AccumulatedVelocity frozen non-zero forever.
            if (_voidHorizon == null || !_voidHorizon.HasBegunGameplay)
            {
                ClearPullState();
                return;
            }

            DistanceToVoid = Vector3.Distance(_root.position, _voidHorizon.WorldPosition);

            if (Time.unscaledTime < _respawnGraceUntil)
            {
                ClearPullState();
                _hasPreviousPosition = false;
                return;
            }

            if (IsSurrendered)
            {
                TickForcedMarch();
            }
            else
            {
                TickAccumulatedVelocity();
                TickSurrenderThreshold();
            }

            TickLadderTearOff();
            TickIceShatter();
            TickDeathCheck();

            // Includes this frame's forced march; the next frame's swept death check measures from here.
            _previousPosition = _root.position;
            _hasPreviousPosition = true;
        }

        private void RescueSurrenderedAboard()
        {
            Debug.Log($"[{nameof(VoidExposureState)}] Train arrived — teleporting the surrendered body back aboard.", this);
            IsSurrendered = false;
            _surrenderCurrentSpeed = 0f;
            ClearPullState();
            _hasPreviousPosition = false;
            _respawnGraceUntil = Time.unscaledTime + _respawnGraceSeconds;

            TrainCrewCage cage = FindAnyObjectByType<TrainCrewCage>();
            if (cage != null)
                cage.Owner_ReturnAboard(PlayerComponentsContainer.Of(this));
            else
                Debug.LogError($"[{nameof(VoidExposureState)}] Rescue: no TrainCrewCage in scene.", this);

            if (_cc != null) _cc.enabled = true;
            _playerController.ResetVelocities();
        }

        /// <summary>
        /// Zeroes everything that must read zero when there's effectively no void (before BeginGameplay, after despawn).
        /// IsSurrendered is deliberately NOT reset: only BeginSurrender and death decide body ownership.
        /// </summary>
        private void ClearPullState()
        {
            AccumulatedVelocity = Vector3.zero;
            PullIntensity = 0f;
            _maxPullTimer = _fullPullTimer = 0f;

            // Finite, not Infinity: downstream InverseLerp/Lerp would turn infinity into NaN and corrupt the frame.
            DistanceToVoid = _voidHorizon != null
                ? Vector3.Distance(_root.position, _voidHorizon.WorldPosition)
                : float.MaxValue;
        }

        // Time at max speed (not distance) triggers surrender, since collision can cancel displacement of a maxed pull
        // when a collider corner is wedged against geometry.
        private void TickSurrenderThreshold()
        {
            bool atMaxSpeed = AccumulatedVelocity.magnitude >= _maxAccumulatedSpeed - 0.01f;

            if (atMaxSpeed)
                _maxPullTimer += Time.deltaTime;
            else
                _maxPullTimer = 0f;

            // PullIntensity is 0 inside the train's sanctuary, so boarding resets this one too.
            _fullPullTimer = PullIntensity >= 0.999f ? _fullPullTimer + Time.deltaTime : 0f;

            if (_maxPullTimer < _maxPullDurationBeforeSurrender && _fullPullTimer < _fullPullSecondsBeforeSurrender) return;

            BeginSurrender();
        }

        private void BeginSurrender()
        {
            IsSurrendered = true;
            // Continue current momentum so the march never feels like a slowdown.
            _surrenderCurrentSpeed = AccumulatedVelocity.magnitude;

            if (_cc != null) _cc.enabled = false;
            _playerController.ResetVelocities();
        }

        private void TickForcedMarch()
        {
            _surrenderCurrentSpeed = _surrenderRampTime > 0f
                ? Mathf.MoveTowards(_surrenderCurrentSpeed, _surrenderMarchSpeed,
                    (_surrenderMarchSpeed / _surrenderRampTime) * Time.deltaTime)
                : _surrenderMarchSpeed;

            // Recomputed every frame: the void moves.
            Vector3 direction = (_voidHorizon.WorldPosition - _root.position).normalized;
            _root.position += direction * (_surrenderCurrentSpeed * Time.deltaTime);
            PullIntensity = 1f;
        }

        // A ladder is not a shelter. While climbing, CC is off (so AccumulatedVelocity is never consumed) and the climb loop
        // rewrites position in LastUpdate, which made ladders full void immunity. Tearing off restores normal rules.
        // Idempotent: Owner_TearOffLadder is a no-op when not climbing.
        private void TickLadderTearOff()
        {
            if (_ladderController == null || !_ladderController.IsClimbing) return;
            if (!IsGripDenied) return;

            _ladderController.Owner_TearOffLadder();
        }

        // Ice shatters from the void's tension near the edge: control returns too late to matter.
        private void TickIceShatter()
        {
            if (_frozenState == null || !_frozenState.IsFreezingOrFrozen) return;
            if (PullIntensity < _shatterAtPullIntensity) return;

            _frozenState.Owner_ShatterFreeze();
        }

        // One direction only, at the void; radius falloff only.
        private void TickAccumulatedVelocity()
        {
            // Ice has no grip, so a frozen body is pulled harder.
            float frozenMultiplier = _frozenState != null ? _frozenState.VoidPullMultiplier : 1f;
            Vector3 accel = ComputeVoidPullAccel() * frozenMultiplier;

            if (accel.sqrMagnitude > 0.0001f)
            {
                AccumulatedVelocity += accel * Time.deltaTime;

                if (AccumulatedVelocity.magnitude > _maxAccumulatedSpeed)
                    AccumulatedVelocity = AccumulatedVelocity.normalized * _maxAccumulatedSpeed;
            }
            else if (AccumulatedVelocity.sqrMagnitude > 0.0001f)
            {
                // Deliberate lag: the void still has you for a moment after you clear every zone.
                float decaySpeed = _velocityDecayTime > 0f ? _maxAccumulatedSpeed / _velocityDecayTime : _maxAccumulatedSpeed;
                AccumulatedVelocity = Vector3.MoveTowards(AccumulatedVelocity, Vector3.zero, decaySpeed * Time.deltaTime);
            }

            // After arrival the pull and its camera feedback fade out with the rest of the dread.
            float voidT = InverseFalloff(DistanceToVoid, _voidHorizon.PullStartRadius, _voidHorizon.PullFullRadius)
                          * (1f - _voidHorizon.Calm);

            PullIntensity = voidT;
        }

        /// <summary>
        /// Pull acceleration toward the void from radius falloff alone; the Persecutor can be outflanked.
        /// </summary>
        private Vector3 ComputeVoidPullAccel()
        {
            Vector3 direction = (_voidHorizon.WorldPosition - _root.position).normalized;

            float distanceT = InverseFalloff(DistanceToVoid, _voidHorizon.PullStartRadius, _voidHorizon.PullFullRadius);

            // Only inside the radius, so a curve whose first key isn't 0 can't leak pull past PullStartRadius.
            float shaped = distanceT > 0f ? _pullCurve.Evaluate(distanceT) : 0f;

            float t = shaped * (1f - _voidHorizon.Calm);
            if (t <= 0f) return Vector3.zero;

            return direction * (t * _maxVoidPullAccel);
        }

        /// <summary>0 at outerEdge, 1 at innerEdge.</summary>
        private static float InverseFalloff(float distance, float outerEdge, float innerEdge)
        {
            if (distance >= outerEdge) return 0f;
            if (distance <= innerEdge) return 1f;
            return 1f - (distance - innerEdge) / (outerEdge - innerEdge);
        }

        // Devour: on the first frame the owner decides if it's aboard; if so the body is pinned to the train (CC off) and
        // dies at the end of the timeline or when the train vanishes. Devoured: anyone left is pulled into the Void over
        // GameOverPullSeconds and dies at the end, simultaneously for everyone.
        // Returns true when the Void owns the body and normal pull/checks are skipped.
        private bool TickTrainDoom()
        {
            PersecutorMonster monster = _persecutor;
            if (_lockedToTrain)
            {
                bool trainGone = _lockTrain == null || monster == null || monster.State == PersecutorState.Devoured
                                 || monster.StateTime >= monster.DevourDuration;
                if (trainGone)
                {
                    TriggerDeath(gameOver: true);
                    return true;
                }
                // Pose is set in LateUpdate so it lands on top of TrainPassenger's anchor delta (order 50).
                PullIntensity = 1f;
                return true;
            }

            if (monster == null) return false;

            if (monster.State == PersecutorState.Devour && !_doomDecided)
            {
                _doomDecided = true;
                TrainAuthority train = monster.Train;
                bool aboard = train != null && train.IsInsideAnyBoardingZone(_root.position);
                if (aboard)
                {
                    ClaimBody();
                    _lockedToTrain = true;
                    _lockTrain = train.transform;
                    _lockLocal = _lockTrain.InverseTransformPoint(_root.position);
                    Debug.Log($"[{nameof(VoidExposureState)}] Aboard the devoured train — going down with it.", this);
                    return true;
                }
            }

            if (monster.State != PersecutorState.Devoured) return false;

            if (!_gameOverPull)
            {
                ClaimBody();
                _gameOverPull = true;
                _gameOverFrom = _root.position;
            }

            float p = Mathf.Clamp01(monster.StateTime / monster.GameOverPullSeconds);
            Vector3 center = _voidHorizon != null ? _voidHorizon.WorldPosition : monster.DevourTarget;
            // Lurch: nearly still for a moment, then accelerating into the center.
            _root.position = Vector3.LerpUnclamped(_gameOverFrom, center, p * p * p);
            PullIntensity = 1f;
            DistanceToVoid = Vector3.Distance(_root.position, center);
            if (p >= 1f) TriggerDeath(gameOver: true);
            return true;
        }

        private bool IsSheltered()
        {
            if (_persecutor == null || IsSurrendered) return false;
            TrainAuthority train = _persecutor.Train;
            if (train == null) return false;
            // Geometry only: IsOnTrain can lag frames behind (or never clear on teleport), and lives depend on this.
            return train.IsInsideAnyBoardingZone(_root.position);
        }

        private void LateUpdate()
        {
            if (!IsOwner || _isDead || !_lockedToTrain || _lockTrain == null) return;
            _root.position = _lockTrain.TransformPoint(_lockLocal);
        }

        /// <summary>Takes the body from the player: no walking, ladder or collision; the Void drives it.</summary>
        private void ClaimBody()
        {
            if (_ladderController != null && _ladderController.IsClimbing) _ladderController.Owner_TearOffLadder();
            if (_cc != null) _cc.enabled = false;
            _playerController.ResetVelocities();
            AccumulatedVelocity = Vector3.zero;
        }

        // The owner only DETECTS contact (it has the exact position) and files a claim; the server decides
        // (see RequestDeathServerRpc).
        private void TickDeathCheck()
        {
            // A monster that gave up at the station is harmless (surrendered bodies are rescued in Update).
            if (_voidHorizon.IsAppeased) return;

            if (DistanceToVoid <= _voidHorizon.EventHorizonRadius)
            {
                TriggerDeath();
                return;
            }

            // Swept check: a fast frame could jump past the small horizon sphere without either endpoint inside it.
            // A world rebase/teleport jump is no motion: sweeping it would cross the horizon from tens of km away.
            if (_hasPreviousPosition && !WorldOrigin.IsJump(_root.position - _previousPosition)
                && SegmentCrossesHorizon(_previousPosition, _root.position))
                TriggerDeath();
        }

        private bool SegmentCrossesHorizon(Vector3 from, Vector3 to)
        {
            Vector3 center = _voidHorizon.WorldPosition;
            float radius = _voidHorizon.EventHorizonRadius;

            Vector3 segment = to - from;
            float segmentLengthSq = segment.sqrMagnitude;
            if (segmentLengthSq < 0.0001f) return false;

            // Closest point on the segment to the sphere center, clamped to [0,1].
            float t = Mathf.Clamp01(Vector3.Dot(center - from, segment) / segmentLengthSq);
            Vector3 closestPoint = from + segment * t;

            return Vector3.Distance(closestPoint, center) <= radius;
        }

        /// <summary>
        /// Owner saw a lethal contact. The body is claimed and the screen fades immediately (presentation only, hides the
        /// round trip); the server re-validates and either kills via PlayerHealth or rejects and returns the body.
        /// </summary>
        /// <param name="gameOver">Death with the train or the final pull into the Void.</param>
        private void TriggerDeath(bool gameOver = false)
        {
            if (_isDead) return;
            _isDead = true;
            ClaimBody();
            FadeToBlackAsync().Forget();

            if (!IsSpawned) return;
            PlayerDeathCause cause = !gameOver ? PlayerDeathCause.VoidHorizon
                : _lockedToTrain ? PlayerDeathCause.TrainDevoured : PlayerDeathCause.GameOverPull;
            RequestDeathServerRpc(cause, WorldOrigin.ToShared(_root.position), devRespawn: _autoRespawn && !gameOver);
        }

        /// <summary>
        /// Server-confirmed death (any cause). The owner fades out, drops everything and gives up the body for good;
        /// only Server_Revive or a game restart brings the player back.
        /// </summary>
        private void HandleDiedOwner(PlayerHealth _)
        {
            // A local void/doom claim has already started the fade; the death view would only flash through it.
            bool claimedLocally = _isDead;
            _isDead = true;
            ClaimBody();
            ClearPullState();

            // The fade ends exactly with the death view, so the first-person camera never shows again.
            float fadeDelay = 0f;
            PlayerCameraController view = PlayerComponentsContainer.Of(this).CameraController;
            if (!claimedLocally && view != null && view.Owner_PlayDeathView(out float viewSeconds))
                fadeDelay = Mathf.Max(0f, viewSeconds - _fadeDuration);

            if (_deathFade == null || _deathFade.alpha < 1f) FadeToBlackAsync(fadeDelay).Forget();
            PlayerComponentsContainer.Of(this).HeldItems.Owner_DropEverything();
        }

        private void HandleRevivedOwner(PlayerHealth _)
        {
            PlayerCameraController view = PlayerComponentsContainer.Of(this).CameraController;
            if (view != null) view.Owner_StopDeathView();
            _revivedAt = Time.unscaledTime;
            if (_isDead)
            {
                RespawnAboardAsync().Forget();
                return;
            }
            // The body is already under control (no respawn will run): only a pending coffin spot moves it.
            IReviveSpot pending = _reviveSpot;
            _reviveSpot = null;
            if (pending != null && Time.unscaledTime <= _reviveSpotUntil) Owner_PlaceAtReviveSpotOrMuster(pending);
        }

        // ─── Revive spot (CoffinMount) ───────────────────────────────────────
        // The coffin's RPC and the health variable travel separately: whichever lands second does the placing.

        private const float ReviveSpotWindowSeconds = 3f;
        private IReviveSpot _reviveSpot;
        private float _reviveSpotUntil;
        private float _revivedAt = -100f;

        /// <summary>Owner: the next revive (or the one that just happened) stands up at <paramref name="spot"/>.</summary>
        public void Owner_SetReviveSpot(IReviveSpot spot)
        {
            if (!IsOwner || spot == null) return;
            if (!_isDead && Time.unscaledTime - _revivedAt < ReviveSpotWindowSeconds)
            {
                Owner_PlaceAtReviveSpotOrMuster(spot);
                return;
            }
            _reviveSpot = spot;
            _reviveSpotUntil = Time.unscaledTime + ReviveSpotWindowSeconds;
        }

        /// <summary>Owner, body already revived: the coffin's spot, or a crew cage muster point when every exit is blocked
        /// (the body may still stand where the ghost hovered: inside a coffin, a wall, mid-air).</summary>
        private void Owner_PlaceAtReviveSpotOrMuster(IReviveSpot spot)
        {
            if (Owner_PlaceAtReviveSpot(spot)) return;
            TrainCrewCage cage = FindAnyObjectByType<TrainCrewCage>();
            if (cage != null) cage.Owner_ReturnAboard(PlayerComponentsContainer.Of(this));
            else Debug.LogError($"[{nameof(VoidExposureState)}] Revive spot blocked and no TrainCrewCage to muster at.", this);
        }

        private bool Owner_TryTakeReviveSpot()
        {
            IReviveSpot spot = _reviveSpot;
            _reviveSpot = null;
            return spot != null && Time.unscaledTime <= _reviveSpotUntil && Owner_PlaceAtReviveSpot(spot);
        }

        private bool Owner_PlaceAtReviveSpot(IReviveSpot spot)
        {
            PlayerComponentsContainer player = PlayerComponentsContainer.Of(this);
            if (spot is UnityEngine.Object o && o == null) return false;
            if (!spot.Owner_TryGetSpot(player, out Vector3 feet, out Vector3 lookAt)) return false;
            TrainCrewCage cage = FindAnyObjectByType<TrainCrewCage>();
            if (cage == null)
            {
                Debug.LogError($"[{nameof(VoidExposureState)}] Revive spot: no TrainCrewCage in scene.", this);
                return false;
            }
            cage.Owner_PlaceAboardAt(player, feet);
            if (player.CameraController != null) player.CameraController.Owner_FaceTowards(lookAt);
            spot.Owner_OnPlaced(player);
            return true;
        }

        /// <summary>
        /// Returns the body to the player: dev auto-respawn or Server_Revive (to the crew cage gathering point),
        /// or a rejected claim (in place).
        /// </summary>
        private async UniTaskVoid RespawnAboardAsync(bool returnToTrain = true)
        {
            IsSurrendered = false;
            _surrenderCurrentSpeed = 0f;
            ClearPullState();
            _hasPreviousPosition = false;
            _respawnGraceUntil = Time.unscaledTime + _respawnGraceSeconds;

            if (returnToTrain && Owner_TryTakeReviveSpot())
            {
                // Done: stood up out of a coffin.
            }
            else if (returnToTrain && Owner_TryReturnToStationZone())
            {
                // Done: back on the platform.
            }
            else if (returnToTrain)
            {
                TrainCrewCage cage = FindAnyObjectByType<TrainCrewCage>();
                if (cage != null)
                    cage.Owner_ReturnAboard(PlayerComponentsContainer.Of(this));
                else
                    Debug.LogWarning($"[{nameof(VoidExposureState)}] Respawn: no TrainCrewCage in scene — reviving in place.", this);
            }

            if (_cc != null && !_lockedToTrain && !_gameOverPull) _cc.enabled = true;
            _playerController.ResetVelocities();
            _isDead = false;

            if (_deathFade == null) return;
            float start = _deathFade.alpha;
            float elapsed = 0f;
            while (elapsed < _respawnFadeInDuration && !_isDead)
            {
                elapsed += Time.unscaledDeltaTime;
                _deathFade.alpha = start * (1f - Mathf.Clamp01(elapsed / _respawnFadeInDuration));
                await UniTask.Yield(cancellationToken: destroyCancellationToken);
            }
            if (_isDead) return;
            _deathFade.alpha = 0f;
            _deathFade.gameObject.SetActive(false);
        }

        /// <summary>
        /// Owner. At a sheltered station: moves the body to this player's spot in the shared respawn zone (also the well
        /// fall-out). False when the train is not at a station or the zone has no spot; the caller falls back to the train.
        /// </summary>
        public bool Owner_TryReturnToStationZone()
        {
            if (!StationRespawn.IsSheltered(_registry.Value)
                || !StationRespawn.TryGetPoint(_registry.Value, OwnerClientId, out Vector3 point, out Vector3 lookAt))
                return false;
            Owner_MoveBodyTo(point, lookAt);
            if (_cc != null && !_lockedToTrain && !_gameOverPull) _cc.enabled = true;
            return true;
        }

        /// <summary>Station respawn: same order as TrainCrewCage.TeleportAboard (CC off, position, leave the train, NT teleport).</summary>
        private void Owner_MoveBodyTo(Vector3 target, Vector3 lookAt)
        {
            PlayerComponentsContainer player = PlayerComponentsContainer.Of(this);
            if (player.LadderClimb.IsClimbing) player.LadderClimb.Owner_TearOffLadder();
            if (_cc != null) _cc.enabled = false;
            _root.position = target;
            if (player.CameraController != null) player.CameraController.Owner_FaceTowards(lookAt);
            Physics.SyncTransforms();
            if (player.TrainPassenger.CurrentAnchor != null) player.TrainPassenger.Disembark();
            _playerController.ResetVelocities();
            if (_root.TryGetComponent(out Unity.Netcode.Components.NetworkTransform nt) && nt.enabled && nt.CanCommitToTransform)
                nt.Teleport(target, _root.rotation, _root.localScale);
            Debug.Log($"[{nameof(VoidExposureState)}] Died at a station: back in the station respawn zone at {target}.", this);
        }

        // ─── Ghost (PlayerGhost) ──────────────────────────────────────────────
        // The body stays dead here (_isDead): no pull, no doom lock, no death checks. Only control comes back.

        [Header("Ghost")]
        [SerializeField, Min(0f)] private float _ghostFadeInDuration = 0.8f;

        // Bumped by every ghost fade so an older fade-in stops when the screen must go black again.
        private int _ghostFadeVersion;
        private CanvasGroup _deathFade;

        /// <summary>Owner: the server made this dead player a ghost. The body appears somewhere aboard and the screen clears.</summary>
        public void Owner_EnterGhostBody()
        {
            IsSurrendered = false;
            _surrenderCurrentSpeed = 0f;
            ClearPullState();
            _hasPreviousPosition = false;
            if (!Owner_GhostTeleportAboard())
                Debug.LogError($"[{nameof(VoidExposureState)}] Ghost: no TrainCrewCage to appear in; the ghost stays where it died.", this);
            if (_cc != null) _cc.enabled = true;
            _playerController.ResetVelocities();
            GhostFadeInAsync(++_ghostFadeVersion).Forget();
        }

        /// <summary>Owner, ghost only: to a random free spot aboard (also T). False when there is no Carrier to go to.</summary>
        public bool Owner_GhostTeleportAboard()
        {
            TrainCrewCage cage = FindAnyObjectByType<TrainCrewCage>();
            if (cage == null || !cage.Owner_PlaceAnywhereAboard(PlayerComponentsContainer.Of(this))) return false;
            _playerController.ResetVelocities();
            return true;
        }

        /// <summary>Owner, ghost only: the Carrier is being devoured. The ghost isn't pulled in; its screen goes black.</summary>
        public void Owner_GhostFadeOut()
        {
            _ghostFadeVersion++;
            ClaimBody();
            FadeToBlackAsync().Forget();
        }

        private async UniTaskVoid GhostFadeInAsync(int version)
        {
            if (_deathFade == null) return;
            float start = _deathFade.alpha;
            float elapsed = 0f;
            while (elapsed < _ghostFadeInDuration && version == _ghostFadeVersion)
            {
                elapsed += Time.unscaledDeltaTime;
                _deathFade.alpha = start * (1f - Mathf.Clamp01(elapsed / _ghostFadeInDuration));
                await UniTask.Yield(cancellationToken: destroyCancellationToken);
            }
            if (version != _ghostFadeVersion) return;
            _deathFade.alpha = 0f;
            _deathFade.gameObject.SetActive(false);
        }

        private async UniTaskVoid FadeToBlackAsync(float delaySeconds = 0f)
        {
            if (DeathFade() == null) return;

            float waited = 0f;
            while (waited < delaySeconds && _isDead)
            {
                waited += Time.unscaledDeltaTime;
                await UniTask.Yield(cancellationToken: destroyCancellationToken);
            }
            if (!_isDead) return;

            _deathFade.gameObject.SetActive(true);
            float elapsed = 0f;

            while (elapsed < _fadeDuration && _isDead)
            {
                elapsed += Time.unscaledDeltaTime;
                _deathFade.alpha = Mathf.Max(_deathFade.alpha, Mathf.Clamp01(elapsed / _fadeDuration));
                await UniTask.Yield(cancellationToken: destroyCancellationToken);
            }

            if (_isDead) _deathFade.alpha = 1f;
        }

        /// <summary>
        /// Full-screen black on the HUD canvas (<see cref="HudOrder.DeathFade"/>): above the world and the screen effects,
        /// below the HUD. Built on the first fade; null without a player camera.
        /// </summary>
        private CanvasGroup DeathFade()
        {
            if (_deathFade != null) return _deathFade;
            PlayerCameraController view = PlayerComponentsContainer.Of(this).CameraController;
            if (view == null || view.Camera == null)
            {
                Debug.LogWarning($"[{nameof(VoidExposureState)}] No player camera: death fade skipped.", this);
                return null;
            }

            RectTransform root = HudCanvas.CreateLayer(view.Camera, "[DeathFade]", HudOrder.DeathFade, pixelPerfect: false);
            var black = new GameObject("Black", typeof(RectTransform)) { layer = root.gameObject.layer };
            black.transform.SetParent(root, false);
            var rect = (RectTransform)black.transform;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            var image = black.AddComponent<UnityEngine.UI.Image>();
            image.color = Color.black;
            image.raycastTarget = false;

            _deathFade = root.gameObject.AddComponent<CanvasGroup>();
            _deathFade.alpha = 0f;
            _deathFade.interactable = false;
            _deathFade.blocksRaycasts = false;
            return _deathFade;
        }

        /// <summary>
        /// Owner to server: "I died". The server verifies against its OWN view: body position (lags by ping, hence the
        /// tolerance) and horizon center, or its own persecutor state for train doom.
        /// </summary>
        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        private void RequestDeathServerRpc(PlayerDeathCause cause, Vector3 claimedShared, bool devRespawn)
        {
            if (_health == null || _health.IsDead) return;
            Vector3 claimedPosition = WorldOrigin.FromShared(claimedShared);

            if (!Server_ValidateDeath(cause, claimedPosition, out string reason))
            {
                Debug.LogWarning($"[{nameof(VoidExposureState)}] Death claim from client {OwnerClientId} rejected ({cause}): {reason}", this);
                DeathRejectedRpc(RpcTarget.Single(OwnerClientId, RpcTargetUse.Temp));
                return;
            }

            // Sacrifice: before the train breaks free, any horizon death may release it (the monster decides).
            if (cause == PlayerDeathCause.VoidHorizon && _registry.Value.TryGetFirst(out PersecutorMonster monster))
                monster.Server_OnPlayerConsumed(claimedPosition);

            // Dev auto-respawn only in editor/development builds, since the flag comes from the client.
            if (devRespawn && (Application.isEditor || Debug.isDebugBuild))
            {
                Server_FeastOnDevoured(cause, null);
                DevRespawnRpc(RpcTarget.Single(OwnerClientId, RpcTargetUse.Temp));
                return;
            }

            _health.Server_Kill(cause);
            Server_FeastOnDevoured(cause, _health.Server_LastCorpse);
        }

        /// <summary>Eaten by the Void: blood and the eating sound for everyone; the corpse at the horizon goes with the body.</summary>
        private void Server_FeastOnDevoured(PlayerDeathCause cause, PlayerCorpse corpse)
        {
            if (cause != PlayerDeathCause.VoidHorizon) return;
            if (_registry.Value.TryGetFirst(out PersecutorFeeding feeding)) feeding.Server_OnPlayerDevoured(corpse);
            else Debug.LogWarning($"[{nameof(VoidExposureState)}] Void death of client {OwnerClientId} with no PersecutorFeeding: no feast FX.", this);
        }

        private bool Server_ValidateDeath(PlayerDeathCause cause, Vector3 claimedPosition, out string reason)
        {
            // Train doom is checked by monster state, not position: the lagging NetworkTransform drifts tens of meters there.
            float drift = Vector3.Distance(_root.position, claimedPosition);
            if (cause == PlayerDeathCause.VoidHorizon && drift > _serverPositionTolerance && !WorldOrigin.RecentlyShifted)
            {
                reason = $"claimed position is {drift:F1} m from the server's";
                return false;
            }

            _registry.Value.TryGetFirst(out PersecutorMonster monster);
            switch (cause)
            {
                case PlayerDeathCause.VoidHorizon:
                {
                    if (!_registry.Value.TryGetFirst(out VoidHorizon horizon) || !horizon.HasBegunGameplay)
                    {
                        reason = "no active void horizon on the server";
                        return false;
                    }
                    float limit = horizon.EventHorizonRadius + _serverPositionTolerance;
                    float distance = Vector3.Distance(claimedPosition, horizon.WorldPosition);
                    reason = $"{distance:F1} m from the horizon center (limit {limit:F1})";
                    return distance <= limit;
                }
                case PlayerDeathCause.TrainDevoured:
                    reason = monster == null ? "no persecutor" : $"persecutor is {monster.State} @ {monster.StateTime:F1}s";
                    return monster != null && (monster.State == PersecutorState.Devoured
                        || monster.State == PersecutorState.Devour && monster.StateTime >= monster.DevourDuration - ServerDoomSlackSeconds);
                case PlayerDeathCause.GameOverPull:
                    reason = monster == null ? "no persecutor" : $"persecutor is {monster.State} @ {monster.StateTime:F1}s";
                    return monster != null && monster.State == PersecutorState.Devoured
                        && monster.StateTime >= monster.GameOverPullSeconds - ServerDoomSlackSeconds;
                default:
                    reason = "cause is not client-reportable";
                    return false;
            }
        }

        [Rpc(SendTo.SpecifiedInParams, InvokePermission = RpcInvokePermission.Server)]
        private void DeathRejectedRpc(RpcParams rpcParams = default)
        {
            if (!_isDead || _health.IsDead) return;
            // Body stays where the server sees it: teleporting to the train would reward a cheater.
            RespawnAboardAsync(returnToTrain: false).Forget();
        }

        [Rpc(SendTo.SpecifiedInParams, InvokePermission = RpcInvokePermission.Server)]
        private void DevRespawnRpc(RpcParams rpcParams = default)
        {
            Debug.Log($"[{nameof(VoidExposureState)}] Auto respawn: back on the train.", this);
            RespawnAboardAsync().Forget();
        }
    }
}
