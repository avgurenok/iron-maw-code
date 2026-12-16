using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Any free world item (Small, Big, carcass) on the harpoon rope. Its owner (who simulates the item: the server
    /// for untouched scene items, else the last holder) drives it: off the train frame, kinematic along the reel,
    /// then put down beside the launcher with no momentum, lifted so its colliders start clear of the floor.
    /// Everyone else sees the owner's NetworkTransform and draws the harpoon on the root, so rope and body agree.
    /// Dormant items count too: they have no colliders far from players, so the harpoon finds them through
    /// WorldItemActivationDirector and HarpoonAimBounds instead of physics.
    /// </summary>
    public abstract partial class HeldItemBase : IHarpoonTarget
    {
        private const float PutDownClearance = 0.03f;
        private const float DefaultLyingRadius = 0.8f;
        // After landing at the reeler's feet the body ignores players for a while: depenetration from a capsule flung it away.
        private const float LandedPlayerGhostSeconds = 2f;

        private readonly List<(Collider item, Collider player)> _landedIgnoredPairs = new();
        private Coroutine _landedGhostRoutine;

        private bool _harpooned;
        private float _rootAboveBottom;
        private float _lyingRadius = DefaultLyingRadius;

        /// <summary>Lands standing and pinned where it is put (a frozen statue would topple).</summary>
        protected virtual bool HarpoonLandsPinned => false;

        Transform IHarpoonTarget.HarpoonBody => transform;

        bool IHarpoonTarget.CanBeDragged => IsSpawned && !IsHeld.Value && !_pouchedLocally && !_swallowedLocally;

        bool IHarpoonTarget.IsHarpoonDriver => IsSpawned && IsOwner;

        // Pinned bodies land standing; the rest lie as they fall, over their horizontal reach.
        float IHarpoonTarget.HarpoonLyingRadius => HarpoonLandsPinned ? 0f : _lyingRadius;

        /// <summary>
        /// World bounds to aim at even while the colliders are off (dormant, far from every player): renderers,
        /// else a small box at the root.
        /// </summary>
        public Bounds HarpoonAimBounds
        {
            get
            {
                Renderer[] renderers = _cachedRenderers ??= GetComponentsInChildren<Renderer>(includeInactive: true);
                bool any = false;
                Bounds bounds = new(transform.position, Vector3.one * 0.3f);
                foreach (Renderer r in renderers)
                {
                    if (r == null || r is ParticleSystemRenderer || r is TrailRenderer || r is LineRenderer) continue;
                    if (any) bounds.Encapsulate(r.bounds);
                    else bounds = r.bounds;
                    any = true;
                }
                return bounds;
            }
        }

        void IHarpoonTarget.Harpoon_BeginDrag()
        {
            if (_harpooned || !IsSpawned || !IsOwner) return;
            _harpooned = true;

            // Wake first: a dormant item has its colliders off, and MeasureBody reads them.
            WakeForInteraction();
            MeasureBody(out _rootAboveBottom, out _lyingRadius);
            SetHarpoonPlayerGhost(true); // again: waking may have enabled colliders that were off
            if (TrainSync != null && TrainSync.IsRelativeToTrain.Value) TrainSync.DetachFromTrain();
            if (_rigidbody == null) _rigidbody = GetComponent<Rigidbody>();
            if (_rigidbody != null)
            {
                if (!_rigidbody.isKinematic)
                {
                    _rigidbody.linearVelocity = Vector3.zero;
                    _rigidbody.angularVelocity = Vector3.zero;
                }
                _rigidbody.isKinematic = true;
            }
        }

        void IHarpoonTarget.Harpoon_DragTo(Vector3 rootPosition)
        {
            if (!_harpooned) ((IHarpoonTarget)this).Harpoon_BeginDrag();
            if (!_harpooned) return;
            transform.position = rootPosition;
            if (_rigidbody != null) _rigidbody.position = rootPosition;
        }

        /// <summary><paramref name="rootPosition"/> is a floor spot: the body is set on it, not into it.</summary>
        void IHarpoonTarget.Harpoon_EndDrag(Vector3 rootPosition)
        {
            if (!_harpooned) return;
            _harpooned = false;
            IgnorePlayersAfterLanding();
            Owner_PutDown(rootPosition + Vector3.up * (_rootAboveBottom + PutDownClearance), holdStill: HarpoonLandsPinned);
        }

        /// <summary>
        /// Every machine, while the rope reels this body in: it passes through players (their CharacterControllers
        /// would be shoved off the train by a heavy branch swung through them). On release the ghost lingers for the
        /// landing, then ends by itself.
        /// </summary>
        public void SetHarpoonPlayerGhost(bool on)
        {
            if (on)
            {
                RestoreLandedPlayerCollisions();
                IgnorePlayerCollisions();
            }
            else StartLandedGhostTimer();
        }

        private void IgnorePlayersAfterLanding()
        {
            RestoreLandedPlayerCollisions();
            IgnorePlayerCollisions();
            StartLandedGhostTimer();
        }

        private void IgnorePlayerCollisions()
        {
            Collider[] own = GetComponentsInChildren<Collider>(includeInactive: true);
            foreach (PlayerController player in FindObjectsByType<PlayerController>())
            {
                foreach (Collider pc in player.GetComponentsInChildren<Collider>(includeInactive: true))
                {
                    if (pc.isTrigger) continue;
                    foreach (Collider ic in own)
                    {
                        if (ic.isTrigger || Physics.GetIgnoreCollision(ic, pc)) continue;
                        Physics.IgnoreCollision(ic, pc, true);
                        _landedIgnoredPairs.Add((ic, pc));
                    }
                }
            }
        }

        private void StartLandedGhostTimer()
        {
            if (_landedIgnoredPairs.Count == 0) return;
            if (_landedGhostRoutine != null) StopCoroutine(_landedGhostRoutine);
            if (isActiveAndEnabled) _landedGhostRoutine = StartCoroutine(RestoreLandedPlayerCollisionsLater());
            else RestoreLandedPlayerCollisions();
        }

        private IEnumerator RestoreLandedPlayerCollisionsLater()
        {
            yield return new WaitForSeconds(LandedPlayerGhostSeconds);
            _landedGhostRoutine = null;
            RestoreLandedPlayerCollisions();
        }

        private void RestoreLandedPlayerCollisions()
        {
            if (_landedGhostRoutine != null)
            {
                StopCoroutine(_landedGhostRoutine);
                _landedGhostRoutine = null;
            }
            foreach ((Collider item, Collider player) in _landedIgnoredPairs)
                if (item != null && player != null) Physics.IgnoreCollision(item, player, false);
            _landedIgnoredPairs.Clear();
        }

        void IHarpoonTarget.Harpoon_AbortDrag()
        {
            if (!_harpooned) return;
            _harpooned = false;
            // Lost to a pickup, a despawn or an ownership change: only the owner of free physics restores it.
            if (IsSpawned && IsOwner && !IsHeld.Value) Owner_PutDown(transform.position);
        }

        /// <summary>
        /// From the enabled colliders right now (renderers if none): how far the root sits above their lowest point,
        /// and how far they reach horizontally from the root (the floor a lying body needs).
        /// </summary>
        private void MeasureBody(out float rootAboveBottom, out float lyingRadius)
        {
            rootAboveBottom = 0.25f;
            lyingRadius = DefaultLyingRadius;
            bool any = false;
            Bounds bounds = default;
            foreach (Collider c in GetComponentsInChildren<Collider>())
            {
                if (!c.enabled || c.isTrigger) continue;
                if (any) bounds.Encapsulate(c.bounds);
                else bounds = c.bounds;
                any = true;
            }
            if (!any) bounds = HarpoonAimBounds;

            Vector3 root = transform.position;
            rootAboveBottom = Mathf.Clamp(root.y - bounds.min.y, 0f, 1.5f);
            float reachX = Mathf.Max(bounds.max.x - root.x, root.x - bounds.min.x);
            float reachZ = Mathf.Max(bounds.max.z - root.z, root.z - bounds.min.z);
            lyingRadius = Mathf.Clamp(Mathf.Max(reachX, reachZ), 0.15f, 1.1f);
        }
    }
}
