using Cysharp.Threading.Tasks;
using System;
using System.Threading;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Pouch contents. A pouched item stays spawned with all its state; it is server-owned with
    /// IsHeld = true and CurrentSlot = Pouched. Every machine derives "hidden" from CurrentSlot alone,
    /// so late joiners and interest re-shows hide it from the spawn payload without asking the pouch.
    /// The pouch only drives the pose (see Pouch). TrainRelativeSync stands down like for a worn hat,
    /// so a pouched item costs no traffic.
    /// </summary>
    public abstract partial class HeldItemBase
    {
        private bool _pouchedLocally;
        private bool[] _pouchRendererStates;
        private Light[] _pouchLights;
        private bool[] _pouchLightStates;

        /// <summary>Hidden inside a pouch on THIS machine. Mirrors CurrentSlot == Pouched.</summary>
        public bool IsPouchedLocally => _pouchedLocally;

        private void InitializePouchState()
        {
            CurrentSlot.OnValueChanged += OnSlotChangedForPouch;
            SetPouchedLocally(CurrentSlot.Value == HeldSlot.Pouched);
        }

        private void ShutdownPouchState()
        {
            CurrentSlot.OnValueChanged -= OnSlotChangedForPouch;
            SetPouchedLocally(false);
        }

        private void OnSlotChangedForPouch(HeldSlot _, HeldSlot slot) => SetPouchedLocally(slot == HeldSlot.Pouched);

        private void SetPouchedLocally(bool pouched)
        {
            if (_pouchedLocally == pouched) return;
            _pouchedLocally = pouched;

            if (pouched)
            {
                EnterInertHoldState();
                PrepareRigidbodyForHold();
                TrainSync?.NotifyWorn(true);
            }
            else
            {
                TrainSync?.NotifyWorn(false);
            }

            ApplyPouchVisibility(!pouched);
            RefreshColliderState();
        }

        // Restores the authored enabled states rather than forcing everything on.
        private void ApplyPouchVisibility(bool visible)
        {
            Renderer[] renderers = _cachedRenderers ??= GetComponentsInChildren<Renderer>(includeInactive: true);
            _pouchLights ??= GetComponentsInChildren<Light>(includeInactive: true);

            if (!visible)
            {
                _pouchRendererStates = new bool[renderers.Length];
                for (int i = 0; i < renderers.Length; i++)
                {
                    if (renderers[i] == null) continue;
                    _pouchRendererStates[i] = renderers[i].enabled;
                    renderers[i].enabled = false;
                }

                _pouchLightStates = new bool[_pouchLights.Length];
                for (int i = 0; i < _pouchLights.Length; i++)
                {
                    if (_pouchLights[i] == null) continue;
                    _pouchLightStates[i] = _pouchLights[i].enabled;
                    _pouchLights[i].enabled = false;
                }
                return;
            }

            if (_pouchRendererStates != null)
            {
                for (int i = 0; i < renderers.Length && i < _pouchRendererStates.Length; i++)
                    if (renderers[i] != null) renderers[i].enabled = _pouchRendererStates[i];
            }

            if (_pouchLightStates != null)
            {
                for (int i = 0; i < _pouchLights.Length && i < _pouchLightStates.Length; i++)
                    if (_pouchLights[i] != null) _pouchLights[i].enabled = _pouchLightStates[i];
            }
        }

        /// <summary>
        /// Server-only. Takes the item over and writes the pouched state. Ownership comes first: IsHeld and
        /// CurrentSlot are owner-write, and the server owns pouched items so the pouch can change hands freely.
        /// </summary>
        public void Server_EnterPouch()
        {
            if (!IsServer || !IsSpawned) return;

            if (!IsOwner) NetworkObject.ChangeOwnership(NetworkManager.ServerClientId);
            WakeForInteraction();

            if (TryGetComponent(out FrozenItemState frozen)) frozen.Owner_Thaw();

            // A pouched item lives in world space; the dump re-attaches it to whatever car it lands in.
            if (TrainSync != null && TrainSync.IsRelativeToTrain.Value) TrainSync.DetachFromTrain();

            IsHeld.Value = true;
            CurrentSlot.Value = HeldSlot.Pouched;
        }

        /// <summary>
        /// Server-only. Shows the item again but keeps it kinematic and collider-less (IsHeld stays true),
        /// so the pouch can fly it out without physics. Finish with <see cref="Server_ReleaseFromPouch"/>.
        /// </summary>
        public void Server_BeginLeavePouch(Vector3 position, Quaternion rotation, TrainCarAnchor anchor)
        {
            if (!IsServer || !IsSpawned || !IsOwner) return;

            transform.SetPositionAndRotation(position, rotation);
            CurrentSlot.Value = HeldSlot.Dropped;

            // Observers smooth the flight in car space, or a moving train leaves it behind.
            if (anchor != null) TrainSync?.AttachToTrain(anchor);
        }

        /// <summary>
        /// Server-only. Hands the item back to physics, like a throw. Depenetration is capped for
        /// <paramref name="settleSeconds"/>: items landing against a wall or each other ease apart instead of being shot away.
        /// </summary>
        public void Server_ReleaseFromPouch(Vector3 linearVelocity, Vector3 angularVelocity, float settleSeconds, float maxDepenetrationSpeed)
        {
            if (!IsServer || !IsSpawned || !IsOwner) return;

            if (CurrentSlot.Value != HeldSlot.Dropped) CurrentSlot.Value = HeldSlot.Dropped;
            Unequip();
            TrainSync?.NotifyReleased();
            IsHeld.Value = false;

            Server_ReleaseAsFreshSpawn(linearVelocity, angularVelocity);
            if (settleSeconds <= 0f) return;

            IgnoreThrowerBriefly(settleSeconds);
            if (_rigidbody != null) LimitDepenetrationAsync(maxDepenetrationSpeed, settleSeconds, destroyCancellationToken).Forget();
        }

        /// <summary>
        /// Server-only. A fresh spawn dropped among other items (the station's coal heap): live physics, no momentum, and
        /// depenetration capped for <paramref name="settleSeconds"/> so lumps that land against each other ease apart
        /// instead of being shot out of the crate.
        /// </summary>
        public void Server_ReleaseAsFreshSpawnSettled(float settleSeconds, float maxDepenetrationSpeed)
        {
            Server_ReleaseAsFreshSpawn(Vector3.zero, Vector3.zero);
            if (settleSeconds > 0f && _rigidbody != null)
                LimitDepenetrationAsync(maxDepenetrationSpeed, settleSeconds, destroyCancellationToken).Forget();
        }

        private async UniTaskVoid LimitDepenetrationAsync(float speed, float seconds, CancellationToken token)
        {
            float authored = _rigidbody.maxDepenetrationVelocity;
            _rigidbody.maxDepenetrationVelocity = speed;
            await UniTask.Delay(TimeSpan.FromSeconds(seconds), cancellationToken: token).SuppressCancellationThrow();
            if (_rigidbody != null) _rigidbody.maxDepenetrationVelocity = authored;
        }

        private float _approxRadius = -1f;

        /// <summary>Bounding radius from the renderers' local bounds; valid while hidden and collider-less.</summary>
        public float ApproxRadius
        {
            get
            {
                if (_approxRadius >= 0f) return _approxRadius;

                _approxRadius = 0.05f;
                foreach (Renderer r in _cachedRenderers ?? GetComponentsInChildren<Renderer>(includeInactive: true))
                {
                    if (r == null || r is ParticleSystemRenderer) continue;
                    Vector3 extents = Vector3.Scale(r.localBounds.extents, r.transform.lossyScale);
                    _approxRadius = Mathf.Max(_approxRadius, extents.x, extents.y, extents.z);
                }
                return _approxRadius;
            }
        }
    }
}
