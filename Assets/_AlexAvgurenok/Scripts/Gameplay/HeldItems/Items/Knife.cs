using Avgurenok.API;
using Cysharp.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Threading;
using Unity.Netcode;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Small item with two actions. Use: random stab or slash (KnifeAttack); a living player takes damage and
    /// drops meat, a corpse is butchered into chunks, a miss just swings. AltUse (hold): self-cut with sawing
    /// strokes, then self-damage and a meat chunk in front.
    /// _damage = 26 against body thresholds 75/50/25, so every hit advances the state and the fourth kills.
    /// The target (IKnifeTarget) decides the outcome. Authority: like the stove, the OWNER finds the hit and plays
    /// feedback immediately, broadcasting to others; the server receives only a target reference, classifies it,
    /// and validates distance and rate, so abuse yields at most a cosmetic swing.
    /// </summary>
    public partial class Knife : HeldItemBase
    {
        [Header("Knife")]
        [Tooltip("Damage per strike/cut. 26 guarantees every hit advances the body state (thresholds 75/50/25).")]
        [SerializeField, Min(1)] private int _damage = 26;
        [Tooltip("Strike reach from the camera (m).")]
        [SerializeField, Min(0.3f)] private float _reach = 1.7f;
        [Tooltip("Strike sphere-cast radius (m); forgiving aim instead of a point ray.")]
        [SerializeField, Min(0f)] private float _castRadius = 0.2f;
        [Tooltip("Cooldown between strikes (s).")]
        [SerializeField, Min(0.1f)] private float _strikeCooldown = 0.55f;
        [Tooltip("Extra server reach-check slack beyond _reach (m), for position desync.")]
        [SerializeField, Min(0f)] private float _serverReachSlack = 1.5f;

        [Header("Animation (held action clips)")]
        [SerializeField, RequiredValue] private HeldActionClipSO _stabClip;
        [SerializeField, RequiredValue] private HeldActionClipSO _slashClip;
        [Tooltip("Self-cut: approach, repeated saw strokes (beat 'stroke' at the end of each working stroke).")]
        [SerializeField, RequiredValue] private HeldActionClipSO _selfCutClip;
        [Tooltip("Where stroke blood and FX spawn (the blade).")]
        [SerializeField, RequiredValue] private Transform _bladePoint;

        [Header("References")]
        [Tooltip("Meat chunk prefab (Meat.prefab). The target spawns it when a hit yields meat.")]
        [SerializeField, RequiredValue] private NetworkObject _meatPrefab;

        [Header("Blood: after the first hit (self or other) the knife stays bloody for everyone")]
        [Tooltip("Knife renderers whose material is swapped (all slots).")]
        [SerializeField] private Renderer[] _bloodRenderers;
        [SerializeField, RequiredValue] private Material _bloodMaterial;

        [Header("FX: hits (ParticleSystem prefabs spawned at the hit point)")]
        [Tooltip("Hit on a living body.")]
        [SerializeField] private ParticleSystem _fleshHitFx;
        [Tooltip("Butchering a corpse; the body vanishes in this effect.")]
        [SerializeField] private ParticleSystem _butcherFx;
        [Tooltip("Optional prefab for each sawing stroke of a self-cut, at the blade. Plays in addition to the built-in blood burst.")]
        [SerializeField] private ParticleSystem _selfCutStrokeFx;
        [Tooltip("Material of the built-in blood burst on each self-cut stroke. Empty = no burst.")]
        [SerializeField] private Material _strokeBloodMaterial;
        [SerializeField, Min(0)] private int _strokeBloodCount = 224;
        [SerializeField, Min(0.1f)] private float _strokeBloodSpeed = 3.5f;
        [SerializeField, Min(0.01f)] private float _strokeBloodSize = 0.05f;
        [Tooltip("Flesh/butcher hit: droplets in the burst at the wound (same material as the self-cut burst).")]
        [SerializeField, Min(0)] private int _hitBloodCount = 320;
        [SerializeField, Min(0.1f)] private float _hitBloodSpeed = 4.5f;
        [Header("Blood pools (land after the droplets)")]
        [Tooltip("Self-cut: pools under the holder per cut, random in range; the first on the first stroke, the second on the last.")]
        [SerializeField] private Vector2Int _selfCutPools = new(1, 2);
        [Tooltip("Self-cut: max pool distance from the holder's feet (m).")]
        [SerializeField, Min(0f)] private float _selfCutPoolRadius = 0.35f;
        [Tooltip("Flesh/butcher hit: pools under the hit point.")]
        [SerializeField, Min(0)] private int _hitPools = 1;
        [Tooltip("Flesh/butcher hit: max pool distance from below the hit point (m).")]
        [SerializeField, Min(0f)] private float _hitPoolRadius = 0.15f;
        [Tooltip("Pools appear this long after the stroke/hit, so the droplets fly first (s).")]
        [SerializeField, Min(0f)] private float _poolDelay = 0.35f;

        [Header("Audio: hits (each hit kind has its own sound)")]
        [Tooltip("Swing that misses.")]
        [SerializeField] private SFXType _swingSfx = SFXType.None;
        // Volumes and reach of all knife sounds: AudioTuning -> HeldItems.knife*.
        [Tooltip("Hit on a living body.")]
        [SerializeField] private SFXType _fleshHitSfx = SFXType.None;
        [Tooltip("Butchering a corpse.")]
        [SerializeField] private SFXType _butcherSfx = SFXType.None;
        [Tooltip("Each sawing stroke of a self-cut.")]
        [SerializeField] private SFXType _selfCutStrokeSfx = SFXType.None;
        [Header("Self-cut screen dip (owner only, per stroke)")]
        [SerializeField, Range(0f, 1f)] private float _strokeDimPeak = 0.35f;
        [Tooltip("Seconds from the darkest point back to clear.")]
        [SerializeField, Min(0.05f)] private float _strokeDimRecover = 0.3f;
        [Header("Self-cut pain flash (owner only, per stroke)")]
        [SerializeField, Range(0f, 1f)] private float _strokePainPeak = 0.45f;
        [SerializeField, Min(0.05f)] private float _strokePainSeconds = 0.35f;
        [Header("Self-cut camera shake (owner only, per stroke)")]
        [Tooltip("Peak shake offset (m) of each sawing stroke; the final cut then adds the knife stun on top.")]
        [SerializeField, Min(0f)] private float _strokeShakeAmplitude = 0.04f;
        [SerializeField, Min(0.05f)] private float _strokeShakeSeconds = 0.3f;

        [Header("Self-cut hold ring (owner crosshair)")]
        [SerializeField] private Color _ringColor = new(0.6f, 0.02f, 0.02f, 1f);
        [Tooltip("Ring added by each saw stroke (discrete). 0 = even split over strokes + 1; the remainder jumps in when the cut lands.")]
        [SerializeField, Range(0f, 1f)] private float _strokeProgressStep = 0f;
        [Tooltip("How fast the ring catches up with each step, fraction per second. 0 = instant jump.")]
        [SerializeField, Min(0f)] private float _ringFillSpeed = 4f;

        /// <summary>Bloody knife. Server sets it on a counted hit, so late joiners get it immediately.</summary>
        private readonly NetworkVariable<bool> _isBloodied = new(false,
            NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private static readonly RaycastHit[] Hits = new RaycastHit[16];

        private readonly Lazy<IAudioWriteService> _audioService = new(() => ServiceLocator.Resolve<IAudioWriteService>());
        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        private CancellationTokenSource _actionCts; // owner: current strike/cut
        private bool _busy;
        private float _nextStrikeAt;

        // Self-cut hold (owner).
        private const string StrokeBeat = "stroke";
        private const string HitBeat = "hit"; // stab/slash: the moment the blade lands (target judged then)
        private bool _strikePending; // owner: the current strike has not reached its hit beat yet
        private const float MaxProgressBeforeFinish = 0.8f;
        private bool _altHeld;
        private bool _cutting;
        private bool _selfCutDone; // the self-cut clip reached its end this run (set by Update)
        private float _ringTarget;
        private float _ringShown;
        private Action<string, int> _onBeat;

        private readonly Lazy<IGameStateReadService> _gameState = new(() => ServiceLocator.Resolve<IGameStateReadService>());

        // The pause menu takes the input map away: the RMB release would never arrive.
        private bool IsGamePlaying => _gameState.Value == null || _gameState.Value.CurrentState == GameState.Playing;

        // Server-side rate limit per HOLDER and action ((client id, self-cut) -> GameClock.ServerNow): a client must not
        // act faster than the animation allows, nor multiply it by juggling several knives. Filled lazily.
        [AutoStaticsCleanup] private static readonly Dictionary<(ulong client, bool selfCut), double> ServerNextActAt = new();

        private bool Server_TryTakeActionSlot(PlayerComponentsContainer holder, bool selfCut, float interval)
        {
            double now = GameClock.ServerNow(NetworkManager);
            var key = (holder.OwnerClientId, selfCut);
            if (ServerNextActAt.TryGetValue(key, out double next) && now < next) return false;
            ServerNextActAt[key] = now + interval;
            return true;
        }

        /// <summary>A tool, so it is marked from afar like Adrenalin.</summary>
        protected override bool IsWorldMarkable => true;

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            _isBloodied.OnValueChanged += OnBloodiedChanged;
            if (_isBloodied.Value) ApplyBloodMaterial();
            HeldAction = new HeldActionRunner(_stabClip, _slashClip, _selfCutClip);
            _onBeat ??= OnActionBeat;
            CurrentSlot.OnValueChanged += OnSlotChanged;
            if (!HasClips) Debug.LogError($"[Knife] {name}: stab/slash/self-cut clip missing, the knife refuses to act.", this);
            else if (_stabClip.CountBeats(HitBeat) != 1 || _slashClip.CountBeats(HitBeat) != 1)
                Debug.LogError($"[Knife] {name}: stab and slash clips need exactly one '{HitBeat}' beat (the strike lands there).", this);
        }

        private bool HasClips => _stabClip != null && _slashClip != null && _selfCutClip != null;

        /// <summary>Every peer: a knife leaving the hand (drop, pocket, death) ends its action, so observers don't keep
        /// spraying blood from a knife on the floor.</summary>
        private void OnSlotChanged(HeldSlot previous, HeldSlot current)
        {
            if (current != HeldSlot.InHand && previous == HeldSlot.InHand) HeldAction?.Stop(instant: true);
        }

        private HeldActionClipSO ClipFor(KnifeAttack attack) => attack == KnifeAttack.Slash ? _slashClip : _stabClip;

        /// <summary>Beats of every clip, on every machine: a self-cut stroke sprays blood; the owner also feels it.</summary>
        private void OnActionBeat(string beat, int iteration)
        {
            if (beat == HitBeat)
            {
                if (IsOwner && _strikePending && HeldAction.Clip != _selfCutClip) Owner_LandStrike();
                return;
            }
            if (beat != StrokeBeat || HeldAction.Clip != _selfCutClip) return;
            PlayStrokeFeedback(iteration);
            if (!IsOwner || !_cutting) return;
            _ringTarget = StrokeProgress(iteration + 1);
            ScreenDimPulse.Play(_strokeDimPeak, _strokeDimRecover);
            PlayerComponentsContainer me = PlayerComponentsContainer.Of(this);
            if (me == null) return;
            if (me.Health != null) me.Health.Owner_PainFlash(_strokePainPeak, _strokePainSeconds);
            if (me.StunFeedback != null) me.StunFeedback.Shake(_strokeShakeAmplitude, _strokeShakeSeconds);
        }

        public override void OnNetworkDespawn()
        {
            CancelAction(); // first: a throw in base must not leave the lock and ring behind
            base.OnNetworkDespawn();
            _isBloodied.OnValueChanged -= OnBloodiedChanged;
            CurrentSlot.OnValueChanged -= OnSlotChanged;
        }

        protected override void OnUnequip()
        {
            // Thrown or died mid-animation: reset the knife, the cut does not count.
            CancelAction();
        }

        protected override string UseHint => "LMB  STRIKE";

        protected override string AltUseHint => "HOLD RMB / Q  CUT YOURSELF";

        protected override void OnUseInternal()
        {
            SuppressUseSoundOnce(); // own sounds per hit kind
            if (!CanActNow(out PlayerComponentsContainer me) || Time.time < _nextStrikeAt) return;
            if (RefuseAtStation()) return;
            _nextStrikeAt = Time.time + _strikeCooldown;

            // Owner picks the random attack and broadcasts it so everyone plays the same one. The hit itself is judged
            // later, on the clip's 'hit' beat (stab: full reach; slash: mid-sweep), see Owner_LandStrike.
            KnifeAttack attack = UnityEngine.Random.value < 0.5f ? KnifeAttack.Stab : KnifeAttack.Slash;
            _actionCts = new CancellationTokenSource();
            StrikeAsync(attack, _actionCts.Token).Forget();
            if (_busy) PlayStrikeRpc(attack);
        }

        /// <summary>
        /// Owner, on the 'hit' beat: aims now (whatever is under the blade at that moment), plays the impact here and on
        /// observers, and asks the server for the damage. Once per strike.
        /// </summary>
        private void Owner_LandStrike()
        {
            _strikePending = false;
            if (!IsUsableNow) return;
            PlayerComponentsContainer me = PlayerComponentsContainer.Of(this);
            if (me == null || me.Health == null || me.Health.IsDead) return;

            FindTarget(me, out IKnifeTarget target, out NetworkObject targetObject, out Vector3 point);
            KnifeHitKind kind = target != null ? target.KnifeHitKind : KnifeHitKind.None;
            if (kind == KnifeHitKind.None) point = EyePoint(me) + EyeForward(me) * _reach;

            // Feedback first, network second (see class summary).
            PlayStrikeFeedback(kind, point);
            PlayStrikeImpactRpc(kind, point);
            // Butcher shakes in PlayStrikeFeedback (every peer); a flesh hit lands much harder than a miss.
            if (kind == KnifeHitKind.Flesh) CameraShake.Local(CameraShake.Strength.Heavy * 1.6f, 0.5f);
            else if (kind == KnifeHitKind.None) CameraShake.Local(CameraShake.Strength.Light, 0.25f);

            if (kind != KnifeHitKind.None) StrikeServerRpc(targetObject);
        }

        private async UniTaskVoid StrikeAsync(KnifeAttack attack, CancellationToken token)
        {
            _busy = true;
            SetLockedForUse(true);
            _strikePending = true;
            try
            {
                HeldActionClipSO clip = ClipFor(attack);
                HeldAction.Play(clip);
                await UniTask.WaitWhile(() => HeldAction.IsPlaying && HeldAction.Clip == clip, cancellationToken: token)
                    .SuppressCancellationThrow();
            }
            catch (Exception e)
            {
                Debug.LogException(new Exception($"[Knife] Strike failed on {name}; the knife is unlocked.", e), this);
                if (!token.IsCancellationRequested) HeldAction?.Stop();
            }
            finally
            {
                // Cancelled = CancelAction already reset the pose and lock (and maybe a new action owns them now).
                if (!token.IsCancellationRequested) EndOwnerAction();
            }
        }

        /// <summary>Observers: the swing starts (pose only; the impact comes with PlayStrikeImpactRpc on the owner's beat).</summary>
        [Rpc(SendTo.NotMe, InvokePermission = RpcInvokePermission.Owner)]
        private void PlayStrikeRpc(KnifeAttack attack) => HeldAction.Play(ClipFor(attack));

        [Rpc(SendTo.NotMe, InvokePermission = RpcInvokePermission.Owner)]
        private void PlayStrikeImpactRpc(KnifeHitKind kind, Vector3 point)
        {
            // Cosmetic, but a bad point would spawn fx / shake cameras anywhere on every peer.
            float limit = _reach + _serverReachSlack + 1f;
            if (!float.IsFinite(point.x) || !float.IsFinite(point.y) || !float.IsFinite(point.z)
                || (point - transform.position).sqrMagnitude > limit * limit)
            {
                kind = KnifeHitKind.None;
                point = transform.position;
            }
            PlayStrikeFeedback(kind, point);
        }

        private void PlayStrikeFeedback(KnifeHitKind kind, Vector3 point)
        {
            Quaternion facing = Quaternion.LookRotation(transform.position - point is { sqrMagnitude: > 0.0001f } back ? back : Vector3.up);
            switch (kind)
            {
                case KnifeHitKind.Flesh:
                    SpawnFx(_fleshHitFx, point, facing);
                    SpawnBloodBurst(point, facing, _hitBloodCount, _hitBloodSpeed, 100f);
                    PlaySfx(_fleshHitSfx, point, AudioTuningSO.Instance.HeldItems.knifeFleshHit);
                    break;
                case KnifeHitKind.Butcher:
                    SpawnFx(_butcherFx, point, facing);
                    SpawnBloodBurst(point, facing, _hitBloodCount, _hitBloodSpeed, 100f);
                    PlaySfx(_butcherSfx, point, AudioTuningSO.Instance.HeldItems.knifeButcher);
                    // Runs on every peer (owner + replay RPC): each nearby player shakes itself, the butcher hardest.
                    CameraShake.LocalAt(point, 8f, CameraShake.Strength.Heavy * (IsOwner ? 1.5f : 1f), 0.6f);
                    break;
                default:
                    PlaySfx(_swingSfx, transform.position, AudioTuningSO.Instance.HeldItems.knifeSwing);
                    break;
            }
            // Pool rays go down from the hit point; the struck body is skipped (IKnifeTarget), so it lands under it.
            if (kind != KnifeHitKind.None && _hitPools > 0)
                BloodDecals.TrySpawnPoolsDelayed(ResolveRiddenAnchor(), point + Vector3.up * 0.1f,
                    new Vector2Int(_hitPools, _hitPools), new Vector2(_hitPoolRadius, _hitPoolRadius), _poolDelay);
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        private void StrikeServerRpc(NetworkObjectReference targetRef)
        {
            if (!targetRef.TryGet(out NetworkObject targetObject) || !targetObject.IsSpawned) return;
            if (InStationSafeZone()) return;
            if (!Server_TryGetHolder(out PlayerComponentsContainer attacker)) return;

            IKnifeTarget target = ResolveTarget(targetObject);
            if (target == null || PlayerComponentsContainer.Of(targetObject) == attacker) return;

            if (!Server_CanReach(attacker, targetObject)) return;

            if (!Server_TryTakeActionSlot(attacker, selfCut: false, _strikeCooldown * 0.7f)) return;
            target.Server_TakeKnifeHit(new KnifeStrike(attacker, _damage, _meatPrefab));
            _isBloodied.Value = true;
        }

        // ─── Self-cut: hold RMB / Q ──────────────────────────────────────────

        public override void OnAltUse()
        {
            if (!CanActNow(out PlayerComponentsContainer me) || RefuseAtStation()) return;

            _altHeld = true;
            _actionCts = new CancellationTokenSource();
            SelfCutAsync(me, _actionCts.Token).Forget();
            if (_busy) PlaySelfCutRpc(); // a cut that failed before its first frame already sent the abort
        }

        public override void OnAltUseReleased() => _altHeld = false;

        /// <summary>
        /// Ring value after the given number of finished strokes. Discrete: each stroke adds one step, capped well below
        /// full; the remainder appears only when the damage is actually sent. Step 0 = even split over
        /// strokes + 1 (the last part is the finishing fill).
        /// </summary>
        private float StrokeProgress(int strokesDone)
        {
            int strokes = Mathf.Max(1, _selfCutClip.CountBeats(StrokeBeat));
            float step = _strokeProgressStep > 0f ? _strokeProgressStep : 1f / (strokes + 1);
            return Mathf.Min(strokesDone * step, MaxProgressBeforeFinish);
        }

        private bool KeepCutting(PlayerComponentsContainer me) =>
            _altHeld && IsGamePlaying && IsUsableNow && me != null && me.Health != null && !me.Health.IsDead;

        private async UniTaskVoid SelfCutAsync(PlayerComponentsContainer me, CancellationToken token)
        {
            _busy = true;
            SetLockedForUse(true);
            _cutting = true;
            _selfCutDone = false;
            _ringTarget = _ringShown = 0f;
            // try/finally: an exception after the lock once left the knife locked forever behind an empty ring
            // (a null clip threw in the return delay); whatever fails now, the knife unlocks.
            try
            {
                ShowRing(0f);
                HeldAction.Play(_selfCutClip); // strokes come as beats (OnActionBeat)

                // Releasing early aborts: the blade returns from wherever it is.
                while (!_selfCutDone)
                {
                    if (token.IsCancellationRequested) return; // CancelAction already reset the ring and lock
                    if (!KeepCutting(me) || HeldAction.Clip != _selfCutClip || !HeldAction.IsPlaying && !_selfCutDone) break;
                    if (await UniTask.Yield(PlayerLoopTiming.Update, token).SuppressCancellationThrow()) return;
                }

                // Damage only for a completed cut (sent from FinishCut); release, drop or death leave the body intact.
                bool completed = _selfCutDone && FinishCut(me, token);
                if (!completed) AbortSelfCut();

                // The ring stays (full or not) while the blade returns.
                await UniTask.Delay(TimeSpan.FromSeconds(_selfCutClip.ReturnDuration), cancellationToken: token)
                    .SuppressCancellationThrow();
            }
            catch (Exception e)
            {
                Debug.LogException(new Exception($"[Knife] Self-cut failed on {name}; the knife is unlocked.", e), this);
                if (!token.IsCancellationRequested) AbortSelfCut();
            }
            finally
            {
                if (!token.IsCancellationRequested) EndOwnerAction();
            }
        }

        /// <summary>Owner: the cut stops short of the damage; observers pull the blade back too.</summary>
        private void AbortSelfCut()
        {
            HeldAction?.Stop();
            if (IsSpawned) AbortSelfCutRpc();
        }

        /// <summary>
        /// After the last stroke, still held: the cut counts right now, and only now the ring jumps to full.
        /// The ring never runs ahead of the damage.
        /// </summary>
        private bool FinishCut(PlayerComponentsContainer me, CancellationToken token)
        {
            if (token.IsCancellationRequested || !KeepCutting(me)) return false;
            SelfCutServerRpc();
            _ringTarget = _ringShown = 1f;
            ShowRing(1f);
            return true;
        }

        private void Update()
        {
            if (HeldAction != null && HeldAction.Tick(Time.deltaTime, _onBeat) && HeldAction.Clip == _selfCutClip)
                _selfCutDone = true;
            if (!_cutting) return;
            _ringShown = _ringFillSpeed > 0f
                ? Mathf.MoveTowards(_ringShown, _ringTarget, _ringFillSpeed * Time.deltaTime)
                : _ringTarget;
            ShowRing(_ringShown);
        }

        private void ShowRing(float progress01)
        {
            if (!IsOwner) return;
            PlayerComponentsContainer me = PlayerComponentsContainer.Of(this);
            if (me != null && me.Interactor != null) me.Interactor.ShowExternalHoldProgress(progress01, _ringColor);
        }

        [Rpc(SendTo.NotMe, InvokePermission = RpcInvokePermission.Owner)]
        private void PlaySelfCutRpc() => HeldAction.Play(_selfCutClip);

        /// <summary>Owner let go early: observers pull the blade back too.</summary>
        [Rpc(SendTo.NotMe, InvokePermission = RpcInvokePermission.Owner)]
        private void AbortSelfCutRpc()
        {
            if (HeldAction.Clip == _selfCutClip) HeldAction.Stop();
        }

        private void PlayStrokeFeedback(int stroke)
        {
            // Spray from the blade at the shoulder outward, to the camera's left.
            Vector3 at = _bladePoint != null ? _bladePoint.position : transform.position;
            Quaternion outward = Quaternion.LookRotation(-transform.right);
            SpawnFx(_selfCutStrokeFx, at, outward);
            SpawnBloodBurst(at, outward, _strokeBloodCount, _strokeBloodSpeed, 70f);
            PlaySfx(_selfCutStrokeSfx, at, AudioTuningSO.Instance.HeldItems.knifeSelfCutStroke);
            SelfCutPool(stroke);
        }

        private int _selfCutPoolsPlanned; // per cut, rolled on the first stroke (each machine rolls its own)

        // First pool on the first stroke, the second (if rolled) on the last one.
        private void SelfCutPool(int stroke)
        {
            if (stroke == 0)
                _selfCutPoolsPlanned = UnityEngine.Random.Range(_selfCutPools.x, Mathf.Max(_selfCutPools.x, _selfCutPools.y) + 1);
            int last = Mathf.Max(1, _selfCutClip.CountBeats(StrokeBeat)) - 1;
            bool spawn = stroke == 0 ? _selfCutPoolsPlanned >= 1 : stroke == last && _selfCutPoolsPlanned >= 2;
            if (!spawn) return;

            PlayerComponentsContainer holder = HeldItemTrainSpace.ResolveHolder(this);
            if (holder == null) return;
            BloodDecals.TrySpawnPoolsDelayed(ResolveRiddenAnchor(), holder.transform.position + Vector3.up * 0.4f,
                Vector2Int.one, new Vector2(_selfCutPoolRadius, _selfCutPoolRadius), _poolDelay);
        }

        // Holder's car on every machine (observers don't parent the knife under the player).
        private Transform ResolveRiddenAnchor() => HeldItemTrainSpace.ResolveRiddenAnchor(this);

        /// <summary>One-shot gravity-driven spray of droplets, built in code so no prefab is needed.</summary>
        private void SpawnBloodBurst(Vector3 position, Quaternion rotation, int count, float speed, float coneAngle)
        {
            if (_strokeBloodMaterial == null || count <= 0) return;

            var go = new GameObject("KnifeBloodBurst");
            go.transform.SetPositionAndRotation(position, rotation);
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);

            ParticleSystem.MainModule main = ps.main;
            main.duration = 0.2f;
            main.loop = false;
            main.playOnAwake = false;
            main.startLifetime = new ParticleSystem.MinMaxCurve(0.5f, 1.1f);
            main.startSpeed = new ParticleSystem.MinMaxCurve(speed * 0.4f, speed);
            main.startSize = new ParticleSystem.MinMaxCurve(_strokeBloodSize * 0.5f, _strokeBloodSize);
            main.gravityModifier = 1.6f;
            // Material tints by vertex color, which defaults to white: the blood red lives here.
            main.startColor = new ParticleSystem.MinMaxGradient(BloodDecals.DropletColorA, BloodDecals.DropletColorB);
            // On the train the droplets simulate in the car's frame, so they ride along at the car's speed.
            Transform trainSpace = ResolveRiddenAnchor();
            if (trainSpace != null)
            {
                main.simulationSpace = ParticleSystemSimulationSpace.Custom;
                main.customSimulationSpace = trainSpace;
            }
            else main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = count;

            ParticleSystem.EmissionModule emission = ps.emission;
            emission.rateOverTime = 0f;
            emission.SetBursts(new[] { new ParticleSystem.Burst(0f, (short)count) });

            ParticleSystem.ShapeModule shape = ps.shape;
            shape.shapeType = ParticleSystemShapeType.Cone;
            shape.angle = coneAngle;
            shape.radius = 0.04f;

            ParticleSystem.ColorOverLifetimeModule color = ps.colorOverLifetime;
            color.enabled = true;
            var fade = new Gradient();
            fade.SetKeys(
                new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) },
                new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(1f, 0.7f), new GradientAlphaKey(0f, 1f) });
            color.color = fade;

            var psr = go.GetComponent<ParticleSystemRenderer>();
            psr.sharedMaterial = _strokeBloodMaterial;
            psr.renderMode = ParticleSystemRenderMode.Billboard;

            ps.Play(true);
            Destroy(go, 1.8f);
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Owner)]
        private void SelfCutServerRpc()
        {
            if (InStationSafeZone()) return;
            if (!Server_TryGetHolder(out PlayerComponentsContainer self)) return;
            // A real cut takes the whole clip (+ return) per damage; a bare RPC loop must not beat that.
            if (!Server_TryTakeActionSlot(self, selfCut: true, _selfCutClip.Duration)) return;

            ((IKnifeTarget)self.Health).Server_TakeKnifeHit(new KnifeStrike(self, _damage, _meatPrefab));
            _isBloodied.Value = true;
        }

        /// <summary>Set by cheats (ItemCheats.KnifeAtStation): the station safe-zone refusal is skipped (animation tuning). Host process only.</summary>
        [AutoStaticsCleanup] public static bool StationUseAllowed;

        private static bool InStationSafeZone() =>
            !StationUseAllowed && ServiceLocator.TryResolve(out IRuntimeRegistry registry) && registry.TryGetFirst(out StationDirector stations)
            && stations != null && stations.IsSafeZone;

        /// <summary>
        /// Owner. Stations are a safe zone (StationDirector.IsSafeZone): until the train has left and the exit is sealed,
        /// both uses only twitch the knife with the refusal sound. The server repeats the check.
        /// </summary>
        private bool RefuseAtStation()
        {
            if (!InStationSafeZone()) return false;
            if (Time.time >= _nextRefusalAt)
            {
                _nextRefusalAt = Time.time + RefusalRepeatSeconds;
                NudgeRefused();
                PlayRefusedSound();
                if (ServiceLocator.TryResolve(out IRuntimeRegistry registry) && registry.TryGetFirst(out ContributorNotice notice))
                    notice.Show(Loc.T(_stationRefusalNotice));
            }
            return true;
        }

        [Header("Station safe zone")]
        [Tooltip("Shown under the crosshair each time the knife refuses at a station (ContributorNotice). A line break splits lines.")]
        [SerializeField, TextArea] private string _stationRefusalNotice =
            "THE REPOSITORY IS A ZONE OF SAFETY.\nBLADES REMAIN SEALED UNTIL DEPARTURE.";

        private const float RefusalRepeatSeconds = 0.25f;
        private float _nextRefusalAt;

        private bool CanActNow(out PlayerComponentsContainer me)
        {
            me = null;
            if (!IsOwner || !IsSpawned || !IsUsableNow || _busy || HeldAction == null || !HasClips) return false;
            me = PlayerComponentsContainer.Of(this);
            return me != null && !me.Health.IsDead;
        }

        private static Vector3 EyePoint(PlayerComponentsContainer me) => me.CameraController.transform.position;
        private static Vector3 EyeForward(PlayerComponentsContainer me) => me.CameraController.transform.forward;

        /// <summary>
        /// Nearest hit along the cast: a target gets struck, a wall/floor counts as a miss.
        /// Own colliders and loose items (except corpses, which are targets) don't block.
        /// </summary>
        private void FindTarget(PlayerComponentsContainer me, out IKnifeTarget target, out NetworkObject targetObject, out Vector3 point)
        {
            target = null;
            targetObject = null;
            point = default;

            int count = Physics.SphereCastNonAlloc(EyePoint(me), _castRadius, EyeForward(me), Hits, _reach,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);

            float best = float.MaxValue;
            for (int i = 0; i < count; i++)
            {
                RaycastHit hit = Hits[i];
                if (hit.distance >= best) continue;
                if (hit.collider.transform.IsChildOf(me.Root)) continue;

                NetworkObject owner = hit.collider.GetComponentInParent<NetworkObject>();
                IKnifeTarget candidate = owner != null ? ResolveTarget(owner) : null;
                if (candidate == null && hit.collider.GetComponentInParent<HeldItemBase>() != null) continue; // floor junk doesn't block

                best = hit.distance;
                target = candidate;
                targetObject = candidate != null ? owner : null;
                point = hit.distance > 0f ? hit.point : hit.collider.ClosestPoint(EyePoint(me));
            }
        }

        [NoAutoStaticsCleanup] private static readonly List<Collider> ReachColliders = new(); // scratch
        [NoAutoStaticsCleanup] private static readonly RaycastHit[] LosHits = new RaycastHit[16]; // scratch
        private const float LosMargin = 0.08f;

        /// <summary>
        /// Server: the blade can touch the target from the attacker's eye. Distance goes to the nearest point of the
        /// target's colliders, not its pivot (owls and corpses are big), within reach + slack; and the line from the eye to
        /// that point or to the collider's centre must be free of walls. Bodies, loose items and both parties never block.
        /// A target without colliders falls back to the pivot distance.
        /// </summary>
        private bool Server_CanReach(PlayerComponentsContainer attacker, NetworkObject targetObject)
        {
            Physics.SyncTransforms(); // the train moves its transform in Update with autoSyncTransforms off
            Vector3 eye = attacker.CameraController != null
                ? attacker.CameraController.transform.position
                : attacker.Root.position + Vector3.up * 1.6f;
            float reach = _reach + _serverReachSlack;

            targetObject.GetComponentsInChildren(false, ReachColliders);
            bool anyCollider = false;
            bool reached = false;
            foreach (Collider c in ReachColliders)
            {
                if (c == null || !c.enabled || c.isTrigger) continue;
                anyCollider = true;
                // Physics.ClosestPoint supports only these; anything else (CharacterController, concave mesh) uses its
                // AABB, never farther than the real surface.
                Vector3 near = c is BoxCollider or SphereCollider or CapsuleCollider or MeshCollider { convex: true }
                    ? c.ClosestPoint(eye)
                    : c.bounds.ClosestPoint(eye);
                if ((near - eye).sqrMagnitude > reach * reach) continue;
                if (IsClearLine(eye, near, attacker, targetObject) || IsClearLine(eye, c.bounds.center, attacker, targetObject))
                {
                    reached = true;
                    break;
                }
            }
            ReachColliders.Clear();
            if (anyCollider) return reached;
            return (targetObject.transform.position - attacker.Root.position).sqrMagnitude <= reach * reach;
        }

        private static bool IsClearLine(Vector3 from, Vector3 to, PlayerComponentsContainer attacker, NetworkObject target)
        {
            Vector3 delta = to - from;
            float distance = delta.magnitude;
            float length = distance - LosMargin;
            if (length <= 0f) return true;

            int count = Physics.RaycastNonAlloc(from, delta / distance, LosHits, length,
                Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                Collider blocker = LosHits[i].collider;
                Transform t = blocker.transform;
                if (t.IsChildOf(attacker.Root) || t.IsChildOf(target.transform)) continue;
                if (blocker.GetComponentInParent<HeldItemBase>() != null
                    || blocker.GetComponentInParent<PlayerComponentsContainer>() != null) continue;
                return false;
            }
            return true;
        }

        /// <summary>Players resolve via their container (collider on root, health on [Status]); everything else on the object itself.</summary>
        private static IKnifeTarget ResolveTarget(NetworkObject netObj)
        {
            if (netObj.TryGetComponent(out PlayerComponentsContainer player)) return player.Health;
            return netObj.GetComponent<IKnifeTarget>();
        }

        /// <summary>The living item owner holding the knife in hand (not in a pocket).</summary>
        private bool Server_TryGetHolder(out PlayerComponentsContainer holder)
        {
            holder = null;
            if (!IsServer || !IsUsableNow) return false;
            foreach (PlayerComponentsContainer player in _registry.Value.GetAll<PlayerComponentsContainer>())
            {
                if (player == null || !player.IsSpawned || player.OwnerClientId != OwnerClientId) continue;
                holder = player;
                return !player.Health.IsDead;
            }
            return false;
        }

        private void SpawnFx(ParticleSystem prefab, Vector3 position, Quaternion rotation)
        {
            if (prefab == null) return;
            ParticleSystem fx = Instantiate(prefab, position, rotation);
            HeldItemTrainSpace.ApplySpace(fx, ResolveRiddenAnchor()); // struck on the train = sprays in the car's frame
            ParticleSystem.MainModule main = fx.main;
            fx.Play(withChildren: true);
            Destroy(fx.gameObject, main.duration + main.startLifetime.constantMax + 0.5f);
        }

        private void PlaySfx(SFXType clip, Vector3 position, in SfxTune baseline)
        {
            if (clip == SFXType.None) return;
            SfxTune tune = Tune(baseline);
            _audioService.Value.PlaySFX(clip, SFXBus.Body, position, tune.volume, tune.Rolloff());
        }

        private void OnBloodiedChanged(bool previous, bool current)
        {
            if (current) ApplyBloodMaterial();
        }

        private void ApplyBloodMaterial()
        {
            if (_bloodMaterial == null || _bloodRenderers == null) return;
            foreach (Renderer r in _bloodRenderers)
            {
                if (r == null) continue;
                Material[] mats = r.sharedMaterials;
                for (int i = 0; i < mats.Length; i++) mats[i] = _bloodMaterial;
                r.sharedMaterials = mats;
            }
        }

        private void CancelAction()
        {
            _actionCts?.Cancel();
            _altHeld = false;
            EndOwnerAction();
            HeldAction?.Stop(instant: true);
        }

        /// <summary>Owner: the strike/cut is over (finished or cancelled); hides the ring and unlocks the knife.</summary>
        private void EndOwnerAction()
        {
            _actionCts?.Dispose();
            _actionCts = null;
            if (_cutting)
            {
                _cutting = false;
                ShowRing(-1f);
            }
            _busy = false;
            _strikePending = false;
            SetLockedForUse(false);
        }
    }
}
