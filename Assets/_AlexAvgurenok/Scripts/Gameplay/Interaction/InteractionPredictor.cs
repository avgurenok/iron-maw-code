using Avgurenok.API;
using System;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Single source of truth for "what would E do right now?" — both PlayerInteractor
    /// (action) and OutlineCustomPass (presentation) read from here instead of running
    /// their own SphereCasts. Prevents the two from ever disagreeing on the target. 🎯
    ///
    /// ─── Resolution rule ──────────────────────────────────────────────────────────
    /// IInteractable always outranks IDraggable, regardless of distance or Priority.
    /// Within IInteractable: highest Priority wins, ties broken by angle to the crosshair
    /// (current target keeps a small sticky bonus). Same for IDraggable (only when no valid
    /// IInteractable exists).
    ///
    /// ─── Blocked state ────────────────────────────────────────────────────────────
    /// A target implementing IBlockableInteractable can be "aimable but refused" — it
    /// stays the resolved target (and keeps its outline) but the outline greys out.
    /// Polled every frame for the CURRENT target only, so a player watching the same
    /// crate while their hands fill up sees the highlight go grey without looking away.
    ///
    /// ─── Crouch override for buried items ─────────────────────────────────────────
    /// A pickable item (HeldItemBase, Priority 0) never outranks a ladder/door sitting
    /// on top of it — that's the documented tier order. But an item wedged right next
    /// to one of those becomes permanently unreachable under that rule. If the player
    /// is crouching AND a HeldItemBase hit is within _crouchOverrideDistance, it wins
    /// regardless of what else was hit — crouching next to something is a deliberate
    /// "I want what's on the floor" signal, not an attempt to open the door beside it.
    /// </summary>
    [DefaultExecutionOrder(-60)]
    public class InteractionPredictor : NetworkBehaviour, IInteractionPredictor
    {
        [Header("Cast Settings")]
        [SerializeField, RequiredValue] private Transform _cameraRoot;
        [SerializeField] private float _castRadius = 0.35f;
        [SerializeField] private float _castDistance = 2.5f;
        [SerializeField] private LayerMask _interactLayers = ~0;

        [Header("Crouch Override")]
        [Tooltip("While crouching, a HeldItemBase within this distance wins over any higher-priority IInteractable it's buried under.")]
        [SerializeField] private float _crouchOverrideDistance = 1.0f;

        [Tooltip("An item this close wins over a higher-priority IInteractable at least _nearItemMargin farther away.")]
        [SerializeField] private float _nearItemDistance = 0.6f;
        [SerializeField] private float _nearItemMargin = 0.4f;

        [Header("Aim Ranking")]
        [Tooltip("The current target stays picked until a rival sits this many degrees closer to the crosshair (no flicker between two items).")]
        [SerializeField, Min(0f)] private float _stickyDegrees = 3f;

        public PredictedInteraction Current { get; private set; }
        public bool IsTargetBlocked { get; private set; }

        public event Action<PredictedInteraction> OnTargetChanged;
        public event Action<bool> OnTargetBlockedChanged;

        /// <summary>Camera transform used as SphereCast origin/direction — shared by DraggableController.</summary>
        public Transform CameraRoot => _cameraRoot;
        public float CastRadius => _castRadius;
        public float CastDistance => _castDistance;
        public int InteractLayers => _interactLayers;

        [Tooltip("Line-of-sight probe stops this far short of the hit so a target flush against a surface isn't blocked by it.")]
        [SerializeField, Min(0f)] private float _wallProbeMargin = 0.08f;

        private readonly RaycastHit[] _sharedHits = new RaycastHit[16];
        private readonly RaycastHit[] _wallHits = new RaycastHit[8];

        private readonly Lazy<IRuntimeRegistry> _registry =
            new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        private PlayerComponentsContainer _playerCache;
        private PlayerComponentsContainer _player => _playerCache != null ? _playerCache : (_playerCache = PlayerComponentsContainer.Of(this));
        private PlayerController _playerController;

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            if (!IsOwner || !IsLocalPlayer) return;

            _playerController = _player.PlayerController;
            _registry.Value.Register((IInteractionPredictor)this);
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            if (!IsOwner || !IsLocalPlayer) return;

            _registry.Value.Unregister((IInteractionPredictor)this);
        }

        private void Update()
        {
            if (!IsOwner || !IsLocalPlayer) return;

            var resolved = ResolveCurrentTarget();

            if (!resolved.IsSameTarget(Current))
            {
                Current = resolved;
                // Snapped, not evented — subscribers read IsTargetBlocked inside their
                // OnTargetChanged handler, so a change event here would be a duplicate. 🔇
                IsTargetBlocked = Current.IsBlocked;
                OnTargetChanged?.Invoke(Current);
                return;
            }

            PollBlockedState();
        }

        private void PollBlockedState()
        {
            bool blocked = Current.IsBlocked;
            if (blocked == IsTargetBlocked) return;

            IsTargetBlocked = blocked;
            OnTargetBlockedChanged?.Invoke(blocked);
        }

        /// <summary>
        /// SphereCast and return the nearest component of type T, ignoring priority
        /// resolution entirely. Kept for callers that need a concrete type rather
        /// than the resolved IInteractable/IDraggable winner (e.g. specialized tooling).
        /// Part of IInteractionPredictor's contract — resolve via IRuntimeRegistry,
        /// no need to reach for the concrete class.
        /// </summary>
        public T FindNearest<T>() where T : Component
        {
            if (_cameraRoot == null) return null;

            int count = Physics.SphereCastNonAlloc(
                _cameraRoot.position, _castRadius, _cameraRoot.forward,
                _sharedHits, _castDistance, _interactLayers,
                QueryTriggerInteraction.Collide);

            T nearest = null;
            float nearestDist = float.MaxValue;

            for (int i = 0; i < count; i++)
            {
                RaycastHit hit = _sharedHits[i];
                if (hit.collider.transform.IsChildOf(_player.Root)) continue;

                // Player modules live on child objects while the collider is the root
                // CharacterController, so fall back to the owning player's hierarchy.
                T candidate = hit.collider.GetComponentInParent<T>();
                if (candidate == null && PlayerComponentsContainer.Of(hit.collider) is { } otherPlayer)
                    candidate = otherPlayer.GetComponentInChildren<T>();
                if (candidate == null) continue;

                float dist = hit.distance == 0f ? 0.001f : hit.distance;
                if (dist < nearestDist)
                {
                    nearestDist = dist;
                    nearest = candidate;
                }
            }

            return nearest;
        }

        /// <summary>
        /// True when solid scenery (a collider with no interactable/draggable of its own) sits between the eye and
        /// the hit, so the sphere cast's reach through a wall can't trigger furnaces, ladders or pickups behind it.
        /// </summary>
        private bool IsBehindWall(in RaycastHit hit)
        {
            Vector3 eye = _cameraRoot.position;
            Vector3 target = hit.distance > 0f ? hit.point : SafeClosestPoint(hit.collider, eye);
            Vector3 toTarget = target - eye;
            float length = toTarget.magnitude - _wallProbeMargin;
            if (length <= 0f) return false;

            int count = Physics.RaycastNonAlloc(eye, toTarget / (length + _wallProbeMargin), _wallHits,
                length, _interactLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                Collider blocker = _wallHits[i].collider;
                if (blocker.transform.IsChildOf(_player.Root)) continue;
                if (blocker.GetComponentInParent<IInteractable>() != null || blocker.GetComponentInParent<IDraggable>() != null) continue;
                return true;
            }
            return false;
        }

        /// <summary>
        /// Collider.ClosestPoint warns on non-convex MeshColliders, terrain and wheels (once per call, every frame),
        /// so those fall back to the bounds.
        /// </summary>
        private static Vector3 SafeClosestPoint(Collider col, Vector3 point)
        {
            bool supported = col is BoxCollider or SphereCollider or CapsuleCollider
                             || (col is MeshCollider mesh && mesh.convex);
            return supported ? col.ClosestPoint(point) : col.bounds.ClosestPoint(point);
        }

        private PredictedInteraction ResolveCurrentTarget()
        {
            if (_cameraRoot == null) return PredictedInteraction.Empty;

            // Operating a device: the view sits on the device and E only lets go, so nothing is targetable.
            StationOperatorController station = _player.StationOperator;
            if (station != null && station.IsOperating) return PredictedInteraction.Empty;
            // Reeled in by a harpoon: the body is not ours, so no ladders, doors or pickups on the way.
            PlayerHarpoonTether tether = _player.HarpoonTether;
            if (tether != null && tether.IsDragged) return PredictedInteraction.Empty;
            // Watching another contributor: the camera is behind their eyes, not ours.
            if (_player.Ghost != null && _player.Ghost.IsSpectating) return PredictedInteraction.Empty;

            int hitCount = Physics.SphereCastNonAlloc(
                _cameraRoot.position, _castRadius, _cameraRoot.forward,
                _sharedHits, _castDistance, _interactLayers,
                QueryTriggerInteraction.Collide);

            // A ghost reaches only what IGhostInteractable allows (items, the horn, the printer); nothing is draggable.
            bool ghost = _player.Ghost != null && _player.Ghost.IsGhost;

            // Within a tier the winner is the one closest to the crosshair (angle to its collider center), not the
            // nearest: aiming at a far coal must beat a nearer coal at the edge of the cast. The current target gets
            // a _stickyDegrees bonus so two near-equal candidates don't swap every frame.
            Vector3 eye = _cameraRoot.position;
            Vector3 forward = _cameraRoot.forward;
            IInteractable prevInteractable = Current.Interactable;
            IDraggable prevDraggable = Current.Draggable;

            IInteractable bestInteractable = null;
            int bestPriority = int.MinValue;
            float bestInteractableDist = float.MaxValue;
            float bestInteractableScore = float.MaxValue;

            IDraggable bestDraggable = null;
            float bestDraggableScore = float.MaxValue;

            // 🦆 Tracked separately from the priority race — a buried item can lose the
            // IInteractable comparison to a ladder/door yet still be the crouch-override winner.
            HeldItemBase nearestItem = null;
            float nearestItemDist = float.MaxValue;

            for (int i = 0; i < hitCount; i++)
            {
                RaycastHit hit = _sharedHits[i];
                if (hit.collider.transform.IsChildOf(_player.Root)) continue;
                float dist = hit.distance == 0f ? 0.001f : hit.distance;
                if (IsBehindWall(hit)) continue;
                Vector3 toCenter = hit.collider.bounds.center - eye;
                float aim = toCenter.sqrMagnitude > 1e-6f ? Vector3.Angle(forward, toCenter) : 0f;

                IInteractable interactableCandidate = hit.collider.GetComponentInParent<IInteractable>();
                if (ghost && interactableCandidate is not IGhostInteractable) interactableCandidate = null;
                if (interactableCandidate != null && interactableCandidate.CanInteract)
                {
                    if (interactableCandidate is HeldItemBase item && dist < nearestItemDist)
                    {
                        nearestItem = item;
                        nearestItemDist = dist;
                    }

                    float score = ReferenceEquals(interactableCandidate, prevInteractable) ? aim - _stickyDegrees : aim;
                    bool better = interactableCandidate.Priority > bestPriority
                               || (interactableCandidate.Priority == bestPriority && score < bestInteractableScore);
                    if (better)
                    {
                        bestInteractable = interactableCandidate;
                        bestPriority = interactableCandidate.Priority;
                        bestInteractableDist = dist;
                        bestInteractableScore = score;
                    }
                    continue;
                }

                IDraggable draggableCandidate = ghost ? null : hit.collider.GetComponentInParent<IDraggable>();
                if (draggableCandidate != null && draggableCandidate.CanDrag)
                {
                    float score = ReferenceEquals(draggableCandidate, prevDraggable) ? aim - _stickyDegrees : aim;
                    if (score < bestDraggableScore)
                    {
                        bestDraggable = draggableCandidate;
                        bestDraggableScore = score;
                    }
                }
            }

            // 🧎 Crouch override: deliberately kneeling right next to a buried item beats
            // whatever higher-priority IInteractable happens to be on top of it.
            // Both overrides only rescue an item outranked by a higher tier; among equals the aim ranking already decided.
            bool itemBuried = nearestItem != null && bestInteractable != null
                              && ((IInteractable)nearestItem).Priority < bestPriority;
            if (_playerController != null && _playerController.IsCrouching
                && itemBuried && nearestItemDist <= _crouchOverrideDistance)
            {
                return new PredictedInteraction((IInteractable)nearestItem);
            }

            // An item right at the crosshair beats a higher-priority interactable well behind it (a sheet stuck on the
            // wall in front of the furnace mouth).
            if (itemBuried && nearestItemDist <= _nearItemDistance && bestInteractableDist - nearestItemDist >= _nearItemMargin)
                return new PredictedInteraction((IInteractable)nearestItem);

            // 🏆 IInteractable always outranks IDraggable — a door beats a lever underneath it.
            if (bestInteractable != null) return new PredictedInteraction(bestInteractable);
            if (bestDraggable != null) return new PredictedInteraction(bestDraggable);
            return PredictedInteraction.Empty;
        }
    }
}