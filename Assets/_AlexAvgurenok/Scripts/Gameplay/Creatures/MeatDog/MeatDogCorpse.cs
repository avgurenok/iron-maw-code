using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Meat dog carcass: a Big MeatCorpse that can be carried, thrown into the furnace whole, or butchered
    /// into MeatPieces. The furnace pays the same either way.
    /// Knife death: lies on its side, ragdolled, with a slight knockback. Frost death: standing statue in the pose
    /// the anomaly caught it (copied from the living body, which still exists when the carcass spawns).
    /// Uses the blood material if the dog had at least one wound.
    /// </summary>
    public class MeatDogCorpse : MeatCorpse
    {
        [Header("Dog corpse")]
        [Tooltip("Carcass renderers; they get the blood material if the dog was wounded.")]
        [SerializeField] private Renderer[] _bodyRenderers;
        [SerializeField] private Material _bloodMaterial;

        [Tooltip("Root height above the ground of a carcass lying on its side (m): half the body thickness.")]
        [SerializeField, Min(0f)] private float _lyingRootHeight = 0.24f;
        [Tooltip("Knockback speed from the killing blow (m/s).")]
        [SerializeField, Min(0f)] private float _knockbackSpeed = 1.6f;

        private readonly NetworkVariable<ulong> _sourceDogId = new(
            ulong.MaxValue, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<bool> _bloodied = new(
            false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        // Froze in an anomaly: the statue takes the living dog's pose.
        private readonly NetworkVariable<bool> _diedFrozen = new(
            false, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        // Server: knockback velocity applied after spawn (dormancy release happens after Spawn).
        private Vector3 _pendingKnockback;

        // Server_Spawn values; NetworkVariables are written in OnNetworkSpawn (NGO warns about writes before spawn).
        private bool _hasPending;
        private ulong _pendingSourceDogId;
        private bool _pendingBloodied;
        private bool _pendingDiedFrozen;

        /// <summary>Server-only. Spawns a carcass in place of <paramref name="dog"/>; the dog despawns itself.</summary>
        public static MeatDogCorpse Server_Spawn(NetworkObject prefab, MeatDog dog, MeatDogDeath cause, int meatPieces, Vector3 knockback)
        {
            if (prefab == null || dog == null) return null;

            bool frozen = cause == MeatDogDeath.Frost;
            Vector3 position = dog.transform.position;
            Quaternion rotation = Quaternion.LookRotation(dog.Forward, Vector3.up);

            var corpsePrefab = prefab.GetComponent<MeatDogCorpse>();
            if (!frozen && corpsePrefab != null)
            {
                // Fall on the side away from the hit; lift the root by half the body thickness.
                float side = Vector3.Dot(knockback, rotation * Vector3.right) >= 0f ? -90f : 90f;
                rotation *= Quaternion.Euler(0f, 0f, side);
                position += Vector3.up * corpsePrefab._lyingRootHeight;
            }

            NetworkObject instance = Instantiate(prefab, position, rotation);
            var corpse = instance.GetComponent<MeatDogCorpse>();
            corpse._pendingSourceDogId = dog.NetworkObjectId;
            corpse._pendingBloodied = dog.Wounds > 0;
            corpse._pendingDiedFrozen = frozen;
            corpse._hasPending = true;
            corpse.Server_InitCorpse(frozen ? 0f : PlayerWarmth.Max, meatPieces);
            corpse._pendingKnockback = frozen ? Vector3.zero : knockback * corpse._knockbackSpeed;
            instance.Spawn(destroyWithScene: true);

            // The statue stays where placed (authored rest); the carcass is live physics and falls.
            // A harpooned one gets no toss at all: it is on the rope.
            if (cause == MeatDogDeath.Harpoon) corpse.Server_ReleaseAsFreshSpawn(Vector3.zero, Vector3.zero);
            else if (!frozen)
                corpse.Server_ReleaseAsFreshSpawn(corpse._pendingKnockback + Vector3.up * 0.5f,
                    Random.onUnitSphere * 1.5f);
            return corpse;
        }

        public override void OnNetworkSpawn()
        {
            if (IsServer && _hasPending)
            {
                _hasPending = false;
                _sourceDogId.Value = _pendingSourceDogId;
                _bloodied.Value = _pendingBloodied;
                _diedFrozen.Value = _pendingDiedFrozen;
            }

            if (_bloodied.Value) ApplyBlood();

            // The ragdoll starts from the death pose; the statue does the same via the base class (before locking).
            if (!_diedFrozen.Value) CopyLivingPose();

            base.OnNetworkSpawn();
        }

        protected override bool ShouldCopyLivingPoseOnSpawn() => _diedFrozen.Value;

        protected override void CopyLivingPose()
        {
            if (!NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(_sourceDogId.Value, out NetworkObject source)) return;
            var dog = source.GetComponent<MeatDog>();
            Transform anchor = Ragdoll != null ? Ragdoll.AnchorBone : null;
            if (dog == null || anchor == null) return;

            CorpsePose.CopyBones(dog.Skeleton, dog.transform, anchor, transform);
            Physics.SyncTransforms();
        }

        private void ApplyBlood()
        {
            if (_bloodMaterial == null || _bodyRenderers == null) return;
            foreach (Renderer r in _bodyRenderers)
            {
                if (r == null) continue;
                Material[] mats = r.sharedMaterials;
                for (int i = 0; i < mats.Length; i++) mats[i] = _bloodMaterial;
                r.sharedMaterials = mats;
            }
        }
    }
}
