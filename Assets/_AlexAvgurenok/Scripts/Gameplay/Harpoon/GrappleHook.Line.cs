using Unity.Scripting.LifecycleManagement;
using Avgurenok.API;
using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// The hook's line, on the same deterministic model as the harpoon launcher (HarpoonShotState evaluated against
    /// GameClock.ServerNow on every machine, nothing streamed), but simpler: the item's owner (the thrower) writes the
    /// state itself (owner-write variable, no prediction round trip) and judges hits, tears and the end of a reel.
    /// Home is the item (hand or belt); reel offsets are stored relative to the thrower's position, so a reel rides
    /// the train with the thrower. A hooked body is moved by its own driver along the reel, as with the launcher.
    /// Differences: never lethal, living creatures and the owl's carcass shed the hook, and a ground or car hold
    /// tears once the line is Tear Slack longer than at the hit (items and crewmates never tear).
    /// </summary>
    public partial class GrappleHook
    {
        [Header("Grapple hook: line")]
        [Tooltip("The flying part (the whole hook model, child of the visual root).")]
        [SerializeField, RequiredValue] private Transform _projectile;
        [Tooltip("Rope end on the hook (its eye ring).")]
        [SerializeField, RequiredValue] private Transform _projectileRopeEnd;
        [Tooltip("Rope end at the item root: the hand (or the belt) the line runs from.")]
        [SerializeField, RequiredValue] private Transform _holderRopeEnd;
        [SerializeField, RequiredValue] private HarpoonRope _rope;
        [Tooltip("Share of normal gravity: heavier than the harpoon, a short throw.")]
        [SerializeField, Range(0f, 2f)] private float _gravityScale = 0.8f;
        [Tooltip("Hook pivot (grip) to its front, meters.")]
        [SerializeField, Min(0.05f)] private float _tipLength = 0.4f;
        [SerializeField, Min(0f)] private float _embedDepth = 0.06f;
        [SerializeField, Min(0.01f)] private float _hitRadius = 0.05f;
        [SerializeField] private LayerMask _hitLayers;

        [Header("Grapple hook: hit assist")]
        [SerializeField] private LayerMask _assistLayers;
        [SerializeField, Min(0f)] private float _assistRadiusNear = 0.3f;
        [SerializeField, Min(0f)] private float _assistRadiusPerMeter = 0.01f;
        [SerializeField, Min(0f)] private float _assistRadiusMax = 0.6f;

        [Header("Grapple hook: reel")]
        [Tooltip("A throw that hits nothing for this long comes back by itself, seconds.")]
        [SerializeField, Min(0.5f)] private float _maxFlightSeconds = 3f;
        [Tooltip("A stuck hook tears out once the line is this much longer than at the hit, meters (ground or car; items and crewmates never tear).")]
        [SerializeField, Min(1f)] private float _tearSlack = 20f;
        [SerializeField, Min(1f)] private float _reelSpeed = 12f;
        [SerializeField, Min(0.2f)] private float _maxReelSeconds = 2.5f;
        [Tooltip("Other machines blend a late-learned change from the drawn pose over this time constant, seconds.")]
        [SerializeField, Min(0.01f)] private float _catchUpTime = 0.1f;
        [SerializeField] private LayerMask _bodyBlockingLayers;
        [SerializeField] private LayerMask _bodyFloorLayers;

        private readonly NetworkVariable<HarpoonShotState> _shot = new(
            HarpoonShotState.Loaded(0, 0), NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

        private bool _restCaptured;
        private Vector3 _restLocalPosition;
        private Quaternion _restLocalRotation;
        private Pose _restInRoot;

        private bool _drawnOut;
        private Vector3 _lastDrawnPosition;
        private Quaternion _lastDrawnRotation = Quaternion.identity;
        private ushort _drawnSeq;
        private bool _blendPending;
        private Vector3 _blendPosition;
        private Quaternion _blendRotation = Quaternion.identity;

        private Vector3 _prevTip;
        private bool _hasPrevTip;
        private ushort _sweptSeq;
        private ushort _stuckSeq;
        private float _stuckLength;

        private PlayerComponentsContainer _holder;
        private ulong _holderFor = ulong.MaxValue;
        private Vector3 _prevHolderPosition;
        private Vector3 _holderVelocity;
        private bool _hasPrevHolder;

        private System.IDisposable _shiftSubscription;

        // World-space frame-to-frame caches follow a rebase (no blend/sweep/velocity spike across it).
        private void OnWorldShifted(Vector3 delta)
        {
            _lastDrawnPosition += delta; // _blendPosition is an offset: unchanged
            _prevTip += delta;
            _prevHolderPosition += delta;
        }

        private IHarpoonTarget _draggedTarget;
        private HeldItemBase _ghostedItem; // reeled item that passes through players (every machine)
        private ushort _dragSeq;
        private bool _dragFinished;
        private Vector3 _dragOffset;

        private readonly RaycastHit[] _hits = new RaycastHit[16];
        private readonly List<IProximityActivated> _dormantCandidates = new();
        private WorldItemActivationDirector _itemDirector;

        private double Now => GameClock.ServerNow(NetworkManager);
        private Vector3 Gravity => Physics.gravity * _gravityScale;
        private HarpoonShotState State => _shot.Value;

        /// <summary>The hook is on the item (not thrown, or a reel that has arrived).</summary>
        private bool IsLineHome => State.Phase == HarpoonPhase.Loaded || (State.Phase == HarpoonPhase.Reeling && ReelProgress(State, Now) >= 1f);

        // ─── Lifecycle ───────────────────────────────────────────────────────

        private void SpawnLine()
        {
            if (!_restCaptured)
            {
                _restLocalPosition = _projectile.localPosition;
                _restLocalRotation = _projectile.localRotation;
                _restInRoot = new Pose(transform.InverseTransformPoint(_projectile.position),
                    Quaternion.Inverse(transform.rotation) * _projectile.rotation);
                _restCaptured = true;
            }
            if (_hitLayers.value == 0)
                _hitLayers = LayerMask.GetMask("Default", "TransparentFX", "Water", "Train", "Railroad", "POI", "DefaultPlayer", "Creature", "WorldItem");
            if (_assistLayers.value == 0)
                _assistLayers = LayerMask.GetMask("DefaultPlayer", "WorldItem");
            if (_bodyBlockingLayers.value == 0)
                _bodyBlockingLayers = LayerMask.GetMask("Default", "TransparentFX", "Water", "Train", "Railroad", "POI", "DefaultPlayer", "WorldItem");
            if (_bodyFloorLayers.value == 0)
                _bodyFloorLayers = LayerMask.GetMask("Default", "TransparentFX", "Train", "Railroad", "POI");
            _drawnSeq = State.Seq;
        }

        private void DespawnLine()
        {
            if (_draggedTarget != null && !(_draggedTarget is UnityEngine.Object o && o == null) && _draggedTarget.IsHarpoonDriver)
                _draggedTarget.Harpoon_AbortDrag();
            _draggedTarget = null;
            SetGhostedItem(null);
            ResetDrawn();
        }

        private void TickLine()
        {
            double now = Now;
            if (IsOwner)
            {
                SampleHolderVelocity();
                Owner_TickLine(now);
            }
            DriveDraggedBody(now);
        }

        // ─── Holder ──────────────────────────────────────────────────────────

        /// <summary>The player holding the item (hand or pocket), looked up by owner: remote items aren't parented.</summary>
        private PlayerComponentsContainer Holder
        {
            get
            {
                if (!IsHeld.Value) return null;
                if (_holderFor == OwnerClientId && _holder != null) return _holder;
                _holderFor = OwnerClientId;
                _holder = null;
                foreach (PlayerComponentsContainer player in _registry.Value.GetAll<PlayerComponentsContainer>())
                    if (player != null && player.IsSpawned && player.OwnerClientId == OwnerClientId) _holder = player;
                return _holder;
            }
        }

        /// <summary>Reel offsets are relative to this point: the holder's position, else the item's.</summary>
        private Vector3 ReelBase
        {
            get
            {
                PlayerComponentsContainer holder = Holder;
                return holder != null ? holder.Root.position : transform.position;
            }
        }

        private void SampleHolderVelocity()
        {
            PlayerComponentsContainer holder = Holder;
            if (holder == null)
            {
                _hasPrevHolder = false;
                _holderVelocity = Vector3.zero;
                return;
            }
            Vector3 position = holder.Root.position;
            float dt = Time.deltaTime;
            if (_hasPrevHolder && dt > 1e-5f)
            {
                Vector3 raw = (position - _prevHolderPosition) / dt;
                if (raw.sqrMagnitude < 150f * 150f) // a teleport is not a velocity
                    _holderVelocity = Vector3.Lerp(_holderVelocity, raw, 1f - Mathf.Exp(-dt / 0.12f));
            }
            _prevHolderPosition = position;
            _hasPrevHolder = true;
        }

        // ─── Owner: throw, reel, let go ──────────────────────────────────────

        private void Write(HarpoonShotState state) => _shot.Value = state;

        private HarpoonShotState Next(HarpoonPhase phase)
        {
            HarpoonShotState s = State;
            s.Seq++;
            s.Phase = phase;
            s.Shooter = NetworkManager.LocalClientId;
            return s;
        }

        private void Owner_Throw(float speed)
        {
            PlayerComponentsContainer holder = Holder;
            if (holder == null || holder.HeldItems == null) return;
            Transform eye = holder.HeldItems.CameraTransform;

            HarpoonShotState s = HarpoonShotState.Loaded((ushort)(State.Seq + 1), NetworkManager.LocalClientId);
            s.Phase = HarpoonPhase.Flying;
            s.FireTime = Now;
            s.FireOrigin = WorldOrigin.ToShared(_projectile.position);
            s.FireVelocity = eye.forward * speed + _holderVelocity;
            _hasPrevTip = false;
            Write(s);
        }

        private void Owner_ReelIn(string reason)
        {
            HarpoonShotState current = State;
            if (current.Phase is not (HarpoonPhase.Flying or HarpoonPhase.Stuck)) return;
            if (!TryComputePose(current, Now, out Pose pose)) pose = new Pose(_lastDrawnPosition, _lastDrawnRotation);
            IHarpoonTarget target = current.Phase == HarpoonPhase.Stuck ? ResolveTarget(current) : null;
            Owner_StartReel(pose.position, drags: target != null && IsHookable(target) && target.CanBeDragged, reason);
        }

        private void Owner_StartReel(Vector3 from, bool drags, string reason)
        {
            HarpoonShotState s = Next(HarpoonPhase.Reeling);
            s.ReelTime = Now;
            s.ReelFrom = from - ReelBase;
            s.Drags = drags;
            Write(s);
            if (DevBuild.IsEnabled) Debug.Log($"[{nameof(GrappleHook)}] Reel in ({reason}), drags {drags}.", this);
        }

        /// <summary>Owner: the line is dropped (item dropped, consumed): back on the item at once.</summary>
        private void Owner_LetGo(string reason)
        {
            if (!IsSpawned || State.Phase == HarpoonPhase.Loaded) return;
            Write(HarpoonShotState.Loaded((ushort)(State.Seq + 1), NetworkManager.LocalClientId));
            if (DevBuild.IsEnabled) Debug.Log($"[{nameof(GrappleHook)}] Line let go ({reason}).", this);
        }

        private void Owner_TickLine(double now)
        {
            HarpoonShotState s = State;
            if (s.Phase == HarpoonPhase.Loaded) return;
            if (!IsHeld.Value)
            {
                Owner_LetGo("no longer held");
                return;
            }

            switch (s.Phase)
            {
                case HarpoonPhase.Flying:
                    SweepFlight(s, now);
                    break;

                case HarpoonPhase.Stuck:
                    if (!TryGetStuckPose(s, out Pose stuck))
                    {
                        // What it was stuck in is gone (butchered, despawned, taken out of the world).
                        Owner_StartReel(_drawnOut ? _lastDrawnPosition : _projectile.position, drags: false, "held object is gone");
                        return;
                    }
                    if (Owner_HandleDeadCrewmate(ref s, now, stuck.position)) return;
                    float length = Vector3.Distance(stuck.position, ReelBase);
                    if (_stuckSeq != s.Seq)
                    {
                        _stuckSeq = s.Seq;
                        _stuckLength = length;
                    }
                    // Items and crewmates never tear (launcher parity): reel them in from any distance.
                    if (s.Hold != HarpoonHold.Object && length > _stuckLength + _tearSlack)
                        Owner_StartReel(stuck.position, drags: false, "line overstretched");
                    break;

                case HarpoonPhase.Reeling:
                    if (s.Drags && TryComputePose(s, now, out Pose reeled) && Owner_HandleDeadCrewmate(ref s, now, reeled.position)) return;
                    if (ReelProgress(s, now) >= 1f)
                        Write(HarpoonShotState.Loaded((ushort)(s.Seq + 1), s.Shooter));
                    break;
            }
        }

        // ─── Hooked crewmate died (owner) ────────────────────────────────────

        /// <summary>The corpse spawns a moment after death (and replicates later still); give up after this.</summary>
        private const float CorpseWaitSeconds = 2f;
        private const float CorpseMatchRadius = 10f;
        private ushort _corpseWaitSeq;
        private double _corpseWaitSince;

        /// <summary>
        /// Owner: the hooked crewmate died. As with the launcher, the hook moves into this death's corpse (spawned at
        /// the player's root with its yaw, so the same local pose fits) and stays stuck, or keeps reeling it in. No
        /// corpse within the wait: reel back empty. True when the state was rewritten or we are still waiting.
        /// </summary>
        private bool Owner_HandleDeadCrewmate(ref HarpoonShotState s, double now, Vector3 hookPosition)
        {
            if (s.Hold != HarpoonHold.Object || ResolveTarget(s) is not PlayerHarpoonTether tether || tether.CanBeDragged) return false;
            PlayerComponentsContainer player = PlayerComponentsContainer.Of(tether);
            PlayerCorpse corpse = player != null ? FindDeathCorpse(player) : null;
            if (corpse != null)
            {
                s.Seq++; // a new hold on the corpse, not a continuation of the player's
                s.TargetId = corpse.NetworkObjectId;
                Write(s);
                if (DevBuild.IsEnabled) Debug.Log($"[{nameof(GrappleHook)}] Hooked crewmate died: line moved onto the corpse.", this);
                return true;
            }
            if (_corpseWaitSeq != s.Seq)
            {
                _corpseWaitSeq = s.Seq;
                _corpseWaitSince = now;
            }
            if (now - _corpseWaitSince >= CorpseWaitSeconds)
                Owner_StartReel(hookPosition, drags: false, "hooked crewmate died, no corpse");
            return true;
        }

        /// <summary>This death's corpse: the dead client's, near the body (an older one lies somewhere else).</summary>
        private static PlayerCorpse FindDeathCorpse(PlayerComponentsContainer player)
        {
            Vector3 at = player.Root.position;
            PlayerCorpse best = null;
            float bestSqr = CorpseMatchRadius * CorpseMatchRadius;
            foreach (PlayerCorpse corpse in FindObjectsByType<PlayerCorpse>())
            {
                if (!corpse.IsSpawned || corpse.DeadClientId != player.OwnerClientId) continue;
                float sqr = (corpse.transform.position - at).sqrMagnitude;
                if (sqr > bestSqr) continue;
                bestSqr = sqr;
                best = corpse;
            }
            return best;
        }

        // ─── Flight sweep (owner) ────────────────────────────────────────────

        private void SweepFlight(in HarpoonShotState s, double now)
        {
            float t = (float)Math.Max(0d, now - s.FireTime);
            Vector3 velocity = s.FireVelocity + Gravity * t;
            Vector3 position = FlightPosition(s, t);
            Vector3 tip = position + velocity.normalized * _tipLength;

            if (!_hasPrevTip || _sweptSeq != s.Seq)
            {
                _prevTip = WorldOrigin.FromShared(s.FireOrigin) + s.FireVelocity.normalized * _tipLength;
                _hasPrevTip = true;
                _sweptSeq = s.Seq;
            }

            Physics.SyncTransforms(); // the train moves its colliders in Update
            Vector3 delta = tip - _prevTip;
            float distance = delta.magnitude;
            if (distance > 1e-4f)
            {
                Vector3 direction = delta / distance;
                bool exact = TryFindHit(_prevTip, direction, distance, out RaycastHit hit);
                float flown = Vector3.Distance(WorldOrigin.FromShared(s.FireOrigin), tip);
                if (TryFindAssistHit(_prevTip, direction, distance, flown, out Component body, out float bodyDistance,
                        out Vector3 bodyPoint, out Vector3 bodyDirection)
                    && (!exact || bodyDistance <= hit.distance))
                {
                    ReportHit(body, bodyPoint, bodyDirection);
                    return;
                }
                if (exact)
                {
                    ReportHit(hit.collider, hit.point, direction);
                    return;
                }
            }
            _prevTip = tip;

            if (t > _maxFlightSeconds || position.y < ReelBase.y - 100f) Owner_ReelIn("flight timed out");
        }

        private bool IsIgnored(Transform t)
        {
            if (t.IsChildOf(transform)) return true;
            PlayerComponentsContainer holder = Holder;
            return holder != null && t.IsChildOf(holder.Root);
        }

        private bool TryFindHit(Vector3 from, Vector3 direction, float distance, out RaycastHit nearest)
        {
            nearest = default;
            bool found = false;
            int count = Physics.SphereCastNonAlloc(from, _hitRadius, direction, _hits, distance, _hitLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                RaycastHit hit = _hits[i];
                if (IsIgnored(hit.collider.transform)) continue;
                if (found && hit.distance >= nearest.distance) continue;
                if (hit.distance <= 0f) hit.point = hit.collider.ClosestPoint(from);
                nearest = hit;
                found = true;
            }
            return found;
        }

        /// <summary>Forgiving catch for loose items and crewmates, as the launcher's (re-aimed at the body center).</summary>
        private bool TryFindAssistHit(Vector3 from, Vector3 direction, float distance, float flown,
            out Component body, out float bodyDistance, out Vector3 point, out Vector3 snappedDirection)
        {
            body = null;
            bodyDistance = float.MaxValue;
            point = default;
            snappedDirection = direction;
            float radius = Mathf.Min(_assistRadiusMax, _assistRadiusNear + flown * _assistRadiusPerMeter);
            if (radius <= _hitRadius) return false;

            Collider bodyCollider = null;
            Bounds bodyBounds = default;
            int count = Physics.SphereCastNonAlloc(from, radius, direction, _hits, distance, _assistLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                Collider c = _hits[i].collider;
                if (IsIgnored(c.transform) || _hits[i].distance >= bodyDistance) continue;
                IHarpoonTarget target = HarpoonTargets.Resolve(c);
                if (target == null || !IsHookable(target) || !target.CanBeDragged) continue;
                bodyCollider = c;
                body = c;
                bodyBounds = c.bounds;
                bodyDistance = _hits[i].distance;
            }

            if (_itemDirector == null) _registry.Value.TryGetFirst(out _itemDirector);
            if (HarpoonDormantItems.TryFindNearSegment(_itemDirector, _dormantCandidates, from, direction, distance, radius,
                    item => item != this && IsHookable(item), ref bodyDistance, out HeldItemBase dormant, out Bounds dormantBounds))
            {
                bodyCollider = null;
                body = dormant;
                bodyBounds = dormantBounds;
            }
            if (body == null) return false;

            Vector3 contactTip = from + direction * bodyDistance;
            Vector3 center = bodyBounds.center;
            Vector3 toCenter = center - contactTip;
            snappedDirection = toCenter.sqrMagnitude > 1e-6f ? toCenter.normalized : direction;

            if (Physics.Linecast(contactTip, center, out RaycastHit blocker, _hitLayers & ~_assistLayers, QueryTriggerInteraction.Ignore)
                && !IsIgnored(blocker.collider.transform))
                return false;

            float reach = toCenter.magnitude + bodyBounds.extents.magnitude + 1f;
            var ray = new Ray(center - snappedDirection * reach, snappedDirection);
            if (bodyCollider != null)
                point = bodyCollider.Raycast(ray, out RaycastHit surface, reach * 2f) ? surface.point : bodyCollider.ClosestPoint(contactTip);
            else
                point = bodyBounds.IntersectRay(ray, out float enter) ? ray.GetPoint(enter) : center;
            return true;
        }

        /// <summary>Loose items, carcasses (not the owl's: it is no item) and crewmates. Living creatures shed the hook.</summary>
        private static bool IsHookable(IHarpoonTarget target) => target is HeldItemBase or PlayerHarpoonTether;

        private void ReportHit(Component collider, Vector3 point, Vector3 direction)
        {
            Quaternion rotation = Quaternion.LookRotation(direction, Vector3.up) * HeldRoll;
            Vector3 pivot = point + direction * _embedDepth - direction * _tipLength;

            HarpoonShotState s = Next(HarpoonPhase.Stuck);
            ClassifyHold(collider, pivot, rotation, point + direction * 0.1f, ref s);

            // A creature, the owl's carcass or anything else alive and spawned: the hook glances off and comes back.
            if (s.Hold == HarpoonHold.Object && !(ResolveTarget(s) is { } target && IsHookable(target)))
            {
                Owner_StartReel(pivot, drags: false, "glanced off a body it can't hold");
                return;
            }
            Write(s);
        }

        /// <summary>Train → car space; any spawned object → its root space; everything else → world.</summary>
        private void ClassifyHold(Component collider, Vector3 pivot, Quaternion rotation, Vector3 probe, ref HarpoonShotState s)
        {
            s.Hold = HarpoonHold.World;
            s.AnchorId = TrainAnchorRegistry.NoAnchor;
            s.TargetId = 0;
            s.StuckPosition = WorldOrigin.ToShared(pivot);
            s.StuckRotation = rotation;

            TrainAuthority train = collider.GetComponentInParent<HeldItemBase>() == null ? collider.GetComponentInParent<TrainAuthority>() : null;
            if (train != null)
            {
                TrainCarAnchor anchor = train.ResolveBestAnchorAt(probe);
                if (anchor == null) anchor = train.GetComponentInChildren<TrainCarAnchor>();
                if (anchor != null)
                {
                    s.Hold = HarpoonHold.Car;
                    s.AnchorId = anchor.AnchorId;
                    s.StuckPosition = anchor.transform.InverseTransformPoint(pivot);
                    s.StuckRotation = Quaternion.Inverse(anchor.transform.rotation) * rotation;
                }
                return;
            }

            NetworkObject owner = collider.GetComponentInParent<NetworkObject>();
            if (owner == null || !owner.IsSpawned) return;
            s.Hold = HarpoonHold.Object;
            s.TargetId = owner.NetworkObjectId;
            s.StuckPosition = owner.transform.InverseTransformPoint(pivot);
            s.StuckRotation = Quaternion.Inverse(owner.transform.rotation) * rotation;
        }

        // ─── Dragging a hooked body (its driver only) ────────────────────────

        private void DriveDraggedBody(double now)
        {
            HarpoonShotState s = State;
            bool dragNow = s.Phase == HarpoonPhase.Reeling && s.Drags;
            IHarpoonTarget target = dragNow ? ResolveTarget(s) : null;
            SetGhostedItem(target as HeldItemBase);

            if (_draggedTarget != null && !IsSameDrag(target, s)) ReleaseDraggedTarget(s);
            if (target == null || !target.IsHarpoonDriver || !IsHookable(target)) return;

            if (_draggedTarget == null)
            {
                if (_dragFinished && _dragSeq == s.Seq) return; // this reel already delivered its catch
                if (!target.CanBeDragged) return;
                _draggedTarget = target;
                _dragSeq = s.Seq;
                _dragFinished = false;
                // World offset frozen at the grab: a dragged player turning the camera must not swing the body.
                _dragOffset = target.HarpoonBody.rotation * s.StuckPosition;
                target.Harpoon_BeginDrag();
            }

            if (ReelProgress(s, now) >= 1f)
            {
                IHarpoonTarget dragged = _draggedTarget;
                _draggedTarget = null;
                _dragFinished = true;
                dragged.Harpoon_EndDrag(FindDropSpot(dragged));
                return;
            }
            _draggedTarget.Harpoon_DragTo(ReelPosition(s, now) - _dragOffset);
        }

        /// <summary>A reeled item must not shove anyone's CharacterController: ghost it against players on every machine.</summary>
        private void SetGhostedItem(HeldItemBase item)
        {
            if (ReferenceEquals(_ghostedItem, item)) return;
            if (_ghostedItem != null) _ghostedItem.SetHarpoonPlayerGhost(false);
            _ghostedItem = item != null ? item : null;
            if (_ghostedItem != null) _ghostedItem.SetHarpoonPlayerGhost(true);
        }

        private bool IsSameDrag(IHarpoonTarget target, in HarpoonShotState s) =>
            ReferenceEquals(_draggedTarget, target) && _dragSeq == s.Seq
            && _draggedTarget.IsHarpoonDriver && _draggedTarget.CanBeDragged;

        /// <summary>A newer state replaced the drag: a finished reel lands the catch, anything else lets it go here.</summary>
        private void ReleaseDraggedTarget(in HarpoonShotState s)
        {
            IHarpoonTarget dragged = _draggedTarget;
            _draggedTarget = null;
            if (_dragFinished) return;
            _dragFinished = true;
            if (dragged is UnityEngine.Object unityObject && unityObject == null) return;

            bool reelOver = s.Phase is HarpoonPhase.Loaded or HarpoonPhase.Flying && HarpoonShotState.IsNewer(s.Seq, _dragSeq);
            if (reelOver && dragged.IsHarpoonDriver && dragged.CanBeDragged) dragged.Harpoon_EndDrag(FindDropSpot(dragged));
            else dragged.Harpoon_AbortDrag();
        }

        [NoAutoStaticsCleanup] private static readonly float[] DropRings = { 1.1f, 1.6f, 2.2f };
        private const int DropRingSteps = 10;

        /// <summary>A free spot around the thrower, in front first; lying bodies need floor all around. Else at their feet.</summary>
        private Vector3 FindDropSpot(IHarpoonTarget target)
        {
            Physics.SyncTransforms();
            PlayerComponentsContainer holder = Holder;
            Transform holderRoot = holder != null ? holder.Root : transform;
            Vector3 center = holderRoot.position;
            Vector3 forward = Vector3.ProjectOnPlane(holderRoot.forward, Vector3.up);
            if (forward.sqrMagnitude < 1e-4f) forward = Vector3.forward;
            forward.Normalize();
            Transform body = target.HarpoonBody;
            float lying = target.HarpoonLyingRadius;

            foreach (float ring in DropRings)
                for (int k = 0; k < DropRingSteps; k++)
                {
                    // 0, +1, -1, +2, -2 ... steps from straight ahead.
                    int step = (k + 1) / 2 * (k % 2 == 0 ? -1 : 1);
                    Vector3 spot = center + Quaternion.Euler(0f, step * (360f / DropRingSteps), 0f) * forward * ring;
                    bool free = lying > 0f
                        ? BodySpace.CanLieAt(spot, lying, 0.5f, 0.6f, _bodyBlockingLayers, _bodyFloorLayers, body, holderRoot)
                        : BodySpace.CanStandAt(spot, 0.3f, 1.7f, 0.6f, _bodyBlockingLayers, _bodyFloorLayers, body, holderRoot);
                    if (free) return spot;
                }
            return center;
        }

        private IHarpoonTarget ResolveTarget(in HarpoonShotState s)
        {
            NetworkObject obj = ResolveObject(s);
            return obj != null ? HarpoonTargets.Resolve(obj) : null;
        }

        private NetworkObject ResolveObject(in HarpoonShotState s)
        {
            if (s.Hold != HarpoonHold.Object || s.TargetId == 0 || NetworkManager == null || NetworkManager.SpawnManager == null) return null;
            return NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(s.TargetId, out NetworkObject obj) ? obj : null;
        }

        private Transform ResolveAnchor(byte anchorId) =>
            _registry.Value.TryGetFirst(out TrainAnchorRegistry anchors) && anchors != null ? anchors.Resolve(anchorId) : null;

        // ─── Formulas (identical on every machine) ───────────────────────────

        private Vector3 FlightPosition(in HarpoonShotState s, float t) =>
            WorldOrigin.FromShared(s.FireOrigin) + s.FireVelocity * t + 0.5f * t * t * Gravity;

        private float ReelDuration(in HarpoonShotState s)
        {
            float distance = s.ReelFrom.magnitude;
            float speed = Mathf.Max(_reelSpeed, distance / _maxReelSeconds);
            return Mathf.Max(0.05f, distance / speed);
        }

        private float ReelProgress(in HarpoonShotState s, double now) =>
            s.Phase != HarpoonPhase.Reeling ? 0f : Mathf.Clamp01((float)((now - s.ReelTime) / ReelDuration(s)));

        /// <summary>The in-hand roll about the throw axis, kept in flight so the hook doesn't flip at the throw.</summary>
        private Quaternion HeldRoll => Quaternion.Euler(0f, 0f, _holdEuler.z);

        private Vector3 RestWorldPosition => _projectile.parent.TransformPoint(_restLocalPosition);
        private Quaternion RestWorldRotation => _projectile.parent.rotation * _restLocalRotation;

        private Vector3 ReelPosition(in HarpoonShotState s, double now) =>
            Vector3.Lerp(ReelBase + s.ReelFrom, RestWorldPosition, ReelProgress(s, now));

        private bool TryGetStuckPose(in HarpoonShotState s, out Pose pose)
        {
            pose = default;
            switch (s.Hold)
            {
                case HarpoonHold.World:
                    pose = new Pose(WorldOrigin.FromShared(s.StuckPosition), s.StuckRotation);
                    return true;
                case HarpoonHold.Car:
                    Transform anchor = ResolveAnchor(s.AnchorId);
                    if (anchor == null) return false;
                    pose = new Pose(anchor.TransformPoint(s.StuckPosition), anchor.rotation * s.StuckRotation);
                    return true;
                case HarpoonHold.Object:
                    NetworkObject obj = ResolveObject(s);
                    if (obj == null) return false;
                    pose = new Pose(obj.transform.TransformPoint(s.StuckPosition), obj.transform.rotation * s.StuckRotation);
                    return true;
            }
            return false;
        }

        /// <summary>Where the hook is now. False: on the item.</summary>
        private bool TryComputePose(in HarpoonShotState s, double now, out Pose pose)
        {
            pose = default;
            switch (s.Phase)
            {
                case HarpoonPhase.Flying:
                {
                    float t = (float)Math.Max(0d, now - s.FireTime);
                    Vector3 velocity = s.FireVelocity + Gravity * t;
                    pose = new Pose(FlightPosition(s, t), Quaternion.LookRotation(velocity, Vector3.up) * HeldRoll);
                    return true;
                }
                case HarpoonPhase.Stuck:
                    if (TryGetStuckPose(s, out pose)) return true;
                    pose = new Pose(_lastDrawnPosition, _lastDrawnRotation);
                    return _drawnOut;
                case HarpoonPhase.Reeling:
                {
                    float k = ReelProgress(s, now);
                    if (k >= 1f) return false;
                    if (s.Drags && TryGetStuckPose(s, out pose)) return true;
                    Vector3 position = ReelPosition(s, now);
                    Vector3 away = position - _holderRopeEnd.position;
                    Quaternion facing = away.sqrMagnitude > 1e-4f ? Quaternion.LookRotation(away, Vector3.up) * HeldRoll : RestWorldRotation;
                    pose = new Pose(position, Quaternion.Slerp(facing, RestWorldRotation, k * k));
                    return true;
                }
            }
            return false;
        }

        // ─── Drawing (GrappleHookView.LateUpdate, after the hold rig placed the item) ───

        internal void DrawLine()
        {
            if (!IsSpawned || !_restCaptured) return;
            HarpoonShotState s = State;
            // Another machine's change arrives late: start from where the hook is drawn, not where it should be.
            if (_drawnSeq != s.Seq)
            {
                _drawnSeq = s.Seq;
                if (!IsOwner && _drawnOut) _blendPending = true;
            }

            if (!TryComputePose(s, Now, out Pose pose))
            {
                ResetDrawn();
                return;
            }

            if (!_drawnOut)
            {
                _lastDrawnPosition = _projectile.position;
                _lastDrawnRotation = _projectile.rotation;
                _blendPending = !IsOwner;
            }
            if (_blendPending)
            {
                _blendPosition = _lastDrawnPosition - pose.position;
                _blendRotation = _lastDrawnRotation * Quaternion.Inverse(pose.rotation);
                _blendPending = false;
            }
            float decay = Mathf.Exp(-Time.deltaTime / _catchUpTime);
            _blendPosition *= decay;
            _blendRotation = Quaternion.Slerp(Quaternion.identity, _blendRotation, decay);

            Vector3 position = pose.position + _blendPosition;
            Quaternion rotation = _blendRotation * pose.rotation;
            _projectile.SetPositionAndRotation(position, rotation);
            _lastDrawnPosition = position;
            _lastDrawnRotation = rotation;
            _drawnOut = true;
            _rope.Draw(_holderRopeEnd.position, _holderRopeEnd.position, _projectileRopeEnd.position, true,
                taut: s.Phase == HarpoonPhase.Reeling);
        }

        private void ResetDrawn()
        {
            if (_drawnOut && _restCaptured) _projectile.SetLocalPositionAndRotation(_restLocalPosition, _restLocalRotation);
            _drawnOut = false;
            _blendPending = false;
            _blendPosition = Vector3.zero;
            _blendRotation = Quaternion.identity;
            if (_rope != null) _rope.Draw(Vector3.zero, Vector3.zero, Vector3.zero, false, false);
        }

        // ─── Drop where the hook is ──────────────────────────────────────────

        /// <summary>
        /// G while the hook is out: the item drops where the hook head is drawn. In flight it keeps the flight velocity;
        /// stuck (ground, wall, a body) it is pulled back out along the hook and off any collider, then simply falls.
        /// </summary>
        public override bool TryGetDropOverride(out Pose pose, out Vector3 velocity)
        {
            pose = default;
            velocity = Vector3.zero;
            HarpoonShotState s = State;
            if (s.Phase == HarpoonPhase.Loaded || !_drawnOut || !_restCaptured) return false;

            Quaternion rootRotation = _lastDrawnRotation * Quaternion.Inverse(_restInRoot.rotation);
            Vector3 rootPosition = _lastDrawnPosition - rootRotation * _restInRoot.position;
            Vector3 back = -(_lastDrawnRotation * Vector3.forward);

            if (s.Phase == HarpoonPhase.Flying)
                velocity = s.FireVelocity + Gravity * (float)Math.Max(0d, Now - s.FireTime);
            else
            {
                rootPosition += back * 0.15f + Vector3.up * 0.05f;
                for (int i = 0; i < 8 && Physics.CheckSphere(rootPosition, 0.12f, _bodyBlockingLayers, QueryTriggerInteraction.Ignore); i++)
                    rootPosition += back * 0.12f + Vector3.up * 0.06f;
            }
            pose = new Pose(rootPosition, rootRotation);
            return true;
        }
    }
}
