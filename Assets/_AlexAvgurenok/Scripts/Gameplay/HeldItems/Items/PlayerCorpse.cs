using Unity.Scripting.LifecycleManagement;
using Avgurenok.API;
using Cysharp.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Threading;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Player corpse: a MeatCorpse (Big item with meat, butchering, warmth and ragdoll). Spawned by the server only
    /// (PlayerHealth.Server_Kill → Server_Spawn). There is no cap, but ErrorThreshold or more at once means a leak,
    /// so the server logs an error for each new one.
    /// A heat-loss death spawns a frozen statue: each machine copies the pose from the dead player's LIVING body
    /// (bones match by name, same FBX) and the look from the moment of death; other corpses are dressed as Dead.
    /// The prefab model lies down (container rotated 270° on X) for the regular ragdoll, so the statue's pelvis is
    /// set in WORLD pose relative to the player root, not by local rotation. If a bone still ends up below the feet,
    /// the statue is lifted.
    /// Eyes are closed on every corpse by shifting the face atlas UV (_BaseMap_ST) via MaterialPropertyBlock.
    /// Meat pieces match what was left at death (PlayerHealth.MeatPiecesFor: Clean 4 … NoArm 1).
    /// </summary>
    public partial class PlayerCorpse : MeatCorpse
    {
        public const int ErrorThreshold = 5;

        protected override ItemOrigin MeatOrigin => ItemOrigin.CrewBody;

        [Header("Corpse")]
        [SerializeField] private ForgottenAppearance _appearance;

        [Header("Eyes")]
        [Tooltip("Face mesh. Empty: found by the name \"Face\".")]
        [SerializeField] private Renderer _faceRenderer;

        [Tooltip("Face UV offset to the closed-eyes tile in the T_Face_BaseColor atlas.")]
        [SerializeField] private Vector2 _closedEyesUvOffset = new(0.25f, 0f);

        private static readonly int BaseMapStId = Shader.PropertyToID("_BaseMap_ST");

        [AutoStaticsCleanup]
        private static readonly List<PlayerCorpse> ServerCorpses = new();

        private readonly NetworkVariable<ulong> _deadClientId = new(
            ulong.MaxValue, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<ForgottenDamageState> _look = new(
            ForgottenDamageState.Dead, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        // What the player wore at death (PlayerOutfitSync.Current): the corpse outlives the player object.
        private readonly NetworkVariable<PlayerOutfit> _outfit = new(
            default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        // Only a heat-loss death copies the living pose; a regular corpse that freezes later keeps its lying pose.
        private readonly NetworkVariable<bool> _diedOfHeatLoss = new(
            false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        /// <summary>OwnerClientId of the dead player at the moment of death.</summary>
        public ulong DeadClientId => _deadClientId.Value;

        /// <summary>Pelvis bone: the body's visual center wherever the ragdoll lies. Null without a ragdoll.</summary>
        public Transform CenterBone => Ragdoll != null ? Ragdoll.AnchorBone : null;

        /// <summary>
        /// Server-only. Spawns the corpse at the death spot. Warmth 0 (heat-loss death) spawns a statue with peak frost.
        /// A nonzero <paramref name="velocity"/> flings a non-frozen corpse (a monster's blow).
        /// </summary>
        public static PlayerCorpse Server_Spawn(NetworkObject prefab, Vector3 position, Quaternion rotation,
            ulong deadClientId, float warmth, ForgottenDamageState look = ForgottenDamageState.Dead, int meatPieces = 1,
            Vector3 velocity = default, PlayerOutfit outfit = default)
        {
            NetworkObject instance = Instantiate(prefab, position, rotation);
            var corpse = instance.GetComponent<PlayerCorpse>();
            corpse._pendingDeadClientId = deadClientId;
            corpse._pendingLook = look;
            corpse._pendingOutfit = outfit;
            corpse._hasPending = true;
            corpse.Server_InitCorpse(warmth, meatPieces);
            instance.Spawn(destroyWithScene: true);

            if (velocity.sqrMagnitude > 0.0001f && !corpse._diedOfHeatLoss.Value)
                corpse.Server_ReleaseAsFreshSpawn(velocity, UnityEngine.Random.onUnitSphere * 4f);
            return corpse;
        }

        [Header("Knife death")]
        [Tooltip("A knife-killed body bursts after this long into blood and one piece of meat unless butchered first, s.")]
        [SerializeField, Min(0.5f)] private float _knifeBurstDelay = 3f;
        [SerializeField] private SFXType _knifeBurstSfx = SFXType.KnifeButcherHit0;
        [SerializeField, Range(0f, 1f)] private float _knifeBurstVolume = 1f;
        [Tooltip("Blood drop multiplier of the burst (knife hits use 1).")]
        [SerializeField, Min(0f)] private float _knifeBurstSplatter = 14f;

        private readonly Lazy<IAudioWriteService> _audio = new(() => ServiceLocator.Resolve<IAudioWriteService>());

        /// <summary>
        /// Server-only. A knife-killed body bursts after _knifeBurstDelay into blood and ONE piece of meat unless someone
        /// butchers it first, and nobody may pick it up meanwhile (Server_MarkConsumed). So a crewmate stabbed right before
        /// a station can't be carried to the altar well to dodge the death penalty.
        /// </summary>
        public void Server_ArmKnifeBurst(NetworkObject meatPrefab)
        {
            if (!IsServer || !IsSpawned) return;
            Server_MarkConsumed();
            KnifeBurstAsync(meatPrefab, this.GetCancellationTokenOnDestroy()).Forget();
        }

        private async UniTaskVoid KnifeBurstAsync(NetworkObject meatPrefab, CancellationToken token)
        {
            await UniTask.Delay(TimeSpan.FromSeconds(_knifeBurstDelay), cancellationToken: token);
            if (!IsSpawned) return; // butchered in time
            KnifeBurstRpc(BodyCenter);
            Server_BreakApart(1, meatPrefab);
        }

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void KnifeBurstRpc(Vector3 at)
        {
            BloodDecals.TryEmitSplatter(at, _knifeBurstSplatter, 1.6f, 4f);
            if (_knifeBurstSfx != SFXType.None)
                _audio.Value.PlaySFX(_knifeBurstSfx, at, _knifeBurstVolume, new SFXRolloff(2f, 30f, AudioRolloffMode.Linear));
        }

        // Server_Spawn values; NetworkVariables are written in OnNetworkSpawn (NGO warns about writes before spawn).
        private bool _hasPending;
        private ulong _pendingDeadClientId;
        private ForgottenDamageState _pendingLook;
        private PlayerOutfit _pendingOutfit;

        public override void OnNetworkSpawn()
        {
            if (IsServer && _hasPending)
            {
                _hasPending = false;
                _deadClientId.Value = _pendingDeadClientId;
                _look.Value = _pendingLook;
                _outfit.Value = _pendingOutfit;
                _diedOfHeatLoss.Value = Server_Warmth <= 0f;
            }

            // Look before base, so freezing on spawn tints the correct materials.
            if (_appearance != null)
            {
                _appearance.SetOutfit(_outfit.Value);
                _appearance.SetState(_look.Value);
            }
            CloseEyes();

            base.OnNetworkSpawn();

            if (!IsServer) return;
            ServerCorpses.Add(this);
            ServerCorpses.RemoveAll(c => c == null || !c.IsSpawned);
            if (ServerCorpses.Count >= ErrorThreshold)
                Debug.LogError($"[{nameof(PlayerCorpse)}] {ServerCorpses.Count} corpses on the scene at once " +
                               $"(threshold {ErrorThreshold}); something is spawning them without cleanup.", this);
        }

        public override void OnNetworkDespawn()
        {
            ServerCorpses.Remove(this);
            base.OnNetworkDespawn();
        }

        // Only while the dead player is still dead; otherwise a late joiner would copy the pose of a revived player.
        protected override bool ShouldCopyLivingPoseOnSpawn() => _diedOfHeatLoss.Value && IsDeadPlayerStillDead();

        private bool IsDeadPlayerStillDead()
        {
            foreach (PlayerComponentsContainer player in FindObjectsByType<PlayerComponentsContainer>(FindObjectsInactive.Exclude))
                if (player.IsSpawned && player.OwnerClientId == DeadClientId) return player.Health.IsDead;
            return false;
        }

        /// <summary>Shifts the face UV to the closed-eyes tile, on every machine, for any death.</summary>
        private void CloseEyes()
        {
            if (_faceRenderer == null)
                foreach (Renderer r in GetComponentsInChildren<Renderer>(true))
                    if (r.name == "Face") { _faceRenderer = r; break; }
            if (_faceRenderer == null || _faceRenderer.sharedMaterial == null) return;

            Material face = _faceRenderer.sharedMaterial;
            Vector4 st = face.HasProperty(BaseMapStId) ? face.GetVector(BaseMapStId) : new Vector4(1f, 1f, 0f, 0f);
            st.z += _closedEyesUvOffset.x;
            st.w += _closedEyesUvOffset.y;

            var block = new MaterialPropertyBlock();
            _faceRenderer.GetPropertyBlock(block, 0);
            block.SetVector(BaseMapStId, st);
            _faceRenderer.SetPropertyBlock(block, 0);
        }

        /// <summary>
        /// Copies the living body's bone rotations onto the corpse's same-named bones. The body is still in its last
        /// animator pose since the corpse spawns on the death tick. If the body is gone (player left), the statue
        /// keeps the prefab pose; that's not an error.
        /// </summary>
        protected override void CopyLivingPose()
        {
            Animator source = null;
            Transform sourceRoot = null;
            foreach (PlayerComponentsContainer player in FindObjectsByType<PlayerComponentsContainer>(FindObjectsInactive.Exclude))
            {
                if (!player.IsSpawned || player.OwnerClientId != DeadClientId) continue;
                PlayerBodyAnimator body = player.GetComponentInChildren<PlayerBodyAnimator>(true);
                if (body != null) { source = body.Animator; sourceRoot = player.Root; }
                break;
            }
            Transform anchor = Ragdoll != null ? Ragdoll.AnchorBone : null;
            if (source == null || anchor == null) return;

            CorpsePose.CopyBones(source.transform, sourceRoot, anchor, transform);
            KeepAboveRoot(anchor);
        }

        /// <summary>Safety net: lifts the statue if the bottom of the bone colliders dropped below the feet (root level).</summary>
        private void KeepAboveRoot(Transform anchor)
        {
            Physics.SyncTransforms();

            float lowest = float.MaxValue;
            foreach (Collider bone in anchor.GetComponentsInChildren<Collider>(true))
                lowest = Mathf.Min(lowest, bone.bounds.min.y);
            if (lowest >= transform.position.y - 0.02f) return;

            anchor.position += Vector3.up * (transform.position.y - lowest);
            Physics.SyncTransforms();
        }
    }
}
