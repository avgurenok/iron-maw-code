using Avgurenok.API;
using System;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>What the dog's body shows. Sent over the network as a byte: only append new values.</summary>
    public enum MeatDogPose : byte
    {
        Idle,
        Walk,
        Trot,
        Run,
        Graze,
    }

    /// <summary>Why the dog died; determines what kind of corpse it leaves.</summary>
    public enum MeatDogDeath : byte
    {
        Knife, // carcass falls on its side, ragdolled
        Frost, // statue in whatever pose the anomaly caught it
        Harpoon, // carcass on its side with no knockback: the harpoon holds it
    }

    /// <summary>
    /// Body of a single harmless meat dog. The server-side herd (MeatDogHerd) makes decisions; the body executes them:
    /// turns, accelerates, sticks to the ground, freezes, takes hits, dies.
    /// Network: NetworkTransform (server authority, Y rotation only) plus three rarely changing bytes: pose, wounds,
    /// frost stage. Animation speed is derived locally from visible root motion; an idle herd sends nothing.
    /// Every knife hit is a wound; the _hitsToKill-th one kills and spawns a MeatDogCorpse.
    /// Inside a frost anomaly (zone geometry, not a trigger) frost goes 0 to 1 over _freezeSeconds, slowing the dog;
    /// at 1 it dies as a statue. Outside, frost thaws slowly.
    /// </summary>
    [RequireComponent(typeof(NetworkObject))]
    public class MeatDog : NetworkBehaviour, IKnifeTarget, IHarpoonTarget, IHarpoonLethal, IRuntimable
    {
        [Header("Body")]
        [Tooltip("Knife hits until death.")]
        [SerializeField, Min(1)] private int _hitsToKill = 3;
        [Tooltip("Meat pieces in the carcass.")]
        [SerializeField, Min(1)] private int _meatPieces = 3;
        [Tooltip("Carcass prefab (MeatDogCorpse).")]
        [SerializeField, RequiredValue] private NetworkObject _corpsePrefab;

        [Header("Movement")]
        [Tooltip("Acceleration (m/s²).")]
        [SerializeField, Min(0.1f)] private float _acceleration = 10f;
        [Tooltip("Deceleration (m/s²).")]
        [SerializeField, Min(0.1f)] private float _deceleration = 14f;
        [Tooltip("Ground the dog walks on (server, downward raycast every frame).")]
        [SerializeField] private LayerMask _groundMask = 1;

        [Header("Frost")]
        [Tooltip("Seconds inside an anomaly until death as a statue. Speed drops linearly, so a dog running at 5 m/s covers about half of this × 5 m.")]
        [SerializeField, Min(0.2f)] private float _freezeSeconds = 3.5f;
        [Tooltip("Frost (fraction of the scale) lost per second outside.")]
        [SerializeField, Min(0f)] private float _thawPerSecond = 0.2f;

        [Header("Presentation")]
        [SerializeField, RequiredValue] private Animator _animator;
        [Tooltip("Body renderers; their material is swapped after the first wound.")]
        [SerializeField] private Renderer[] _bodyRenderers;
        [SerializeField, RequiredValue] private Material _bloodMaterial;
        [SerializeField] private FrostTintView _frostTint;
        [Tooltip("Root speed (m/s) at which the Walk clip plays 1:1.")]
        [SerializeField, Min(0.1f)] private float _walkClipSpeed = 1.2f;
        [Tooltip("Root speed (m/s) at which the Run clip plays 1:1.")]
        [SerializeField, Min(0.1f)] private float _runClipSpeed = 5f;
        [SerializeField, Min(0f)] private float _crossFadeSeconds = 0.15f;

        [Header("Blood (per wound)")]
        [SerializeField] private Vector2Int _woundPools = new(1, 2);
        [SerializeField] private Vector2 _woundPoolRadius = new(0.1f, 0.6f);

        // Sounds: AudioTuning -> MeatDog.

        private readonly NetworkVariable<MeatDogPose> _pose = new(
            MeatDogPose.Idle, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<byte> _wounds = new(
            0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<byte> _frostStage = new(
            0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private static readonly int IdleState = Animator.StringToHash("Idle");
        private static readonly int WalkState = Animator.StringToHash("Walk");
        private static readonly int RunState = Animator.StringToHash("Run");
        private static readonly int GrazeState = Animator.StringToHash("Graze");

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private readonly Lazy<IAudioWriteService> _audio = new(() => ServiceLocator.Resolve<IAudioWriteService>());

        // All machines: presentation.
        private int _shownState;
        private bool _bloodApplied;
        private Vector3 _lastPosition;
        private float _visibleSpeed;
        private Renderer _visibilityProbe;

        // Server: body.
        private float _speed;
        private float _frost;
        private bool _dying;

        /// <summary>Server-only: the herd this dog belongs to (set by MeatDogHerd).</summary>
        public MeatDogHerd Server_Herd { get; set; }

        public bool IsAlive => IsSpawned && !_dying;
        public int Wounds => _wounds.Value;
        public int HitsToKill => _hitsToKill;
        public MeatDogPose Pose => _pose.Value;

        /// <summary>Server-only. Current body speed (m/s).</summary>
        public float Server_Speed => _speed;

        /// <summary>Server-only. Frost 0..1 (1 means death as a statue).</summary>
        public float Server_Frost => _frost;

        /// <summary>Skeleton of the living body; the carcass copies its pose from it.</summary>
        public Transform Skeleton => _animator != null ? _animator.transform : transform;

        /// <summary>Heading on the ground plane.</summary>
        public Vector3 Forward => Vector3.ProjectOnPlane(transform.forward, Vector3.up).normalized;

        private void Awake()
        {
            if (_frostTint == null) _frostTint = GetComponent<FrostTintView>();
            if (_bodyRenderers != null)
                foreach (Renderer r in _bodyRenderers)
                    if (r != null) { _visibilityProbe = r; break; }

            // Updated manually on retro ticks, like the player body.
            if (_animator != null) _animator.enabled = false;
            Transform skeleton = Skeleton;
            _skeletonBasePos = skeleton.localPosition;
            _skeletonBaseRot = skeleton.localRotation;
        }

        // ─── Bite: no clip in the FBX, so a procedural lunge of the whole skeleton on retro ticks ──────────────

        [Header("Bite")]
        [Tooltip("Lunge length of the bite (m) and its nose-down pitch (deg).")]
        [SerializeField] private Vector2 _biteLunge = new(0.35f, 14f);
        [SerializeField] [Min(0.05f)] private float _biteSeconds = 0.4f;

        private Vector3 _skeletonBasePos;
        private Quaternion _skeletonBaseRot;
        private float _biteStartedAt = -100f;

        /// <summary>Server-only. One bite on <paramref name="target"/>: damage, then the lunge on every machine.</summary>
        public void Server_Bite(PlayerComponentsContainer target, int damage)
        {
            if (!IsServer || !IsAlive || target == null || target.Health == null || target.Health.IsDead) return;
            target.Health.Server_ApplyDamage(damage, PlayerDeathCause.MeatDogs);
            BiteRpc(target.Root.position + Vector3.up * 0.6f);
        }

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void BiteRpc(Vector3 at)
        {
            _biteStartedAt = Time.time;
            PlaySfx(AudioTuningSO.Instance.MeatDog.bite, at);
        }

        /// <summary>Server-only. One growl at this dog, heard on every machine (3D at the dog).</summary>
        public void Server_Growl()
        {
            if (!IsServer || !IsAlive || !AudioTuningSO.Instance.MeatDog.growl.IsSet) return;
            GrowlRpc();
        }

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void GrowlRpc() => PlaySfx(AudioTuningSO.Instance.MeatDog.growl, transform.position + Vector3.up * 0.5f);

        /// <summary>Server-only. Direct planar shift (pack overlap resolution); keeps the dog on the ground.</summary>
        public void Server_Nudge(Vector3 delta)
        {
            if (!IsServer || !IsAlive || _harpooned) return;
            delta.y = 0f;
            Vector3 p = transform.position + delta;
            p.y = GroundHeight(p, transform.position.y);
            transform.position = p;
        }

        /// <summary>Lunge curve: fast strike out (first 30%), slower recoil.</summary>
        private void ApplyBitePose()
        {
            float t = (Time.time - _biteStartedAt) / _biteSeconds;
            float k = t is < 0f or >= 1f ? 0f : t < 0.3f ? t / 0.3f : 1f - (t - 0.3f) / 0.7f;
            Transform skeleton = Skeleton;
            Vector3 fwd = Quaternion.Inverse(skeleton.parent != null ? skeleton.parent.rotation : Quaternion.identity) * Forward;
            skeleton.localPosition = _skeletonBasePos + fwd * (_biteLunge.x * k);
            skeleton.localRotation = Quaternion.AngleAxis(_biteLunge.y * k, Vector3.Cross(Vector3.up, fwd).normalized) * _skeletonBaseRot;
        }

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            _registry.Value.Register(this);

            _wounds.OnValueChanged += HandleWoundsChanged;
            _frostStage.OnValueChanged += HandleFrostStageChanged;

            if (_wounds.Value > 0) ApplyBlood();
            if (_frostTint != null)
            {
                _frostTint.Target = StageToTint(_frostStage.Value);
                _frostTint.Snap();
            }

            _lastPosition = transform.position;
            _shownState = 0;
            if (_animator != null)
            {
                _animator.Play(StateFor(_pose.Value), 0, UnityEngine.Random.value); // so the herd doesn't walk in lockstep
                _animator.Update(0f);
            }
        }

        public override void OnNetworkDespawn()
        {
            _wounds.OnValueChanged -= HandleWoundsChanged;
            _frostStage.OnValueChanged -= HandleFrostStageChanged;
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry)) registry.Unregister(this);
            Server_Herd?.Server_Forget(this);
            Server_Herd = null;
            base.OnNetworkDespawn();
        }

        /// <summary>
        /// Server-only. Body step: turn the heading toward <paramref name="direction"/> at most
        /// <paramref name="turnDegreesPerSecond"/>, approach <paramref name="targetSpeed"/>, move along the heading
        /// (not the desired direction, so turns are physical) and snap to the ground. Frost scales speed down.
        /// A zero direction means stand still without changing the heading.
        /// </summary>
        public void Server_Step(Vector3 direction, float targetSpeed, float turnDegreesPerSecond, MeatDogPose pose, float dt)
        {
            if (!IsServer || !IsAlive || dt <= 0f || _harpooned) return;

            Server_UpdateFrost(dt);
            if (!IsAlive) return;

            float frostFactor = 1f - _frost;
            targetSpeed *= frostFactor;

            Vector3 flat = Vector3.ProjectOnPlane(direction, Vector3.up);
            Vector3 heading = Forward;
            if (flat.sqrMagnitude > 0.0001f)
            {
                heading = Vector3.RotateTowards(heading, flat.normalized, turnDegreesPerSecond * Mathf.Deg2Rad * dt, 0f);
            }
            else targetSpeed = 0f;

            float rate = targetSpeed > _speed ? _acceleration : _deceleration;
            _speed = Mathf.MoveTowards(_speed, targetSpeed, rate * dt);

            Vector3 position = transform.position + heading * (_speed * dt);
            position.y = GroundHeight(position, transform.position.y);
            transform.SetPositionAndRotation(position, Quaternion.LookRotation(heading, Vector3.up));

            // A freezing body keeps its last pose; fading motion reads better than a pose switch.
            if (_frost < 0.5f && _pose.Value != pose) _pose.Value = pose;
        }

        // ─── Harpoon: kills on the spot; the carcass is what gets reeled in ──────────────

        /// <summary>
        /// One wound (blood, death cry, bloodied carcass), then death in place. The carcass gets no knockback and no
        /// spin, so the harpoon that holds it does not see it fly off.
        /// </summary>
        HarpoonHitResult IHarpoonLethal.Server_TakeHarpoonHit(Vector3 at)
        {
            if (!IsServer || !IsAlive) return HarpoonHitResult.Hold;
            _wounds.Value = (byte)Mathf.Min(_wounds.Value + 1, byte.MaxValue);
            WoundRpc(at, lethal: true);
            MeatDogCorpse corpse = Server_Die(MeatDogDeath.Harpoon, Vector3.zero);
            return corpse != null ? HarpoonHitResult.OnBody(corpse.NetworkObject) : HarpoonHitResult.Hold;
        }

        // Fallback drag of a living dog (no carcass prefab): the server drives the body while it is reeled in.
        private bool _harpooned;

        Transform IHarpoonTarget.HarpoonBody => transform;
        bool IHarpoonTarget.CanBeDragged => IsAlive;
        bool IHarpoonTarget.IsHarpoonDriver => IsServer;
        float IHarpoonTarget.HarpoonLyingRadius => 0f;

        void IHarpoonTarget.Harpoon_BeginDrag()
        {
            if (!IsServer) return;
            _harpooned = true;
            _speed = 0f;
        }

        void IHarpoonTarget.Harpoon_DragTo(Vector3 rootPosition)
        {
            if (!IsServer) return;
            _harpooned = true;
            transform.position = rootPosition;
        }

        void IHarpoonTarget.Harpoon_EndDrag(Vector3 rootPosition)
        {
            if (!IsServer) return;
            transform.position = rootPosition;
            _speed = 0f;
            _harpooned = false;
        }

        void IHarpoonTarget.Harpoon_AbortDrag()
        {
            _speed = 0f;
            _harpooned = false;
        }

        private float GroundHeight(Vector3 at, float fallback)
        {
            Vector3 origin = at + Vector3.up * 1.5f;
            return Physics.Raycast(origin, Vector3.down, out RaycastHit hit, 4f, _groundMask, QueryTriggerInteraction.Ignore)
                ? hit.point.y
                : fallback;
        }

        private void Server_UpdateFrost(float dt)
        {
            bool inside = false;
            foreach (FrostAnomalyZone zone in FrostAnomalyZone.All)
                if (zone != null && zone.ContainsPlanar(transform.position)) { inside = true; break; }

            _frost = inside
                ? Mathf.Min(1f, _frost + dt / _freezeSeconds)
                : Mathf.Max(0f, _frost - _thawPerSecond * dt);

            byte stage = (byte)Mathf.RoundToInt(_frost * PlayerWarmth.FrostStages);
            if (_frostStage.Value != stage) _frostStage.Value = stage;

            if (_frost >= 1f) Server_Die(MeatDogDeath.Frost, Vector3.zero);
        }

        KnifeHitKind IKnifeTarget.KnifeHitKind => IsAlive ? KnifeHitKind.Flesh : KnifeHitKind.None;

        void IKnifeTarget.Server_TakeKnifeHit(in KnifeStrike strike)
        {
            Vector3 from = strike.Attacker != null ? strike.Attacker.Root.position : transform.position - Forward;
            Server_Wound(from, strike.Attacker);
        }

        /// <summary>
        /// Server-only. A wound from a hit coming from <paramref name="from"/>: blood, blood material, herd panic.
        /// The last wound kills, knocking the carcass away from the hit.
        /// </summary>
        public void Server_Wound(Vector3 from, PlayerComponentsContainer attacker = null)
        {
            if (!IsServer || !IsAlive) return;

            _wounds.Value = (byte)Mathf.Min(_wounds.Value + 1, byte.MaxValue);
            WoundRpc(transform.position + Vector3.up * 0.4f, _wounds.Value >= _hitsToKill);

            Vector3 away = Vector3.ProjectOnPlane(transform.position - from, Vector3.up);
            if (_wounds.Value >= _hitsToKill)
            {
                Server_Die(MeatDogDeath.Knife, away.sqrMagnitude > 0.0001f ? away.normalized : Forward);
                return;
            }

            Server_Herd?.Server_OnMemberWounded(this, from, attacker);
        }

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void WoundRpc(Vector3 at, bool lethal)
        {
            BloodDecals.TrySpawnPoolsAround(at, _woundPools, _woundPoolRadius);
            PlaySfx(lethal ? AudioTuningSO.Instance.MeatDog.death : AudioTuningSO.Instance.MeatDog.wound, at);
        }

        /// <summary>
        /// Server-only. Death: a carcass spawns in place (each machine copies the pose from the living body,
        /// which still exists when the carcass spawn arrives), then the body despawns.
        /// </summary>
        public MeatDogCorpse Server_Die(MeatDogDeath cause, Vector3 knockback)
        {
            if (!IsServer || !IsAlive) return null;
            _dying = true;

            Server_Herd?.Server_OnMemberDied(this, cause);
            MeatDogCorpse corpse = MeatDogCorpse.Server_Spawn(_corpsePrefab, this, cause, _meatPieces, knockback);
            NetworkObject.Despawn(destroy: true);
            return corpse;
        }

        private void LateUpdate()
        {
            if (!IsSpawned) return;

            float dt = Time.deltaTime;
            if (dt > 0f)
            {
                Vector3 delta = transform.position - _lastPosition;
                delta.y = 0f;
                if (!WorldOrigin.IsJump(delta)) _visibleSpeed = Mathf.Lerp(_visibleSpeed, delta.magnitude / dt, 1f - Mathf.Exp(-10f * dt));
            }
            _lastPosition = transform.position;

            if (_animator == null || !RetroAnimationClock.Ticked) return;
            if (_visibilityProbe != null && !_visibilityProbe.isVisible) return;

            MeatDogPose pose = _pose.Value;
            int state = StateFor(pose);
            if (state != _shownState)
            {
                _shownState = state;
                _animator.CrossFadeInFixedTime(state, _crossFadeSeconds);
            }

            float frostFactor = 1f - StageToTint(_frostStage.Value);
            _animator.Update(RetroAnimationClock.StepDeltaTime * PlaybackScale(pose) * frostFactor);
            ApplyBitePose();
        }

        private float PlaybackScale(MeatDogPose pose) => pose switch
        {
            MeatDogPose.Walk => Mathf.Clamp(_visibleSpeed / _walkClipSpeed, 0.5f, 1.8f),
            MeatDogPose.Trot or MeatDogPose.Run => Mathf.Clamp(_visibleSpeed / _runClipSpeed, 0.6f, 1.4f),
            _ => 1f,
        };

        private static int StateFor(MeatDogPose pose) => pose switch
        {
            MeatDogPose.Walk => WalkState,
            MeatDogPose.Trot or MeatDogPose.Run => RunState,
            MeatDogPose.Graze => GrazeState,
            _ => IdleState,
        };

        private static float StageToTint(int stage) => (float)stage / PlayerWarmth.FrostStages;

        private void HandleWoundsChanged(byte _, byte wounds)
        {
            if (wounds > 0) ApplyBlood();
        }

        private void HandleFrostStageChanged(byte _, byte stage)
        {
            if (_frostTint != null) _frostTint.Target = StageToTint(stage);
        }

        private void ApplyBlood()
        {
            if (_bloodApplied || _bloodMaterial == null || _bodyRenderers == null) return;
            _bloodApplied = true;
            foreach (Renderer r in _bodyRenderers)
            {
                if (r == null) continue;
                Material[] mats = r.sharedMaterials;
                for (int i = 0; i < mats.Length; i++) mats[i] = _bloodMaterial;
                r.sharedMaterials = mats;
            }
            if (_frostTint != null) _frostTint.Reapply(); // tint is computed from the new material's color
        }

        private void PlaySfx(in SfxCue cue, Vector3 at)
        {
            if (!cue.IsSet) return;
            _audio.Value.PlaySFX(cue.sfx, at, cue.tune.volume, cue.tune.Rolloff());
        }
    }
}
