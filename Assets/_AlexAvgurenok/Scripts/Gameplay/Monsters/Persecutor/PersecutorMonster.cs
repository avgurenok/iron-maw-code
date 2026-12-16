using System;
using Avgurenok.API;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    public enum PersecutorState : byte
    {
        /// <summary>Standing at the foot of the old station's back facade, not climbing yet.</summary>
        Lurk,
        /// <summary>Climbing up the back facade.</summary>
        Climb,
        /// <summary>Heaving itself over the edge onto the "roof".</summary>
        Mantle,
        /// <summary>Walking across the top of the station toward the front edge.</summary>
        RoofWalk,
        /// <summary>Stepped off the edge: free fall, g = 9.81.</summary>
        Fall,
        /// <summary>Landed, absorbing the impact.</summary>
        Land,
        /// <summary>Walking along the rails on its own schedule.</summary>
        Pursue,
        /// <summary>Stopped to "think".</summary>
        Ponder,
        /// <summary>Sudden dash, only far from the train.</summary>
        Surge,
        /// <summary>The train pulled into a station: stands there, frustrated, until despawn.</summary>
        Frustrated,
        /// <summary>Caught and hugged the locomotive: the devour timer ticks, the train shakes.</summary>
        Hug,
        /// <summary>Ate a player near the train: backs off to go to sleep.</summary>
        Retreat,
        /// <summary>Full: arms and head down, standing asleep. A head start for the crew.</summary>
        Sleep,
        /// <summary>Timer ran out: the train is torn off the rails and pulled into the Void. Irreversible.</summary>
        Devour,
        /// <summary>Train destroyed. Everyone on the map is pulled into the Void: game over.</summary>
        Devoured,
        /// <summary>Out of breath after a long close chase: stands panting, then resumes from where it stands.</summary>
        Winded,
    }

    /// <summary>
    /// Everything the persecutor needs to know about its leg. Set by StationDirector at spawn and never changed.
    /// Offsets are along the TrainPath, in the same space as the train's.
    /// </summary>
    public struct PersecutorLegPlan : INetworkSerializable, IEquatable<PersecutorLegPlan>
    {
        /// <summary>Station the train departed from (the monster spawns behind it). -1 means no plan.</summary>
        public int Station;
        /// <summary>Plane of the old station's back facade.</summary>
        public float WallOffset;
        /// <summary>Plane of the front facade: the edge the monster falls from.</summary>
        public float RoofEndOffset;
        /// <summary>Facade height above the rail, m.</summary>
        public float RoofHeight;
        /// <summary>Train tail at the moment the leg clock starts.</summary>
        public float GhostStart;
        /// <summary>Leg length (stop to stop), m.</summary>
        public float GhostMeters;
        /// <summary>Leg schedule in seconds (same as TrainArrivalTimer).</summary>
        public float ScheduleSeconds;
        /// <summary>How far the monster's schedule lags behind the train's, s.</summary>
        public float LagSeconds;

        public static PersecutorLegPlan None => new() { Station = -1 };
        public bool IsValid => Station >= 0;

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref Station);
            serializer.SerializeValue(ref WallOffset);
            serializer.SerializeValue(ref RoofEndOffset);
            serializer.SerializeValue(ref RoofHeight);
            serializer.SerializeValue(ref GhostStart);
            serializer.SerializeValue(ref GhostMeters);
            serializer.SerializeValue(ref ScheduleSeconds);
            serializer.SerializeValue(ref LagSeconds);
        }

        public bool Equals(PersecutorLegPlan o) =>
            Station == o.Station && WallOffset.Equals(o.WallOffset) && RoofEndOffset.Equals(o.RoofEndOffset) &&
            RoofHeight.Equals(o.RoofHeight) && GhostStart.Equals(o.GhostStart) && GhostMeters.Equals(o.GhostMeters) &&
            ScheduleSeconds.Equals(o.ScheduleSeconds) && LagSeconds.Equals(o.LagSeconds);

        public override bool Equals(object obj) => obj is PersecutorLegPlan o && Equals(o);
        public override int GetHashCode() => HashCode.Combine(Station, WallOffset, RoofEndOffset, GhostStart);
    }

    /// <summary>
    /// The persecutor: a 30 m colossus with a black-hole pyramid for a head. Lives for exactly one leg:
    /// StationDirector spawns it behind the back facade of the station the train just left and despawns it
    /// once the next station's entry gates close.
    ///
    /// Intro: Lurk → Climb → Mantle → RoofWalk → Fall (real g) → Land → Pursue. Stations have no roof, just
    /// two facades of equal height; the monster walks at their level and its legs are hidden by the front edge.
    ///
    /// Schedule: the monster is the train's timetable running LagSeconds late:
    ///     ghost(t) = GhostStart + GhostMeters · clamp01((t − Lag) / ScheduleSeconds)
    /// A train on schedule never sees it up close; one late by more than Lag has it right behind. Behind its own
    /// schedule it speeds up (to _catchUpFactor), ahead it slows down (to _aheadFactor).
    ///
    /// Mood: every few seconds the server rolls to ponder (likelier when ahead of schedule or near the train, so
    /// hesitation favors the player) or, only far from the train, to surge. A surge is mechanically harmless
    /// (the schedule cancels it) but visible from afar.
    ///
    /// Hug and devour: having caught the train, the monster hugs the locomotive. Only going faster than
    /// _gripBreakSpeed for longer than _breakawaySeconds shakes it off. After _devourSeconds the train is torn off
    /// the rails (Devour) and follows the fixed DevourPose timeline into the Void; the crew aboard dies with it and
    /// everyone else is pulled in (Devoured): game over. If a player is consumed before that, the monster lets go
    /// and sleeps (Retreat → Sleep when near, Sleep directly when far).
    ///
    /// Stamina: the close-in sprint (pace × _catchUpFactor) burns stamina; a crew that outlasts it is rewarded with
    /// Winded: the monster stops to pant, then re-anchors its schedule where it stands, so the train it failed to
    /// catch gets a real lead instead of an endless 7 vs 7.5 m/s chase. Each bout per leg is shorter (no farming);
    /// later legs bring more stamina. Hugging does not tire it: a stopped train is never safe.
    ///
    /// Debt recovery: while the monster is within _debtRecoveryRange and the train outruns the schedule pace,
    /// the schedule lag grows (up to _debtRecoveryMax per leg), so lateness can be paid off by driving, not banked.
    ///
    /// Pacing (LegPacing via StationDirector): the lag shrinks with the leg tension (_lagAtFullTension), so the same
    /// stop costs more late in the leg. FinalApproach starts the final chase to the station: at least FinalChaseSpeed,
    /// no stamina, no mood; if it is far behind then, one final surge first brings it up to _finalSurgeGap.
    ///
    /// Network: the server simulates and writes state, offset, height and speed. Every machine builds the pose
    /// itself (PersecutorBody); animation is not synced. Devour is not streamed either: the server writes the start
    /// pose and Void point once, and every machine evaluates the same timeline from StateTime, so the train and
    /// crew die at the same moment everywhere.
    /// </summary>
    [RequireComponent(typeof(NetworkObject))]
    public class PersecutorMonster : NetworkBehaviour, IRuntimable
    {
        public const float Gravity = 9.81f;

        [Header("Appearance")]
        [Tooltip("First station the monster appears from: 1 means the first leg (0 → 1) has no monster.")]
        [SerializeField, Min(0)] private int _firstStation = 1;

        [Header("Intro")]
        [Tooltip("How many meters behind the back facade it starts (root, along the path).")]
        [SerializeField, Min(1f)] private float _wallStandOff = 4f;
        [Tooltip("Seconds standing at the foot before climbing.")]
        [SerializeField, Min(0f)] private float _lurkSeconds = 3f;
        [Tooltip("Climb speed up the facade, m/s.")]
        [SerializeField, Min(0.5f)] private float _climbSpeed = 7f;
        [Tooltip("How many meters below the edge the root starts mantling.")]
        [SerializeField, Min(1f)] private float _mantleRise = 20f;
        [SerializeField, Min(0.5f)] private float _mantleSeconds = 4.5f;
        [Tooltip("How many meters past the back edge it stands up on the \"roof\".")]
        [SerializeField, Min(0f)] private float _mantleForward = 6f;
        [Tooltip("Roof walking speed, m/s.")]
        [SerializeField, Min(0.5f)] private float _roofWalkSpeed = 4.5f;
        [Tooltip("Seconds to absorb the impact after landing.")]
        [SerializeField, Min(0.1f)] private float _landSeconds = 2.2f;

        [Header("Schedule (lag per leg: RouteDifficultySO stop budget)")]
        [Tooltip("Leg pacing: at full tension (end of the leg) the schedule lag shrinks to this share of the leg's lag, so " +
                 "early stops are cheap and late ones are not. Lag follows tension both ways (a death's relief gives it back).")]
        [SerializeField, Range(0f, 1f)] private float _lagAtFullTension = 0.25f;
        [Tooltip("Fraction of the schedule pace: 1 means the monster moves exactly at the on-schedule train pace.")]
        [SerializeField, Range(0.3f, 1.5f)] private float _paceFraction = 1f;
        [Tooltip("Seconds over which the monster tries to close the gap to its own schedule.")]
        [SerializeField, Min(0.5f)] private float _responseSeconds = 8f;
        [Tooltip("Max speed-up multiplier when behind schedule.")]
        [SerializeField, Range(1f, 2f)] private float _catchUpFactor = 1.3f;
        [Tooltip("Pace fraction it slows to when ahead of schedule.")]
        [SerializeField, Range(0f, 1f)] private float _aheadFactor = 0.5f;
        [SerializeField, Min(0.1f)] private float _accel = 0.8f;
        [SerializeField, Min(0.1f)] private float _decel = 1.6f;
        [Tooltip("Where the monster stands while hugging the locomotive: meters behind the train root along the path " +
                 "(coupling tail is 11 m, plus room for the legs).")]
        [SerializeField, Min(5f)] private float _hugBehindTrain = 13.5f;

        [Tooltip("Closer than this, the schedule no longer holds it back: the monster closes in at chase speed " +
                 "(pace × _catchUpFactor) and catches and hugs any train slower than that.")]
        [SerializeField, Min(0f)] private float _closeInDistance = 150f;

        [Header("Hug & Devour")]
        [Tooltip("Hugs only if the train is no faster than this, m/s; faster for longer than _breakawaySeconds " +
                 "and the arms slip. A slow train is not safe: you need throttle.")]
        [SerializeField, Min(0.5f)] private float _gripBreakSpeed = 6f;
        [SerializeField, Min(0.1f)] private float _breakawaySeconds = 1.5f;
        [Tooltip("Seconds of hugging before the train is torn off the rails (devour timer).")]
        [SerializeField, Min(1f)] private float _devourSeconds = 15f;
        [Tooltip("Tear-off: the train lifts and thrashes in its arms.")]
        [SerializeField, Min(0.1f)] private float _devourLiftSeconds = 2f;
        [Tooltip("Flight to the Void.")]
        [SerializeField, Min(0.1f)] private float _devourFlySeconds = 3.5f;
        [Tooltip("Void inside the train: shrink to a point, then despawn. The crew aboard dies at the end.")]
        [SerializeField, Min(0.1f)] private float _devourShrinkSeconds = 2.5f;
        [Tooltip("After the train dies, the Void pulls in and eats everyone else over this many seconds.")]
        [SerializeField, Min(0.5f)] private float _gameOverPullSeconds = 3f;
        [Tooltip("Server cap on the final pull: whoever has not reached the Void by then (stalled tab, stuck body) dies anyway.")]
        [SerializeField, Min(1f)] private float _gameOverForceKillSeconds = 10f;

        [Header("Stamina")]
        [Tooltip("Seconds of close-in sprint on the first leg before it is winded.")]
        [SerializeField, Min(1f)] private float _staminaFirstLeg = 20f;
        [Tooltip("Extra sprint seconds per following station (later legs chase longer).")]
        [SerializeField, Min(0f)] private float _staminaGrowPerStation = 2f;
        [SerializeField, Min(1f)] private float _staminaMax = 30f;
        [Tooltip("Seconds to refill from empty while not sprinting.")]
        [SerializeField, Min(1f)] private float _staminaRefillSeconds = 30f;
        [Tooltip("Running above schedule pace closer than this to the train burns stamina, m.")]
        [SerializeField, Min(0f)] private float _staminaRange = 250f;
        [Tooltip("Stamina seconds lost when the train breaks out of its hug.")]
        [SerializeField, Min(0f)] private float _breakawayStaminaCost = 5f;
        [Tooltip("Panting time of the first bout on a leg, s.")]
        [SerializeField, Min(0f)] private float _windedSeconds = 9f;
        [Tooltip("Each following bout on the same leg is this much shorter (anti-farming).")]
        [SerializeField, Min(0f)] private float _windedShrinkPerBout = 2f;
        [SerializeField, Min(0f)] private float _windedMinSeconds = 4f;

        [Header("Breakaway stagger")]
        [Tooltip("Shaken off the train it staggers this long (Winded pose), the final chase included; the train keeps " +
                 "the lead it wins meanwhile, s.")]
        [SerializeField, Min(0f)] private float _breakawayStaggerSeconds = 7f;
        [Tooltip("Each following breakaway on the same leg staggers it this much shorter (anti-farming), s.")]
        [SerializeField, Min(0f)] private float _breakawayStaggerShrink = 1.5f;
        [SerializeField, Min(0f)] private float _breakawayStaggerMin = 3f;

        [Header("Mercy (early legs, RouteDifficulty.PersecutorMercy)")]
        [Tooltip("Catches (hugs) on one leg that spend all its mercy: it gives in to newcomers, not to stallers.")]
        [SerializeField, Min(1)] private int _mercyCatches = 3;
        [Tooltip("Extra lag share at full mercy (0.4: lag x1.4).")]
        [SerializeField, Min(0f)] private float _mercyLagBonus = 0.4f;
        [Tooltip("Extra seconds of hug before it devours, at full mercy.")]
        [SerializeField, Min(0f)] private float _mercyGripSeconds = 10f;
        [Tooltip("Extra breakaway stagger share at full mercy (0.5: x1.5).")]
        [SerializeField, Min(0f)] private float _mercyStaggerBonus = 0.5f;

        [Header("Grip stall (a player in the pull)")]
        [Tooltip("While a living player off the train is inside the pull radius, the hug's devour timer runs this fast: " +
                 "the jumper buys the pull time to take them before the train goes.")]
        [SerializeField, Range(0f, 1f)] private float _gripStallRate = 0.5f;
        [Tooltip("At most this many seconds added to one hug by stalling.")]
        [SerializeField, Min(0f)] private float _gripStallMaxSeconds = 12f;

        [Header("Debt recovery")]
        [Tooltip("Lag seconds regained per second when the train runs at twice the schedule pace (scales linearly).")]
        [SerializeField, Min(0f)] private float _debtRecoveryRate = 1.5f;
        [Tooltip("Only while the monster is closer than this, m: recovery is for escaping, not banking.")]
        [SerializeField, Min(0f)] private float _debtRecoveryRange = 300f;
        [Tooltip("Max lag seconds recovered by driving per leg.")]
        [SerializeField, Min(0f)] private float _debtRecoveryMax = 30f;

        [Header("Sacrifice & Sleep")]
        [Tooltip("Ate a player closer than this to the train: backs off first, then sleeps; farther: sleeps at once.")]
        [SerializeField, Min(0f)] private float _retreatNearDistance = 180f;
        [Tooltip("Backs off until this many meters separate it from the train root (beyond the pull radius)...")]
        [SerializeField, Min(0f)] private float _retreatUntilGap = 150f;
        [Tooltip("...but no farther than this from where it started backing off.")]
        [SerializeField, Min(0f)] private float _retreatMaxDistance = 130f;
        [SerializeField, Min(0.1f)] private float _retreatSpeed = 4f;
        [Tooltip("Sleep after a sacrifice (a player eaten), game seconds. This is the crew's head start. Food buys its own " +
                 "sleep (PersecutorFeeding).")]
        [SerializeField, Min(0f)] private float _sleepSeconds = 40f;
        [Tooltip("Each further sacrifice on the same leg works this much weaker (x per sacrifice): a crew cannot buy " +
                 "the leg with bodies. Scales the sleep and the back-off; the route scales it too (SacrificePower).")]
        [SerializeField, Range(0.1f, 1f)] private float _sacrificeRepeatFactor = 0.7f;
        [Tooltip("A sacrifice never works weaker than this share of the base sleep and back-off.")]
        [SerializeField, Range(0.05f, 1f)] private float _sacrificeMinPower = 0.3f;
        [Tooltip("A weakened back-off still ends at least this far from the train, m (out of the pull).")]
        [SerializeField, Min(0f)] private float _retreatMinGap = 70f;

        [Header("Mood")]
        [SerializeField] private Vector2 _moodInterval = new(5f, 11f);
        [SerializeField, Range(0f, 1f)] private float _ponderChance = 0.22f;
        [SerializeField] private Vector2 _ponderSeconds = new(3f, 7f);
        [Tooltip("Closer than this to the train, pondering is twice as likely: hesitation is a chance to escape.")]
        [SerializeField, Min(0f)] private float _hesitateDistance = 120f;
        [SerializeField, Range(0f, 1f)] private float _surgeChance = 0.18f;
        [SerializeField] private Vector2 _surgeSeconds = new(3f, 6f);
        [SerializeField, Range(1f, 4f)] private float _surgeFactor = 2.2f;
        [Tooltip("Surges only when farther than this from the train.")]
        [SerializeField, Min(0f)] private float _surgeMinDistance = 260f;
        [SerializeField, Range(0f, 1f)] private float _ponderAfterSurgeChance = 0.5f;

        [Header("Final approach")]
        [Tooltip("When the leg enters its FinalApproach phase and the monster is farther than this behind the train, it " +
                 "surges until this close, then resumes its schedule from there: every crew gets a finale, m.")]
        [SerializeField, Min(0f)] private float _finalSurgeGap = 200f;
        [Tooltip("Final surge speed, m/s: absolute, so it closes on a cruising train (8.5 m/s) on any leg.")]
        [SerializeField, Min(1f)] private float _finalSurgeSpeed = 15f;
        [Tooltip("Final surge acceleration, m/s².")]
        [SerializeField, Min(0.1f)] private float _finalSurgeAccel = 2f;
        [Tooltip("The final surge gives up after this long, s.")]
        [SerializeField, Min(1f)] private float _finalSurgeMaxSeconds = 90f;

        [Header("Cab range finder")]
        [Tooltip("Server-side readout shown by PersecutorRangeDisplay: lagging jumps and rare false readings.")]
        [SerializeField] private PersecutorRangeReadoutSettings _rangeReadout = new();

        private readonly NetworkVariable<PersecutorLegPlan> _plan = new(
            PersecutorLegPlan.None, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        private readonly NetworkVariable<PersecutorState> _state = new(
            PersecutorState.Lurk, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        private readonly NetworkVariable<double> _stateSince = new(
            0d, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        private readonly NetworkVariable<float> _pathOffset = new(
            0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        private readonly NetworkVariable<float> _height = new(
            0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        private readonly NetworkVariable<float> _speed = new(
            0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        /// <summary>New value per mood event; the body picks a side/pose variant from it.</summary>
        private readonly NetworkVariable<int> _moodSeed = new(
            0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        /// <summary>0 fresh .. 1 spent; the body slumps as it tires (telegraphs the coming Winded).</summary>
        private readonly NetworkVariable<float> _fatigue = new(
            0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        /// <summary>Cab range finder reading in meters from the loco tail; -1 = nothing to show. Changes only on jumps.</summary>
        private readonly NetworkVariable<int> _rangeReadoutMeters = new(
            -1, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        /// <summary>Leg finale running (final surge or chase); the cab range finder blinks and beeps.</summary>
        private readonly NetworkVariable<bool> _finalChaseActive = new(
            false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        /// <summary>Hug seconds before it devours, set at each catch (mercy makes the early ones longer).</summary>
        private readonly NetworkVariable<float> _gripSeconds = new(
            15f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        // Devour: written once at tear-off; after that the DevourPose timeline is identical everywhere.
        private readonly NetworkVariable<Vector3> _devourFrom = new(
            Vector3.zero, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        private readonly NetworkVariable<Quaternion> _devourFromRotation = new(
            Quaternion.identity, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);
        private readonly NetworkVariable<Vector3> _devourTarget = new(
            Vector3.zero, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        public PersecutorLegPlan Plan => _plan.Value;
        public bool HasPlan => _plan.Value.IsValid;
        public PersecutorState State => _state.Value;
        public float StateTime => Mathf.Max(0f, (float)(Now() - _stateSince.Value));
        public float PathOffset => _pathOffset.Value;
        /// <summary>Root height above the rail (climb, roof, fall).</summary>
        public float Height => _height.Value;
        /// <summary>Speed along the path, m/s.</summary>
        public float Speed => _speed.Value;
        public int MoodSeed => _moodSeed.Value;
        public float WallStandOff => _wallStandOff;
        public float MantleRise => _mantleRise;
        public float MantleForward => _mantleForward;
        public float LandSeconds => _landSeconds;
        public float MantleSeconds => _mantleSeconds;
        public int FirstStation => _firstStation;
        public float DevourSeconds => _devourSeconds;
        public float SleepSeconds => _sleepSeconds;
        public float Fatigue => _fatigue.Value;
        /// <summary>Cab range finder reading (host-authoritative, identical on every machine); -1 = show nothing.</summary>
        public int RangeReadoutMeters => _rangeReadoutMeters.Value;
        /// <summary>The leg's final chase has started (replicated).</summary>
        public bool IsFinalChase => _finalChaseActive.Value;
        /// <summary>Hug stand-off behind the train root: path offset gap at contact.</summary>
        public float HugBehindTrain => _hugBehindTrain;

        /// <summary>Lift → fly → shrink: total time from tear-off to the death of the train and its crew.</summary>
        public float DevourDuration => _devourLiftSeconds + _devourFlySeconds + _devourShrinkSeconds;
        public float GameOverPullSeconds => _gameOverPullSeconds;

        /// <summary>0..1 progress of the devour timer (Hug only). Drives train and monster shake.</summary>
        public float GripProgress =>
            _state.Value == PersecutorState.Hug ? Mathf.Clamp01(StateTime / Mathf.Max(1f, _gripSeconds.Value)) : 0f;

        /// <summary>Server: 0..1 how much it gives in now (leg mercy minus the catches already spent).</summary>
        public float Server_Mercy => _legMercy * Mathf.Clamp01(1f - (float)_catches / _mercyCatches);

        /// <summary>Server: hugs on this leg so far.</summary>
        public int Server_Catches => _catches;

        /// <summary>The train can no longer be saved: Devour or Devoured.</summary>
        public bool IsTrainDoomed => _state.Value is PersecutorState.Devour or PersecutorState.Devoured;

        /// <summary>Void point the train is pulled into (frozen at tear-off).</summary>
        public Vector3 DevourTarget => _devourTarget.Value;

        /// <summary>
        /// Train root pose t seconds after tear-off: one formula shared by server, clients, players aboard and the
        /// monster's arms. Scale goes to 0 at the end; returns false once the train is gone.
        /// </summary>
        public bool TryGetDevourPose(float t, out Vector3 position, out Quaternion rotation, out float scale)
        {
            Vector3 from = _devourFrom.Value;
            Quaternion fromRot = _devourFromRotation.Value;
            // The train root is at floor center; the cabin, not the undercarriage, should enter the Void.
            Vector3 rootTarget = _devourTarget.Value - Vector3.up * 2f;

            float lift = Mathf.Clamp01(t / _devourLiftSeconds);
            float fly = Mathf.Clamp01((t - _devourLiftSeconds) / _devourFlySeconds);
            float shrink = Mathf.Clamp01((t - _devourLiftSeconds - _devourFlySeconds) / _devourShrinkSeconds);

            Vector3 lifted = from + Vector3.up * (3f * Mathf.SmoothStep(0f, 1f, lift));
            float shake = (1f - fly) * lift;
            Vector3 jolt = new Vector3(Mathf.Sin(t * 37f), Mathf.Sin(t * 29f + 1f), Mathf.Sin(t * 41f + 2f)) * (0.25f * shake);

            float e = fly * fly * (3f - 2f * fly);
            position = Vector3.Lerp(lifted, rootTarget, e) + Vector3.up * (4f * Mathf.Sin(Mathf.PI * fly)) + jolt;

            Quaternion tumble = Quaternion.Euler(-35f * e - 6f * lift, 20f * e, 25f * e + 3f * Mathf.Sin(t * 23f) * shake);
            Quaternion spin = Quaternion.Euler(0f, 220f * shrink * shrink, 0f);
            rotation = fromRot * tumble * spin;

            scale = Mathf.Lerp(1f, 0.02f, shrink * shrink);
            return t < DevourDuration;
        }

        /// <summary>Path is cached on first sight of the train: the body and hole still need it after the train dies.</summary>
        public TrainPath Path => _train != null && _train.Path != null ? _train.Path : _path;
        public TrainAuthority Train => _train;

        /// <summary>Travel direction along the path at the current offset.</summary>
        public Vector3 AdvanceDirection
        {
            get
            {
                TrainPath path = Path;
                return path != null ? path.GetRotation(_pathOffset.Value) * Vector3.forward : transform.forward;
            }
        }

        /// <summary>Close-in sprint seconds for the leg departing from the given station.</summary>
        public float StaminaFor(int station)
        {
            int legs = Mathf.Max(0, station - _firstStation);
            return Mathf.Min(_staminaMax, _staminaFirstLeg + _staminaGrowPerStation * legs);
        }

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private IDisposable _trainSubscription;
        private TrainAuthority _train;
        private TrainPath _path;

        // Server only.
        private PersecutorLegPlan _pendingPlan = PersecutorLegPlan.None;
        private float _legTime;
        private float _s;
        private float _h;
        private float _v;
        private float _vy;
        private float _stateTimer;
        private float _stateDuration;
        private float _nextMoodIn;
        private bool _frustratePending;
        private float _breakTimer;
        private float _retreatFrom;
        /// <summary>Length of the current (or queued, while retreating) sleep: a sacrifice's _sleepSeconds or what food bought.</summary>
        private float _sleepDuration;
        private System.Random _rng;
        private float _staminaFull;
        private float _stamina;
        private int _windedBouts;
        private int _breakaways;
        private int _catches;
        private float _legMercy;
        private int _sacrifices;
        private float _retreatScale = 1f;
        private float _gripBase;
        private float _gripStall;
        private VoidHorizon _horizon;
        /// <summary>Seconds added to plan.LagSeconds by debt recovery and Winded re-anchoring. Only grows.</summary>
        private float _lagBonus;
        private float _debtRecovered;
        private PersecutorRangeReadout _readout;
        private StationDirector _stations;
        private bool _finalSurgeDone;
        private bool _finalSurge;
        private bool _finalChase;

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            _trainSubscription = _registry.Value.Slot<TrainAuthority>().Bind(t =>
            {
                _train = t;
                if (t.Path != null) _path = t.Path;
                return () => _train = null;
            });

            if (IsServer && _pendingPlan.IsValid)
            {
                PersecutorLegPlan plan = _pendingPlan;
                if (plan.LagSeconds <= 0f && Stations != null) plan.LagSeconds = Stations.Difficulty.LagSeconds(plan.Station);
                _plan.Value = plan;

                _rng = new System.Random(unchecked(plan.Station * 7919 + (int)NetworkObjectId * 104729));
                _legTime = 0f;
                _s = plan.WallOffset - _wallStandOff;
                _h = 0f;
                _v = 0f;
                _nextMoodIn = Range(_moodInterval);
                _staminaFull = _stamina = StaminaFor(plan.Station);
                _windedBouts = _breakaways = _catches = _sacrifices = 0;
                _retreatScale = 1f;
                _legMercy = Stations != null ? Stations.Difficulty.PersecutorMercy(plan.Station) : 0f;
                _gripSeconds.Value = _gripBase = _devourSeconds;
                _gripStall = 0f;
                _lagBonus = _debtRecovered = 0f;
                _readout = new PersecutorRangeReadout(_rangeReadout, new System.Random(_rng.Next()));
                _finalSurgeDone = _finalSurge = _finalChase = false;
                _finalChaseActive.Value = false;
                SetState(PersecutorState.Lurk);
                Publish();

                Debug.Log($"[{nameof(PersecutorMonster)}] 🗿 Spawned behind station {plan.Station}: roof {plan.RoofHeight:F0} m, " +
                          $"leg {plan.GhostMeters:F0} m / {plan.ScheduleSeconds:F0} s, lag {plan.LagSeconds:F0} s.", this);
            }

            _registry.Value.Register(this);
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            _trainSubscription?.Dispose();
            _trainSubscription = null;
            if (_registry.IsValueCreated) _registry.Value.Unregister(this);
        }

        /// <summary>Server-only, BEFORE Spawn: the leg plan. LagSeconds ≤ 0 means use the monster's settings.</summary>
        public void Server_Prepare(PersecutorLegPlan plan) => _pendingPlan = plan;

        /// <summary>Server-only: the train started pulling into a station; stand there frustrated until despawn.</summary>
        public void Server_Frustrate()
        {
            if (!IsServer) return;
            if (IsTrainDoomed) return; // the Void already has the train; stations don't cancel that
            if (_state.Value is PersecutorState.RoofWalk or PersecutorState.Pursue or PersecutorState.Ponder or PersecutorState.Surge
                or PersecutorState.Hug or PersecutorState.Retreat or PersecutorState.Sleep or PersecutorState.Winded)
                SetState(PersecutorState.Frustrated);
            else if (_state.Value != PersecutorState.Frustrated)
                _frustratePending = true; // let climb/fall finish; frustrate once it is on its feet
        }

        /// <summary>
        /// Server-only: the hole consumed a player (VoidExposureState reports every horizon death, including dev
        /// auto-respawn). Before tear-off this is a sacrifice: the monster lets go and sleeps.
        /// </summary>
        public void Server_OnPlayerConsumed(Vector3 where)
        {
            if (!IsServer || !IsSpawned) return;
            if (_state.Value is not (PersecutorState.Pursue or PersecutorState.Ponder or PersecutorState.Surge
                or PersecutorState.Hug or PersecutorState.Sleep or PersecutorState.Retreat or PersecutorState.Winded))
                return;

            float power = Server_SacrificePower;
            _sacrifices++;
            Debug.Log($"[{nameof(PersecutorMonster)}] 🩸 Player consumed at {where} — {DistanceToTrain():F0} m from the train, " +
                      $"releasing it (sacrifice {_sacrifices}, power {power:F2}).", this);
            // A sacrifice restarts the (scaled) sleep, but never cuts short a longer one bought with food.
            float remaining = _state.Value is PersecutorState.Sleep ? _sleepDuration - _stateTimer
                : _state.Value is PersecutorState.Retreat ? _sleepDuration : 0f;
            GoToSleep(Mathf.Max(_sleepSeconds * power, remaining), power);
        }

        /// <summary>
        /// Server: strength of the NEXT sacrifice: route curve (early legs stronger, floored) x repeat decay on this leg,
        /// never below _sacrificeMinPower.
        /// </summary>
        public float Server_SacrificePower
        {
            get
            {
                float route = Stations != null ? Stations.Difficulty.SacrificePower(_plan.Value.Station) : 1f;
                return Mathf.Max(_sacrificeMinPower, route * Mathf.Pow(_sacrificeRepeatFactor, _sacrifices));
            }
        }

        /// <summary>Server: sacrifices on this leg so far.</summary>
        public int Server_Sacrifices => _sacrifices;

        /// <summary>True while food can still put it to sleep or deepen its sleep (hunting, hugging, backing off, asleep).</summary>
        public bool CanBeSated => _state.Value is PersecutorState.Pursue or PersecutorState.Ponder or PersecutorState.Surge
            or PersecutorState.Hug or PersecutorState.Winded or PersecutorState.Retreat or PersecutorState.Sleep;

        /// <summary>Server: seconds of sleep left (Sleep), or queued behind the retreat (Retreat); 0 otherwise.</summary>
        public float Server_SleepRemaining => _state.Value switch
        {
            PersecutorState.Sleep => Mathf.Max(0f, _sleepDuration - _stateTimer),
            PersecutorState.Retreat => _sleepDuration,
            _ => 0f,
        };

        /// <summary>
        /// Server-only: the Void ate food worth <paramref name="seconds"/> of sleep (PersecutorFeeding decides the worth).
        /// Asleep or backing off: the sleep grows. Otherwise it lets go like after a sacrifice and sleeps that long.
        /// </summary>
        public void Server_Sate(float seconds)
        {
            if (!IsServer || !IsSpawned || seconds <= 0f || !CanBeSated) return;
            if (_state.Value is PersecutorState.Sleep or PersecutorState.Retreat)
            {
                _sleepDuration += seconds;
                Debug.Log($"[{nameof(PersecutorMonster)}] 🍖 Fed while {_state.Value}: +{seconds:F1} s, {Server_SleepRemaining:F1} s of sleep left.", this);
                return;
            }
            Debug.Log($"[{nameof(PersecutorMonster)}] 🍖 Fed: sleeps {seconds:F1} s.", this);
            GoToSleep(seconds);
        }

        /// <summary>Close to the train it backs off first, then sleeps <paramref name="seconds"/>; far, it sleeps at once.</summary>
        private void GoToSleep(float seconds, float retreatScale = 1f)
        {
            _sleepDuration = seconds;
            if (DistanceToTrain() <= _retreatNearDistance && _state.Value is not (PersecutorState.Sleep or PersecutorState.Retreat))
            {
                _retreatFrom = _s;
                _retreatScale = retreatScale;
                SetState(PersecutorState.Retreat);
            }
            else if (_state.Value != PersecutorState.Retreat)
            {
                SetState(PersecutorState.Sleep);
            }
        }

        private void Update()
        {
            if (!IsServer || !IsSpawned || !_plan.Value.IsValid) return;

            float dt = Time.deltaTime;
            if (dt <= 0f) return;
            _legTime += dt;
            _stateTimer += dt;

            PersecutorLegPlan plan = _plan.Value;
            switch (_state.Value)
            {
                case PersecutorState.Lurk:
                    if (_stateTimer >= _lurkSeconds) SetState(PersecutorState.Climb);
                    break;

                case PersecutorState.Climb:
                    _h += _climbSpeed * dt;
                    if (_h >= plan.RoofHeight - _mantleRise)
                    {
                        _h = plan.RoofHeight - _mantleRise;
                        SetState(PersecutorState.Mantle);
                    }
                    break;

                case PersecutorState.Mantle:
                {
                    float t = Mathf.Clamp01(_stateTimer / _mantleSeconds);
                    float rise = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / 0.7f));
                    float over = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01((t - 0.25f) / 0.75f));
                    _h = plan.RoofHeight - _mantleRise * (1f - rise);
                    _s = plan.WallOffset - _wallStandOff + (_wallStandOff + _mantleForward) * over;
                    if (t >= 1f) EnterStanding(PersecutorState.RoofWalk);
                    break;
                }

                case PersecutorState.RoofWalk:
                    _h = plan.RoofHeight;
                    _v = Approach(_v, _roofWalkSpeed, dt);
                    _s += _v * dt;
                    if (_s >= plan.RoofEndOffset)
                    {
                        _vy = 0f;
                        SetState(PersecutorState.Fall);
                    }
                    break;

                case PersecutorState.Fall:
                    _vy -= Gravity * dt;
                    _h += _vy * dt;
                    _s += _v * dt;
                    if (_h <= 0f)
                    {
                        _h = 0f;
                        SetState(PersecutorState.Land);
                    }
                    break;

                case PersecutorState.Land:
                    _v = Mathf.MoveTowards(_v, 0f, 6f * dt);
                    _s += _v * dt;
                    if (_stateTimer >= _landSeconds) EnterStanding(PersecutorState.Pursue);
                    break;

                case PersecutorState.Pursue:
                {
                    float speed = ScheduleSpeed(plan);
                    float distance = DistanceToTrain();
                    if (distance < _closeInDistance) speed = Mathf.Max(speed, SchedulePace(plan) * _catchUpFactor);
                    if (_finalChase) speed = Mathf.Max(speed, FinalChaseSpeed(plan));
                    // Any run above schedule pace near the train is a sprint (close-in or schedule catch-up). The final
                    // chase never tires: Winded is the mid-leg reprieve, not the finale's.
                    bool sprinting = !_finalChase && distance < _staminaRange && speed > SchedulePace(plan) * 1.05f;
                    // Tires only chasing a fleeing train; closing on a slow or stopped one costs nothing (and refills nothing).
                    bool fleeing = _train != null && _train.ServerSpeed > _gripBreakSpeed;
                    if (!sprinting || fleeing) TickStamina(sprinting, dt);
                    TickDebtRecovery(plan, dt);
                    if (_stamina <= 0f && !_finalChase) { BeginWinded(); break; }
                    if (TryBeginFinalSurge()) break;
                    MoveAlongRail(speed, dt);
                    if (_state.Value == PersecutorState.Pursue && !_finalChase) TickMood(plan, dt);
                    break;
                }

                case PersecutorState.Winded:
                    _h = 0f;
                    _v = Approach(_v, 0f, dt);
                    _s += _v * dt;
                    if (_stateTimer >= _stateDuration)
                    {
                        // Resume from where it stands: the train it failed to catch keeps its lead. The anchor sits
                        // back by the run-up distance so it walks off at pace instead of sprinting to its own ghost.
                        float pace = SchedulePace(plan);
                        ReanchorScheduleAt(plan, _s - pace * pace / (2f * _accel));
                        // An exhausted bout refills it; a breakaway stagger keeps the stamina it had left.
                        if (_stamina <= 0f) _stamina = _staminaFull;
                        SetState(PersecutorState.Pursue);
                    }
                    break;

                case PersecutorState.Ponder:
                    TickStamina(false, dt);
                    TickDebtRecovery(plan, dt);
                    if (TryBeginFinalSurge()) break;
                    MoveAlongRail(0f, dt);
                    if (_stateTimer >= _stateDuration) SetState(PersecutorState.Pursue);
                    break;

                case PersecutorState.Surge when _finalSurge:
                    MoveAlongRail(_finalSurgeSpeed, dt, _finalSurgeAccel);
                    if (_state.Value == PersecutorState.Surge
                        && (DistanceToTrain() <= _finalSurgeGap || _stateTimer >= _finalSurgeMaxSeconds))
                    {
                        _finalSurge = false;
                        ForceScheduleAt(plan, _s);
                        SetState(PersecutorState.Pursue);
                    }
                    break;

                case PersecutorState.Surge:
                    MoveAlongRail(SchedulePace(plan) * _surgeFactor, dt);
                    if (_stateTimer >= _stateDuration || DistanceToTrain() < _surgeMinDistance * 0.6f)
                    {
                        if (Roll() < _ponderAfterSurgeChance) BeginPonder();
                        else SetState(PersecutorState.Pursue);
                    }
                    break;

                case PersecutorState.Frustrated:
                    // Height is left alone: frustration may catch it on the station roof.
                    _v = Approach(_v, 0f, dt);
                    _s += _v * dt;
                    if (_h > 0f) _s = Mathf.Min(_s, plan.RoofEndOffset - 3f);
                    break;

                case PersecutorState.Hug:
                    // Breaking out of the grip is the first lap of the escape: the fleeing train drains it here too.
                    if (_train != null && _train.ServerSpeed > _gripBreakSpeed) TickStamina(true, dt);
                    TickHug(dt);
                    break;

                case PersecutorState.Retreat:
                    _h = 0f;
                    _v = Approach(_v, -_retreatSpeed, dt);
                    _s += _v * dt;
                    if (DistanceToTrain() >= Mathf.Max(_retreatMinGap, _retreatUntilGap * _retreatScale)
                        || _retreatFrom - _s >= Mathf.Max(_retreatMinGap, _retreatMaxDistance * _retreatScale))
                        SetState(PersecutorState.Sleep);
                    break;

                case PersecutorState.Sleep:
                    TickStamina(false, dt);
                    _h = 0f;
                    _v = Approach(_v, 0f, dt);
                    _s += _v * dt;
                    if (_stateTimer >= _sleepDuration) SetState(PersecutorState.Pursue);
                    break;

                case PersecutorState.Devour:
                    _v = 0f;
                    if (_stateTimer >= DevourDuration) ServerDestroyTrain();
                    break;

                case PersecutorState.Devoured:
                    _v = 0f;
                    if (!DevLaunchSettingsSO.DefeatDisabledActive
                        && _stateTimer >= Mathf.Max(_gameOverForceKillSeconds, _gameOverPullSeconds)) ServerKillStragglers();
                    break;
            }

            TickRangeReadout(dt);
            Publish();
        }

        /// <summary>Server: the cab range finder reading, replicated only when the shown meter changes.</summary>
        private void TickRangeReadout(float dt)
        {
            int meters;
            switch (_state.Value)
            {
                // Not on the roof yet (the finder stays blank until it is), or out of the chase.
                case PersecutorState.Lurk or PersecutorState.Climb or PersecutorState.Mantle
                    or PersecutorState.Frustrated or PersecutorState.Devoured:
                    _readout.Reset();
                    meters = -1;
                    break;
                case PersecutorState.Hug or PersecutorState.Devour:
                    _readout.Reset();
                    meters = 0;
                    break;
                default:
                    float real = Mathf.Max(0f, DistanceToTrain() - _hugBehindTrain);
                    meters = float.IsInfinity(real) ? -1 : Mathf.RoundToInt(_readout.Tick(real, dt));
                    break;
            }
            if (meters != _rangeReadoutMeters.Value) _rangeReadoutMeters.Value = meters;
        }

        /// <summary>Back on its feet: if the train is already pulling in, go straight to Frustrated.</summary>
        private void EnterStanding(PersecutorState next)
        {
            if (_frustratePending)
            {
                _frustratePending = false;
                next = PersecutorState.Frustrated;
            }
            SetState(next);
        }

        private float SchedulePace(PersecutorLegPlan plan) =>
            plan.ScheduleSeconds > 0f ? plan.GhostMeters / plan.ScheduleSeconds * _paceFraction : 0f;

        /// <summary>Where the monster "should" be according to its schedule.</summary>
        private float GhostOffset(PersecutorLegPlan plan)
        {
            if (plan.ScheduleSeconds <= 0f) return plan.GhostStart;
            float t = (_legTime - BaseLag(plan) - _lagBonus) / plan.ScheduleSeconds * _paceFraction;
            return plan.GhostStart + plan.GhostMeters * Mathf.Clamp01(t);
        }

        /// <summary>The leg's lag scaled by the leg tension (LegPacing): full at the start, shrinking toward the end.</summary>
        private float BaseLag(PersecutorLegPlan plan) =>
            plan.LagSeconds * (1f + _mercyLagBonus * Server_Mercy)
                            * Mathf.Lerp(1f, _lagAtFullTension, Stations != null ? Stations.Server_Tension : 0f);

        /// <summary>
        /// From FinalApproach to the station the schedule no longer holds it back: it pursues at least this fast (route
        /// difficulty, above the train's cruise and below its boost), without tiring, pondering or mood surges.
        /// </summary>
        private float FinalChaseSpeed(PersecutorLegPlan plan) =>
            Stations != null ? Stations.Difficulty.FinalChaseSpeed(plan.Station) : DefaultFinalChaseSpeed;

        private const float DefaultFinalChaseSpeed = 10f;

        private StationDirector Stations
        {
            get
            {
                if (_stations == null || !_stations.IsSpawned) _registry.Value.TryGetFirst(out _stations);
                return _stations;
            }
        }

        /// <summary>Total schedule lag that puts the ghost at <paramref name="offset"/> right now.</summary>
        private bool TryLagFor(PersecutorLegPlan plan, float offset, out float lagTotal)
        {
            lagTotal = 0f;
            if (plan.ScheduleSeconds <= 0f || plan.GhostMeters <= 0f || _paceFraction <= 0f) return false;
            float fraction = Mathf.Clamp01((offset - plan.GhostStart) / plan.GhostMeters);
            lagTotal = _legTime - fraction * plan.ScheduleSeconds / _paceFraction;
            return true;
        }

        /// <summary>Moves its schedule back so the ghost is at <paramref name="offset"/> now. Never moves it forward.</summary>
        private void ReanchorScheduleAt(PersecutorLegPlan plan, float offset)
        {
            if (TryLagFor(plan, offset, out float lagTotal)) _lagBonus = Mathf.Max(_lagBonus, lagTotal - BaseLag(plan));
        }

        /// <summary>Puts its schedule exactly at <paramref name="offset"/>, forward or back (final surge).</summary>
        private void ForceScheduleAt(PersecutorLegPlan plan, float offset)
        {
            if (TryLagFor(plan, offset, out float lagTotal)) _lagBonus = lagTotal - BaseLag(plan);
        }

        /// <summary>
        /// Leg pacing finale: once per leg, entering FinalApproach while far behind, it surges up to _finalSurgeGap and
        /// then keeps its schedule from there. A crew that never let it near still gets the last run to the station.
        /// </summary>
        private bool TryBeginFinalSurge()
        {
            if (_finalSurgeDone || Stations == null || Stations.Server_PacingPhase != LegPacingPhase.FinalApproach) return false;
            _finalSurgeDone = true;
            _finalChase = _finalChaseActive.Value = true; // every crew gets the chase, whether or not it needs the surge first
            _stamina = _staminaFull;
            float distance = DistanceToTrain();
            if (float.IsInfinity(distance) || distance <= _finalSurgeGap) return false;

            Debug.Log($"[{nameof(PersecutorMonster)}] 🏁 Final approach: surging from {distance:F0} m to {_finalSurgeGap:F0} m.", this);
            _moodSeed.Value = _rng.Next();
            SetState(PersecutorState.Surge);
            _finalSurge = true;
            return true;
        }

        /// <summary>Sprint drains, anything else refills; published as fatigue for the body.</summary>
        private void TickStamina(bool sprinting, float dt)
        {
            _stamina = sprinting
                ? _stamina - dt
                : Mathf.Min(_staminaFull, _stamina + _staminaFull / _staminaRefillSeconds * dt);
        }

        /// <summary>A train outrunning the schedule pace while hunted pays off lateness, capped per leg.</summary>
        private void TickDebtRecovery(PersecutorLegPlan plan, float dt)
        {
            if (_train == null || _debtRecovered >= _debtRecoveryMax || DistanceToTrain() > _debtRecoveryRange) return;
            float pace = SchedulePace(plan);
            if (pace <= 0f) return;
            float excess = Mathf.Clamp01((_train.ServerSpeed - pace) / pace);
            float gain = Mathf.Min(_debtRecoveryMax - _debtRecovered, _debtRecoveryRate * excess * dt);
            _lagBonus += gain;
            _debtRecovered += gain;
        }

        private void BeginWinded()
        {
            _stateDuration = Mathf.Max(_windedMinSeconds, _windedSeconds - _windedShrinkPerBout * _windedBouts);
            _windedBouts++;
            _moodSeed.Value = _rng.Next();
            SetState(PersecutorState.Winded);
        }

        /// <summary>Shaken off the train: Winded pose for a while, shorter with each breakaway, longer with mercy.</summary>
        private void BeginStagger()
        {
            float seconds = Mathf.Max(_breakawayStaggerMin, _breakawayStaggerSeconds - _breakawayStaggerShrink * _breakaways);
            _stateDuration = seconds * (1f + _mercyStaggerBonus * Server_Mercy);
            _breakaways++;
            _moodSeed.Value = _rng.Next();
            SetState(PersecutorState.Winded);
        }

        private float ScheduleSpeed(PersecutorLegPlan plan)
        {
            float pace = SchedulePace(plan);
            if (pace <= 0f) return 0f;
            float behind = GhostOffset(plan) - _s; // > 0: behind its own schedule
            float factor = 1f + behind / (pace * _responseSeconds);
            return pace * Mathf.Clamp(factor, _aheadFactor, _catchUpFactor);
        }

        /// <summary>Steps along the rails with accel/decel; on reaching the tail of a slow train it hugs.</summary>
        private void MoveAlongRail(float targetSpeed, float dt, float accel = -1f)
        {
            _h = 0f;
            targetSpeed *= AnomalyEffects.PersecutorSpeedMultiplier(_registry.Value) * LegConditions.PersecutorSpeed(_registry.Value);
            _v = accel > 0f && targetSpeed > _v ? Mathf.MoveTowards(_v, targetSpeed, accel * dt) : Approach(_v, targetSpeed, dt);

            float limit = TrainHoldLimit();
            if (_s + _v * dt > limit)
            {
                _s = Mathf.Max(_s, limit);
                float trainSpeed = _train != null ? Mathf.Max(0f, _train.ServerSpeed) : 0f;
                _v = Mathf.Min(_v, trainSpeed);
                if (_state.Value is PersecutorState.Pursue or PersecutorState.Surge && trainSpeed <= _gripBreakSpeed)
                {
                    _breakTimer = 0f;
                    // Mercy is read before this catch spends its share: the first hug of a leg is the softest.
                    _gripSeconds.Value = _gripBase = _devourSeconds + _mercyGripSeconds * Server_Mercy;
                    _gripStall = 0f;
                    _catches++;
                    SetState(PersecutorState.Hug);
                }
                return;
            }
            _s += _v * dt;
        }

        /// <summary>
        /// Hugging: rides along pressed against the train. Only speed shakes it off (above _gripBreakSpeed for
        /// longer than _breakawaySeconds); a slow train does not reset the timer.
        /// </summary>
        private void TickHug(float dt)
        {
            _h = 0f;
            float trainSpeed = _train != null ? Mathf.Max(0f, _train.ServerSpeed) : 0f;
            _breakTimer = trainSpeed > _gripBreakSpeed ? _breakTimer + dt : Mathf.Max(0f, _breakTimer - dt);

            if (_breakTimer >= _breakawaySeconds)
            {
                // Arms slipped: it staggers (even in the final chase), the train keeps the lead it wins meanwhile,
                // then it resumes its schedule from where it stands; the devour timer resets.
                _v = Mathf.Min(trainSpeed, _gripBreakSpeed) * 0.6f;
                _s += _v * dt;
                _stamina -= _breakawayStaminaCost;
                BeginStagger();
                Debug.Log($"[{nameof(PersecutorMonster)}] 🚂 Train broke away at {trainSpeed:F1} m/s: staggered " +
                          $"{_stateDuration:F1} s (catch {_catches}, mercy {Server_Mercy:F2}).", this);
                return;
            }

            _v = trainSpeed;
            _s = TrainHoldLimit();

            // A player off the train inside the pull slows the devour: time for the pull to take them (sacrifice).
            if (_gripStall < _gripStallMaxSeconds && AnyPlayerInPull())
            {
                _gripStall = Mathf.Min(_gripStallMaxSeconds, _gripStall + dt * (1f - _gripStallRate));
                // Replicated in 0.2 s steps: clients draw GripProgress from it.
                if (_gripBase + _gripStall - _gripSeconds.Value >= 0.2f || _gripStall >= _gripStallMaxSeconds)
                    _gripSeconds.Value = _gripBase + _gripStall;
            }

            if (_stateTimer >= _gripBase + _gripStall) ServerBeginDevour();
        }

        /// <summary>Server: a living player outside the train's boarding zones is inside the Void's pull radius.</summary>
        private bool AnyPlayerInPull()
        {
            if (_horizon == null) _horizon = GetComponent<VoidHorizon>();
            if (_horizon == null) return false;
            Vector3 center = _horizon.WorldPosition;
            float radiusSq = _horizon.PullStartRadius * _horizon.PullStartRadius;
            foreach (PlayerHealth health in _registry.Value.GetAll<PlayerHealth>())
            {
                if (health == null || !health.IsSpawned || health.IsDead) continue;
                Vector3 position = health.transform.position;
                if ((position - center).sqrMagnitude > radiusSq) continue;
                if (_train != null && _train.IsInsideAnyBoardingZone(position)) continue;
                return true;
            }
            return false;
        }

        /// <summary>Timer expired: train pose and Void point are frozen once; the timeline runs locally everywhere.</summary>
        private void ServerBeginDevour()
        {
            if (_train == null) return;
            var horizon = GetComponent<VoidHorizon>();
            _devourFrom.Value = _train.transform.position;
            _devourFromRotation.Value = _train.transform.rotation;
            _devourTarget.Value = horizon != null ? horizon.WorldPosition : transform.position + Vector3.up * 22f;
            // Stop the train in place so neither stations nor the end of the path can trigger.
            _train.Server_SetAutopilot(0f, _train.ServerPathOffset, 1000f);
            _v = 0f;
            SetState(PersecutorState.Devour);
        }

        private void ServerDestroyTrain()
        {
            if (_train != null && _train.IsSpawned)
            {
                Debug.Log($"[{nameof(PersecutorMonster)}] ☠️ The train is gone. Game over.", this);
                // In-scene object: Despawn(true) would Destroy it (NGO warning). Keep it, hide it on the server (clients deactivate it themselves).
                var trainObject = _train.NetworkObject;
                bool inScene = trainObject.InScenePlaced;
                trainObject.Despawn(!inScene);
                if (inScene) trainObject.gameObject.SetActive(false);
            }
            SetState(PersecutorState.Devoured);
        }

        /// <summary>The owner-side pull normally claims each death; this ends the run for bodies whose claim never came.</summary>
        private void ServerKillStragglers()
        {
            if (!ServiceLocator.TryResolve(out IRuntimeRegistry registry)) return;
            foreach (PlayerHealth health in registry.GetAll<PlayerHealth>())
            {
                if (health == null || !health.IsSpawned || health.IsDead) continue;
                Debug.Log($"[{nameof(PersecutorMonster)}] Player {health.OwnerClientId} never reached the Void: killed by the server.", this);
                health.Server_Kill(PlayerDeathCause.GameOverPull);
            }
        }

        private float TrainHoldLimit() => _train != null ? _train.ServerPathOffset - _hugBehindTrain : float.PositiveInfinity;

        private float DistanceToTrain() => _train != null ? _train.ServerPathOffset - _s : float.PositiveInfinity;

        private float Approach(float v, float target, float dt) =>
            Mathf.MoveTowards(v, target, (target > v ? _accel : _decel) * dt);

        private void TickMood(PersecutorLegPlan plan, float dt)
        {
            _nextMoodIn -= dt;
            if (_nextMoodIn > 0f) return;
            _nextMoodIn = Range(_moodInterval);

            float distance = DistanceToTrain();
            float behind = GhostOffset(plan) - _s;

            if (distance > _surgeMinDistance && Roll() < _surgeChance)
            {
                _stateDuration = Range(_surgeSeconds);
                _moodSeed.Value = _rng.Next();
                SetState(PersecutorState.Surge);
                return;
            }

            float chance = _ponderChance;
            if (behind < 0f) chance *= 1.6f;                         // ahead of schedule: can afford it
            if (distance < _hesitateDistance) chance *= 2f;          // hesitating up close gives the crew a chance
            if (behind > SchedulePace(plan) * _responseSeconds) chance *= 0.3f; // far behind: no time to think
            if (Roll() < chance) BeginPonder();
        }

        private void BeginPonder()
        {
            _stateDuration = Range(_ponderSeconds);
            _moodSeed.Value = _rng.Next();
            SetState(PersecutorState.Ponder);
        }

        private void SetState(PersecutorState state)
        {
            if (state != _state.Value)
                Debug.Log($"[{nameof(PersecutorMonster)}] 🗿 {_state.Value} → {state} (leg t {_legTime:F0} s, " +
                          $"{DistanceToTrain():F0} m behind the train)", this);
            _state.Value = state;
            _stateSince.Value = Now();
            _stateTimer = 0f;
            if (state != PersecutorState.Surge) _finalSurge = false; // e.g. caught a stopped train mid-surge
        }

        private void Publish()
        {
            _pathOffset.Value = _s;
            float fatigue = _staminaFull > 0f ? 1f - Mathf.Clamp01(_stamina / _staminaFull) : 0f;
            if (Mathf.Abs(fatigue - _fatigue.Value) > 0.05f || (fatigue == 0f) != (_fatigue.Value == 0f)) _fatigue.Value = fatigue;
            _height.Value = _h;
            _speed.Value = _state.Value is PersecutorState.Fall or PersecutorState.Retreat ? _v : Mathf.Max(0f, _v);
        }

        private float Roll() => (float)_rng.NextDouble();
        private float Range(Vector2 range) => Mathf.Lerp(range.x, Mathf.Max(range.x, range.y), Roll());

        private double Now() => GameClock.ServerNow(NetworkManager);
    }
}
