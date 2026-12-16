using Avgurenok.API;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Shared base for corpses that yield meat: the player corpse (PlayerCorpse) and the meat dog carcass
    /// (MeatDogCorpse). A regular Big item plus three things common to every body:
    /// - Meat: an IMeatSource with MeatPieces pieces. The furnace pays for all of them if thrown in whole;
    ///   butchering with the knife (IKnifeTarget) removes the body and spills the pieces and blood instead.
    /// - Warmth: a corpse can only lose warmth. It drains outside the train and stations (_coolingRate) and
    ///   holds steady inside. Only the frost stage (byte, same scale as PlayerWarmth) is networked; each machine
    ///   smooths the tint toward it (FrostTintView). At zero warmth the corpse freezes into a statue in place.
    /// - Ragdoll: ONLY the root is networked. Bones (CorpseRagdoll) simulate locally on every machine. Freezing
    ///   locks them kinematic for good; a subclass may first apply the living pose (<see cref="CopyLivingPose"/>).
    /// </summary>
    public abstract partial class MeatCorpse : HeldItemBase, IPersecutorFood, IKnifeTarget
    {
        private readonly System.Lazy<IRuntimeRegistry> _foodRegistry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        HeldItemBase IPersecutorFood.FoodItem => this;
        bool IPersecutorFood.IsWholeBody => true;

        [Header("Frozen solid")]
        [SerializeField] private CorpseRagdoll _ragdoll;

        [Tooltip("Frost on the body. Empty: taken from this object.")]
        [SerializeField] private FrostTintView _frostTint;

        [Header("Corpse Warmth")]
        [Tooltip("Units/sec the corpse loses outside the train and stations. 0.4 = full warmth to statue in ~4 minutes.")]
        [SerializeField, Min(0f)] private float _coolingRate = 0.4f;

        [Tooltip("How often the server checks whether the corpse lies somewhere warm (s).")]
        [SerializeField, Min(0.05f)] private float _homeCheckInterval = 0.5f;

        [Header("Butchering")]
        [Tooltip("Height above the corpse root where pieces spawn (m).")]
        [SerializeField, Min(0f)] private float _meatSpawnHeight = 0.45f;
        [Tooltip("Horizontal spread of pieces from the body center (m).")]
        [SerializeField, Min(0f)] private float _meatSpread = 0.35f;

        [Tooltip("Blood pool count when butchering. (0, 0) uses the BloodDecals default.")]
        [SerializeField] private Vector2Int _butcherPools = Vector2Int.zero;
        [Tooltip("Horizontal spread of pools from the body (m). Only used when a pool count is set.")]
        [SerializeField] private Vector2 _butcherPoolRadius = new(0.15f, 1f);
        [Tooltip("Size multiplier for butchering pools.")]
        [SerializeField, Min(0.1f)] private float _butcherPoolScale = 1f;

        private readonly NetworkVariable<bool> _frozenSolid = new(
            false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<byte> _frostStage = new(
            0, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<byte> _meatPieces = new(
            1, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private float _serverWarmth;
        private float _nextHomeCheck;
        private bool _serverIsHome;
        private bool _frozenApplied;

        /// <summary>Frozen into a statue instead of a ragdoll.</summary>
        public bool IsFrozenSolid => _frozenSolid.Value;

        /// <summary>Frost stage 0..PlayerWarmth.FrostStages, on every machine.</summary>
        public int FrostStage => _frostStage.Value;

        /// <summary>Meat pieces in the body: what the furnace pays for it whole and what butchering spills.</summary>
        public int MeatPieces => _meatPieces.Value;

        /// <summary>Server-only. Corpse warmth 0..PlayerWarmth.Max.</summary>
        public float Server_Warmth => _serverWarmth;

        protected CorpseRagdoll Ragdoll
        {
            get
            {
                if (_ragdoll == null) _ragdoll = GetComponentInChildren<CorpseRagdoll>(true);
                if (_ragdoll == null) _ragdoll = GetComponent<CorpseRagdoll>();
                return _ragdoll;
            }
        }

        /// <summary>
        /// Server-only, BEFORE Spawn. Warmth 0 spawns the corpse already frozen with peak frost. NetworkVariables can't be
        /// written before spawn (NGO warns), so the values wait here and land in OnNetworkSpawn, inside the spawn payload.
        /// </summary>
        protected void Server_InitCorpse(float warmth, int meatPieces)
        {
            _pendingMeatPieces = (byte)Mathf.Clamp(meatPieces, 1, byte.MaxValue);
            _serverWarmth = Mathf.Clamp(warmth, 0f, PlayerWarmth.Max);
            _hasPendingInit = true;
        }

        private bool _hasPendingInit;
        private byte _pendingMeatPieces;

        public override void OnNetworkSpawn()
        {
            if (IsServer && _hasPendingInit)
            {
                _hasPendingInit = false;
                _meatPieces.Value = _pendingMeatPieces;
                _frostStage.Value = (byte)PlayerWarmth.StageFor(_serverWarmth);
                _frozenSolid.Value = _serverWarmth <= 0f;
            }

            base.OnNetworkSpawn();
            _foodRegistry.Value.Register<IPersecutorFood>(this);

            if (_frostTint == null) _frostTint = GetComponent<FrostTintView>();
            if (_frostTint != null)
            {
                _frostTint.Target = StageToTint(_frostStage.Value);
                _frostTint.Snap();
            }

            _frostStage.OnValueChanged += HandleFrostStageChanged;
            _frozenSolid.OnValueChanged += HandleFrozenSolidChanged;

            if (_frozenSolid.Value) FreezeSolid(copyLivingPose: ShouldCopyLivingPoseOnSpawn());
        }

        public override void OnNetworkDespawn()
        {
            _frostStage.OnValueChanged -= HandleFrostStageChanged;
            _frozenSolid.OnValueChanged -= HandleFrozenSolidChanged;
            if (_foodRegistry.IsValueCreated) _foodRegistry.Value.Unregister<IPersecutorFood>(this);
            base.OnNetworkDespawn();
        }

        /// <summary>Whether a corpse spawned frozen should take the living body's pose. Only for fresh cold deaths.</summary>
        protected virtual bool ShouldCopyLivingPoseOnSpawn() => false;

        /// <summary>Poses the bones like the living body (which still exists when the corpse spawns).</summary>
        protected virtual void CopyLivingPose() { }

        // A held corpse can't be cut: its colliders are off, and stealing a carried body by knife isn't our genre.
        KnifeHitKind IKnifeTarget.KnifeHitKind => IsSpawned && !IsHeld.Value ? KnifeHitKind.Butcher : KnifeHitKind.None;

        /// <summary>
        /// Server-only. Turns the body into pieces: blood, MeatPieces pieces around the center, then Despawn.
        /// The striker (Knife) has already played the effect and sound for everyone without waiting for the server.
        /// </summary>
        void IKnifeTarget.Server_TakeKnifeHit(in KnifeStrike strike)
        {
            if (!IsServer || !IsSpawned || IsHeld.Value) return;
            Server_BreakApart(MeatPieces, strike.MeatPrefab);
        }

        /// <summary>Origin stamped on the meat this body yields (a Contributor's body marks it CrewBody).</summary>
        protected virtual ItemOrigin MeatOrigin => ItemOrigin.None;

        /// <summary>Where butchering pieces and blood come from.</summary>
        protected Vector3 BodyCenter => transform.position + Vector3.up * _meatSpawnHeight;

        /// <summary>Server-only. Blood, <paramref name="pieces"/> of meat around the center, then the body leaves the world.</summary>
        protected void Server_BreakApart(int pieces, NetworkObject meatPrefab)
        {
            if (!IsServer || !IsSpawned) return;

            Vector3 center = BodyCenter;
            BloodRpc(center);

            float startAngle = Random.value * 360f;
            for (int i = 0; i < pieces; i++)
            {
                Vector3 outward = Quaternion.Euler(0f, startAngle + i * 360f / pieces, 0f) * Vector3.forward;
                Meat.Server_Spawn(meatPrefab, center + outward * (pieces > 1 ? _meatSpread : 0f), outward, MeatOrigin);
            }

            Server_RemoveFromWorld();
        }

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void BloodRpc(Vector3 at)
        {
            if (_butcherPools.y <= 0) BloodDecals.TrySpawnPoolsAround(at);
            else BloodDecals.TrySpawnPoolsAround(at, _butcherPools, _butcherPoolRadius, _butcherPoolScale);
        }

        private void Update()
        {
            if (!IsServer || !IsSpawned || _frozenSolid.Value) return;

            if (Time.time >= _nextHomeCheck)
            {
                _nextHomeCheck = Time.time + _homeCheckInterval;
                _serverIsHome = IsInWarmPlace(transform.position);
            }
            if (_serverIsHome) return; // somewhere warm the corpse doesn't cool, but doesn't warm up either

            Server_SetWarmth(_serverWarmth - _coolingRate * Time.deltaTime);
        }

        /// <summary>Server-only. Drains warmth from the corpse (cheats, frost anomaly).</summary>
        public void Server_LoseWarmth(float amount)
        {
            if (!IsServer || !IsSpawned || _frozenSolid.Value || amount <= 0f) return;
            Server_SetWarmth(_serverWarmth - amount);
        }

        private void Server_SetWarmth(float warmth)
        {
            _serverWarmth = Mathf.Max(0f, warmth);
            byte stage = (byte)PlayerWarmth.StageFor(_serverWarmth);
            if (_frostStage.Value != stage) _frostStage.Value = stage;
            if (_serverWarmth <= 0f) _frozenSolid.Value = true;
        }

        private static bool IsInWarmPlace(Vector3 position)
        {
            if (!ServiceLocator.TryResolve(out IRuntimeRegistry registry)) return false;
            if (registry.TryGetFirst(out TrainAuthority train) && train.IsInsideAnyBoardingZone(position)) return true;
            return registry.TryGetFirst(out StationDirector stations) && stations.IsInsideStation(position);
        }

        private static float StageToTint(int stage) => (float)stage / PlayerWarmth.FrostStages;

        private void HandleFrostStageChanged(byte _, byte stage)
        {
            if (_frostTint != null) _frostTint.Target = StageToTint(stage);
        }

        private void HandleFrozenSolidChanged(bool _, bool frozen)
        {
            if (frozen) FreezeSolid(copyLivingPose: false);
        }

        /// <summary>Locks the ragdoll for good; for a fresh cold death, applies the living pose first.</summary>
        private void FreezeSolid(bool copyLivingPose)
        {
            if (_frozenApplied) return;
            _frozenApplied = true;

            // Pose BEFORE locking: kinematic bones hold exactly what was written to them.
            if (copyLivingPose) CopyLivingPose();
            if (Ragdoll != null) Ragdoll.LockPose();

            if (_frostTint != null) _frostTint.Target = 1f; // peak frost for a frozen body
        }
    }
}
