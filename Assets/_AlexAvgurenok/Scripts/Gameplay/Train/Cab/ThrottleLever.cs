using Avgurenok.API;
using Unity.Scripting.LifecycleManagement;
using System;
using System.Collections;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>Why the cab lever is locked (the notice on a press). Serialized over the network: append only.</summary>
    public enum LeverLockReason : byte
    {
        Station = 0,
        TrackBlocked = 1,
    }

    /// <summary>
    /// Physical speed lever in the locomotive cab with four notches, bottom to top: STOP (full stop), SLOW (crawl),
    /// MEDIUM, MAX. Each press steps one notch down and wraps around: MAX -> MEDIUM -> SLOW -> STOP -> MAX.
    /// The server owns the notch; a press is just a request. Every peer swings the arm itself toward the new notch
    /// (STOP -> MAX travels the whole way up) and clicks once when it parks there.
    ///
    /// Stations (StationDirector drives the gate): the train spawns and arrives at STOP with the lever locked.
    /// Once departure is allowed the lever unlocks in depart mode: STOP -> MEDIUM needs E held for HoldSeconds.
    /// The server re-checks the gate, distance, life and the hold time it measured itself before accepting,
    /// then raises ServerDepartRequested. The host's own request is applied without those checks.
    ///
    /// The first departure (it starts the session) also needs a stoked furnace: the train starts cold at 0, and until the
    /// gauge reaches _firstDeparturePressure, E on the lever only shows a notice on the bottom line and the server refuses.
    /// Dev auto start and the depart cheat bypass it (they top the boiler up instead).
    /// </summary>
    public class ThrottleLever : NetworkBehaviour, IInteractable, IHoldInteractable, IInteractionPrompt, IWorldMarkable, IRuntimable
    {
        public const int StopNotch = 0;
        public const int SlowNotch = 1;
        public const int MediumNotch = 2;
        public const int MaxNotch = 3;
        public const int NotchCount = 4;

        [NoAutoStaticsCleanup] private static readonly float[] DefaultNotchThrottles = { -1f, -0.7f, 0f, 1f };
        [NoAutoStaticsCleanup] private static readonly float[] DefaultNotchVisuals = { -1f, -0.46f, 0f, 1f };

        [Header("Notches")]
        [Tooltip("Throttle value of each notch, bottom to top: STOP / SLOW / MEDIUM / MAX. " +
                 "-1 = standstill, 0 = base speed, 1 = boost; SLOW -0.7 = 30 % of base speed.")]
        [SerializeField] private float[] _notchThrottles = (float[])DefaultNotchThrottles.Clone();
        [Tooltip("Arm deflection of each notch in units of _visualAngleRange, bottom to top: STOP / SLOW / MEDIUM / MAX. " +
                 "Matches the cab decals (SLOW sits 46 % of the way from MEDIUM down to STOP).")]
        [SerializeField] private float[] _notchVisuals = (float[])DefaultNotchVisuals.Clone();
        [Tooltip("Seconds the arm takes to swing one unit of deflection (MEDIUM -> MAX). Doubles as the creak length.")]
        [SerializeField, Range(0.05f, 1f)] private float _swingDuration = 0.25f;

        [Header("Departure Validation")]
        [Tooltip("Server: max distance from the lever to the requesting player, meters.")]
        [SerializeField, Min(0.5f)] private float _maxDepartDistance = 4f;
        [Tooltip("Server: the hold it measured may fall short of the required one by this much (RPC jitter), seconds.")]
        [SerializeField, Range(0f, 1f)] private float _holdTimeTolerance = 0.3f;

        [Header("First Departure")]
        [Tooltip("Bottom-line notice when the furnace is not stoked enough yet. {0} = pressure now, {1} = required.")]
        [SerializeField] private string _fuelGateNotice = "DEPARTURE DENIED. FURNACE PRESSURE {0} OF {1} REQUIRED.";
        [SerializeField] private Color _fuelGateNoticeInk = new(0.66f, 0.14f, 0.11f, 1f);
        [SerializeField, Min(1f)] private float _fuelGateNoticeSeconds = 6f;
        [Tooltip("Fallback only: the leg rules (StationDirector -> LegRulesSO) set the real value.")]
        [SerializeField, Range(0f, 100f)] private float _firstDeparturePressure = 80f;

        [Header("Locked Notice")]
        [Tooltip("Bottom-line notice when E is pressed while the lever is locked (arrival, docking, departure).")]
        [SerializeField] private string _lockedNotice = "LEVER LOCKED BY THE CARRIER DURING ARRIVAL AND DEPARTURE.";
        [Tooltip("Bottom-line notice when E is pressed while a track blockage holds the train (TrackBlockage).")]
        [SerializeField] private string _blockedNotice = "LEVER LOCKED: THE TRACK AHEAD IS OBSTRUCTED. CLEAR IT FIRST.";
        [SerializeField] private Color _lockedNoticeInk = new(0.78f, 0.6f, 0.26f, 1f);
        [SerializeField, Min(1f)] private float _lockedNoticeSeconds = 4f;

        [Header("MAX Warning")]
        [Tooltip("Centre-screen alarm the first time a player sets the lever to MAX in a session. A line break splits lines.")]
        [SerializeField, TextArea] private string _maxWarning =
            "DANGER: FUEL BURN AT MAX SPEED\nIS FAR HIGHER THAN AT MEDIUM.\nNOT ADVISED EXCEPT IN AN EMERGENCY.";
        [SerializeField] private Color _maxWarningInk = new(0.66f, 0.14f, 0.11f, 1f);
        [SerializeField, Min(1f)] private float _maxWarningSeconds = 14f;

        // Server-only: clients already warned this session (cleared on despawn, i.e. per lobby session).
        private readonly HashSet<ulong> _maxWarned = new();

        [Header("Visual")]
        [Tooltip("The lever arm pivot. Rotates around _pivotAxis by _visualAngleRange, on top of its rest pose.")]
        [SerializeField] private Transform _leverPivot;
        [Tooltip("Hinge axis in the pivot's own rest frame. Positive throttle rotates by -angle around it " +
                 "(legacy: X, i.e. the arm tips forward). Flip the axis to flip the direction.")]
        [SerializeField] private Vector3 _pivotAxis = Vector3.right;
        [Tooltip("Degrees of rotation at full throttle deflection.")]
        [SerializeField] private float _visualAngleRange = 40f;

        // Pivot's authored rest rotation — a lever baked into a model rarely sits at identity. ⚙️
        private Quaternion _pivotRestRotation = Quaternion.identity;

        [Header("Audio — Steam Leak")]
        [Tooltip("AudioSource dedicated to the steam loop. Assign on the prefab — not added at runtime.")]
        [SerializeField, RequiredValue] private AudioSource _steamSource;
        [Tooltip("Loop while the lever sits above MEDIUM — the crew's reminder that extra power is committed. Silent at STOP.")]
        [SerializeField, RequiredValue] private SFXType _steamLeakSound = SFXType.LeverSteamLeakLoopable0;
        [Tooltip("Volume floor. Must stay 0 — steam is fully silent at MEDIUM.")]
        [SerializeField, Range(0f, 1f)] private float _steamMinVolume = 0f;
        [SerializeField, Range(0f, 1f)] private float _steamMaxVolume = 1f;
        [Tooltip("Seconds to fade steam volume in/out.")]
        [SerializeField] private float _steamFadeDuration = 0.6f;

        [Header("Audio — Lever Creak")]
        [Tooltip("AudioSource dedicated to the creak loop. Assign on the prefab — not added at runtime.")]
        [SerializeField, RequiredValue] private AudioSource _creakSource;
        [Tooltip("Loop while the arm is swinging between notches.")]
        [SerializeField, RequiredValue] private SFXType _creakSound = SFXType.LeverSqueakLoopable0;
        [Tooltip("Seconds to fade creak volume in/out. Never a hard clip on start/stop.")]
        [SerializeField] private float _creakFadeDuration = 0.1f;

        [Header("Audio — Notch Click")]
        [Tooltip("3D one-shot source for the click when the arm parks in a notch. Assign on the prefab.")]
        [SerializeField, RequiredValue] private AudioSource _clickSource;
        [Tooltip("Played on every peer when its arm parks in the target notch. None = silent until a clip is chosen.")]
        [SerializeField] private SFXType _clickSound = SFXType.None;
        [SerializeField, Range(0f, 1f)] private float _clickVolume = 1f;

        private readonly NetworkVariable<int> _notch = new(
            StopNotch, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        // No interaction at all: arrival, departure, and docked until the server allows leaving.
        private readonly NetworkVariable<bool> _locked = new(
            true, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<LeverLockReason> _lockReason = new(
            LeverLockReason.Station, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        // > 0: depart mode, STOP -> MEDIUM needs this hold. 0: plain taps (between stations).
        private readonly NetworkVariable<float> _departHoldSeconds = new(
            0f, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        // Server-only: when each client started holding, in server time.
        private readonly Dictionary<ulong, double> _holdStartedAt = new();

        /// <summary>Server-only: a validated departure hold completed. The lever is already at MEDIUM.</summary>
        public event Action ServerDepartRequested;

        // Arm deflection in _notchVisuals units, swung toward the current notch every frame on every peer.
        private float _visualDeflection;
        private bool _isSwinging;
        // The arm must reach this notch before it clicks; -1 = parked, nothing to announce.
        private int _clickPendingNotch = -1;

        private TrainPressureSystem _pressureSystem;

        private readonly Lazy<IRuntimeRegistry> _registry =
            new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private IDisposable _pressureSystemSubscription;

        private Coroutine _steamFadeRoutine;
        private Coroutine _creakFadeRoutine;
        private bool _steamShouldPlay;

        // 4: same tier as the horn — both are small cab controls next to the firebox (3);
        // the door (5) still always wins. Ties resolve by distance.
        public int Priority => 4;

        // Still aimable while locked: E only explains the lock (see Interact). Marking stays off.
        public bool CanInteract => IsSpawned;

        private bool IsDepartMode => _departHoldSeconds.Value > 0f && _notch.Value == StopNotch;

        public float HoldSeconds => !_locked.Value && IsDepartMode && !IsFuelGated ? _departHoldSeconds.Value : 0f;

        string IInteractionPrompt.InteractionPrompt =>
            _locked.Value ? (_lockReason.Value == LeverLockReason.TrackBlocked ? ControlHints.ThrottleTrackBlocked : ControlHints.ThrottleLocked)
            : !IsDepartMode ? ControlHints.ThrottleStep : IsFuelGated ? ControlHints.DepartNoSteam : ControlHints.Depart;

        /// <summary>
        /// First departure below _firstDeparturePressure: the lever refuses (both sides check it). Judged on the gauge reading
        /// rounded like the notice. Judged on the predicted pressure (fuel fed, smoothing finished), so the crew need not
        /// wait for the needle to crawl up before leaving.
        /// </summary>
        public bool IsFuelGated =>
            IsDepartMode && _pressureSystem != null && !_pressureSystem.HasBegunGameplay
            && Mathf.RoundToInt(_pressureSystem.PredictedPressure) < Mathf.CeilToInt(FirstDeparturePressure);

        /// <summary>
        /// Pressure the first departure needs (never above the gauge's maximum): the leg rules' value
        /// (LegRulesSO.FirstDeparturePressure), else this lever's own fallback.
        /// </summary>
        public float FirstDeparturePressure
        {
            get
            {
                if (_stations == null) _registry.Value.TryGetFirst(out _stations);
                float required = _stations != null && _stations.LegRules != null
                    ? _stations.LegRules.FirstDeparturePressure
                    : _firstDeparturePressure;
                return _pressureSystem != null ? Mathf.Min(required, _pressureSystem.MaxPressure) : required;
            }
        }

        private StationDirector _stations;

        public int Notch => _notch.Value;

        [Header("Outline")]
        [Tooltip("Meshes outlined up close under the crosshair and from afar (WorldMarkDirector). " +
                 "Filled in manually; there is no hierarchy auto-search.")]
        [SerializeField] private MeshRenderer[] _outlineRenderers = System.Array.Empty<MeshRenderer>();

        Renderer[] IHighlightable.GetOutlineRenderers() => _outlineRenderers;

        // Rides with the train, so it's a moving candidate; hidden while it can't be interacted with.

        Vector3 IWorldMarkable.MarkPosition => transform.position;
        bool IWorldMarkable.HasStaticPosition => false;
        Renderer[] IWorldMarkable.MarkRenderers => _outlineRenderers;
        bool IWorldMarkable.WantsMarking => CanInteract && !_locked.Value;

        public void Interact()
        {
            if (_locked.Value)
            {
                string notice = _lockReason.Value == LeverLockReason.TrackBlocked ? _blockedNotice : _lockedNotice;
                ShowNotice(Loc.T(notice), _lockedNoticeInk, _lockedNoticeSeconds);
                return;
            }
            if (IsFuelGated)
            {
                ShowFuelGateNotice();
                return;
            }
            if (IsDepartMode) DepartServerRpc();
            else StepServerRpc();
            CameraShake.Local(CameraShake.Strength.Light, 0.3f);
        }

        public void HoldStarted() => HoldStartedServerRpc();

        private void ShowFuelGateNotice()
        {
            int now = Mathf.RoundToInt(_pressureSystem.PredictedPressure);
            ShowNotice(Loc.F(_fuelGateNotice, now, Mathf.CeilToInt(FirstDeparturePressure)),
                _fuelGateNoticeInk, _fuelGateNoticeSeconds);
        }

        private void ShowNotice(string text, Color ink, float seconds)
        {
            if (_registry.Value.TryGetFirst(out ControlPromptCaption line)) line.ShowNotice(text, ink, seconds);
        }

        public void HoldCanceled() => HoldCanceledServerRpc();

        private float TargetThrottle => NotchThrottle(_notch.Value);

        private float NotchThrottle(int notch) => _notchThrottles[ClampNotch(notch)];

        private float NotchVisual(int notch) => _notchVisuals[ClampNotch(notch)];

        private static int ClampNotch(int notch) => Mathf.Clamp(notch, 0, NotchCount - 1);

        /// <summary>Next notch of one press: one down, STOP wraps to MAX.</summary>
        public static int NextNotchDown(int notch) => notch <= StopNotch ? MaxNotch : ClampNotch(notch - 1);

        private void OnEnable() => WorldMarkDirector.Join(this);

        private void OnDisable() => WorldMarkDirector.Leave(this);

        private void Awake()
        {
            if (_leverPivot != null) _pivotRestRotation = _leverPivot.localRotation;
            _notchThrottles = ValidNotchArray(_notchThrottles, DefaultNotchThrottles, nameof(_notchThrottles));
            _notchVisuals = ValidNotchArray(_notchVisuals, DefaultNotchVisuals, nameof(_notchVisuals));
        }

        private float[] ValidNotchArray(float[] values, float[] defaults, string field)
        {
            if (values != null && values.Length == NotchCount) return values;
            Debug.LogError($"[ThrottleLever] {field} has {values?.Length ?? 0} entries, expected {NotchCount} " +
                           "(STOP / SLOW / MEDIUM / MAX); using code defaults. Fix the prefab.", this);
            return (float[])defaults.Clone();
        }

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();

            // Registry instead of FindAnyObjectByType (multi-ms hitch); Subscribe resolves regardless of spawn order.
            _pressureSystemSubscription = _registry.Value.Subscribe<TrainPressureSystem>(
                onAdd: pressure =>
                {
                    _pressureSystem = pressure;
                    if (IsServer) _pressureSystem.Server_SetThrottle(TargetThrottle);
                },
                onRemove: pressure => { if (_pressureSystem == pressure) _pressureSystem = null; });

            SetupAudioSources();

            if (IsServer) _notch.Value = StopNotch;

            _registry.Value.Register(this);

            // Spawn and late join snap to the notch silently; only a change seen live swings and clicks.
            _notch.OnValueChanged += OnNotchChanged;
            _visualDeflection = NotchVisual(_notch.Value);
            _clickPendingNotch = -1;
            ApplyVisual(_visualDeflection);
            SetSteamTarget(_notch.Value, instant: true);
            SetCreakActive(false, instant: true);
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            _pressureSystemSubscription?.Dispose();
            _notch.OnValueChanged -= OnNotchChanged;
            if (_registry.IsValueCreated) _registry.Value.Unregister(this);
            _holdStartedAt.Clear();
            _maxWarned.Clear();
        }

        /// <summary>
        /// Server: lock or unlock the lever; departHoldSeconds &gt; 0 puts it in depart mode. <paramref name="reason"/> picks
        /// the notice a press on the locked lever shows. Safe every tick.
        /// </summary>
        public void Server_SetGate(bool locked, float departHoldSeconds, LeverLockReason reason = LeverLockReason.Station)
        {
            if (!IsServer) return;
            if (_locked.Value != locked) _locked.Value = locked;
            if (_lockReason.Value != reason) _lockReason.Value = reason;
            float hold = Mathf.Max(0f, departHoldSeconds);
            if (!Mathf.Approximately(_departHoldSeconds.Value, hold)) _departHoldSeconds.Value = hold;
            if (locked) _holdStartedAt.Clear();
        }

        /// <summary>Server: set the notch regardless of players (arrival STOP, dev auto-depart).</summary>
        public void Server_ForceNotch(int notch)
        {
            if (!IsServer) return;
            notch = ClampNotch(notch);
            _notch.Value = notch;
            if (_pressureSystem != null) _pressureSystem.Server_SetThrottle(NotchThrottle(notch));
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void HoldStartedServerRpc(RpcParams rpcParams = default) =>
            _holdStartedAt[rpcParams.Receive.SenderClientId] = GameClock.ServerNow(NetworkManager);

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void HoldCanceledServerRpc(RpcParams rpcParams = default) =>
            _holdStartedAt.Remove(rpcParams.Receive.SenderClientId);

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void DepartServerRpc(RpcParams rpcParams = default)
        {
            ulong sender = rpcParams.Receive.SenderClientId;
            bool hadStart = _holdStartedAt.Remove(sender, out double startedAt);

            if (_locked.Value || !IsDepartMode || IsFuelGated) return;

            // The host is trusted and must not wait on anything; remote requests are checked in full.
            if (sender != NetworkManager.LocalClientId)
            {
                if (!hadStart) return;
                double held = GameClock.ServerNow(NetworkManager) - startedAt;
                if (held + _holdTimeTolerance < _departHoldSeconds.Value) return;
                if (!CanSenderReach(sender)) return;
            }

            Server_ForceNotch(MediumNotch);
            ServerDepartRequested?.Invoke();
        }

        private bool CanSenderReach(ulong clientId)
        {
            if (!NetworkManager.ConnectedClients.TryGetValue(clientId, out NetworkClient client)) return false;
            NetworkObject playerObject = client.PlayerObject;
            if (playerObject == null || !playerObject.IsSpawned) return false;

            PlayerComponentsContainer player = PlayerComponentsContainer.Of(playerObject);
            if (player == null || (player.Health != null && player.Health.IsDead)) return false;

            float sqr = (player.Root.position - transform.position).sqrMagnitude;
            return sqr <= _maxDepartDistance * _maxDepartDistance;
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void StepServerRpc(RpcParams rpcParams = default)
        {
            // Depart mode leaves STOP only through the validated hold.
            if (_locked.Value || IsDepartMode) return;

            int next = NextNotchDown(_notch.Value);
            _notch.Value = next;
            if (_pressureSystem != null) _pressureSystem.Server_SetThrottle(NotchThrottle(next));

            // First MAX of this session per player (STOP wraps straight into it): a one-time warning to the one who pulled it.
            ulong sender = rpcParams.Receive.SenderClientId;
            if (next == MaxNotch && _maxWarned.Add(sender))
                MaxWarningRpc(RpcTarget.Single(sender, RpcTargetUse.Temp));
        }

        [Rpc(SendTo.SpecifiedInParams)]
        private void MaxWarningRpc(RpcParams rpcParams = default)
        {
            if (!_registry.Value.TryGetFirst(out ContributorNotice line)) return;
            line.ShowAlarm(Loc.T(_maxWarning), _maxWarningInk, _maxWarningSeconds);
        }

        private void OnNotchChanged(int previous, int current)
        {
            SetSteamTarget(current);
            if (previous != current) _clickPendingNotch = current;
        }

        private void Update()
        {
            if (!IsSpawned) return;

            float target = NotchVisual(_notch.Value);
            float speed = 1f / Mathf.Max(0.0001f, _swingDuration);
            float next = Mathf.MoveTowards(_visualDeflection, target, speed * Time.deltaTime);

            bool swinging = !Mathf.Approximately(next, target);
            if (swinging != _isSwinging)
            {
                _isSwinging = swinging;
                SetCreakActive(swinging);
            }

            if (!Mathf.Approximately(next, _visualDeflection))
            {
                _visualDeflection = next;
                ApplyVisual(_visualDeflection);
            }

            // Parked in the notch the server asked for: one click on this peer.
            if (!swinging && _clickPendingNotch == _notch.Value)
            {
                _clickPendingNotch = -1;
                PlayClick();
            }
        }

        private void ApplyVisual(float deflection)
        {
            if (_leverPivot == null) return;
            _leverPivot.localRotation = _pivotRestRotation * Quaternion.AngleAxis(-deflection * _visualAngleRange, _pivotAxis);
        }

        private void PlayClick()
        {
            if (_clickSound == SFXType.None || _clickSource == null) return;
            AudioClip clip = ServiceLocator.Resolve<IAudioReadService>().GetSFX(_clickSound);
            if (clip == null)
            {
                Debug.LogWarning($"[ThrottleLever] No clip mapped for {_clickSound}.", this);
                return;
            }
            _clickSource.PlayOneShot(clip, _clickVolume);
        }

        private void SetupAudioSources()
        {
            IAudioReadService audio = ServiceLocator.Resolve<IAudioReadService>();

            ConfigureLoopSource(_steamSource, audio.GetSFX(_steamLeakSound), _steamMinVolume, playNow: false);
            ConfigureLoopSource(_creakSource, audio.GetSFX(_creakSound), 0f, playNow: true);

            if (_clickSource == null)
            {
                Debug.LogError("[ThrottleLever] _clickSource is not assigned; the notch click stays silent.", this);
                return;
            }
            _clickSource.loop = false;
            _clickSource.playOnAwake = false;
        }

        private static void ConfigureLoopSource(AudioSource source, AudioClip clip, float startVolume, bool playNow)
        {
            source.clip = clip;
            source.loop = true;
            source.playOnAwake = false;
            source.spatialBlend = 1f;
            source.volume = startVolume;
            if (playNow) source.Play();
        }

        // The leak plays only at MAX; the source is stopped (not just silenced) at every other notch.
        private void SetSteamTarget(int notch, bool instant = false)
        {
            bool shouldPlay = notch == MaxNotch;
            if (shouldPlay == _steamShouldPlay && !instant) return;
            _steamShouldPlay = shouldPlay;

            if (shouldPlay && !_steamSource.isPlaying) _steamSource.Play();
            float target = shouldPlay ? _steamMaxVolume : _steamMinVolume;
            RestartFade(ref _steamFadeRoutine, _steamSource, target, _steamFadeDuration, instant, stopWhenSilent: !shouldPlay);
        }

        private void SetCreakActive(bool active, bool instant = false)
        {
            float target = active ? 1f : 0f;
            RestartFade(ref _creakFadeRoutine, _creakSource, target, _creakFadeDuration, instant);
        }

        private void RestartFade(ref Coroutine slot, AudioSource source, float target, float duration, bool instant,
            bool stopWhenSilent = false)
        {
            if (slot != null) StopCoroutine(slot);

            if (instant || duration <= 0f)
            {
                source.volume = target;
                if (stopWhenSilent) source.Stop();
                return;
            }

            slot = StartCoroutine(FadeVolume(source, target, duration, stopWhenSilent));
        }

        private IEnumerator FadeVolume(AudioSource source, float target, float duration, bool stopWhenSilent)
        {
            float start = source.volume;
            float elapsed = 0f;

            while (elapsed < duration)
            {
                elapsed += Time.deltaTime;
                source.volume = Mathf.Lerp(start, target, elapsed / duration);
                yield return null;
            }

            source.volume = target;
            if (stopWhenSilent) source.Stop();
        }
    }
}
