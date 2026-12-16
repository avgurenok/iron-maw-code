using Avgurenok.API;
using System;
using Unity.Netcode;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// The harpoon itself: fire (LMB), flight, hit, reel (RMB), dragging a hooked body home.
    ///
    /// Netcode: the projectile is not a NetworkObject and its pose is never streamed. HarpoonShotState holds a few
    /// deterministic events (fire: time/origin/velocity; reel: time/start), and every machine evaluates the same
    /// formulas against the synced server clock (GameClock.ServerNow), so all players see the same smooth arc.
    ///  • The shooter predicts each change at once (no network delay on LMB/RMB) with the Seq the server will assign;
    ///    the server validates and writes the state; a refused prediction is dropped after a timeout.
    ///  • The shooter alone sweeps for hits (trusted physics) and reports the hit pose in the frame of what was hit
    ///    (world, car, or a spawned object's root), so the stuck harpoon follows that thing everywhere.
    ///  • Machines that learn of a change late start from where they drew the harpoon and blend the gap out
    ///    over ~0.1 s instead of popping.
    ///  • A reeled body is moved by its own driver (server for creatures, the owner for players) along the same
    ///    reel formula; everyone else draws the harpoon on that body, so rope and body never disagree.
    /// </summary>
    public partial class HarpoonLauncherMount
    {
        [Header("Harpoon")]
        [Tooltip("Harpoon_Projectile under PitchPivot: the flying part.")]
        [SerializeField, RequiredValue] private Transform _projectile;
        [Tooltip("Rope ends: on the cannon and on the harpoon.")]
        [SerializeField] private Transform _launcherRopeEnd;
        [Tooltip("Guide at the muzzle (child of the cannon): the rope always leaves the gun here, so a tilted barrel " +
                 "never has the rope cut through it.")]
        [SerializeField] private Transform _ropeGuide;
        [SerializeField] private Transform _projectileRopeEnd;
        [SerializeField] private HarpoonRope _rope;
        [Tooltip("EXPERIMENTAL walkable rope planks; active only if the settings asset enables it.")]
        [SerializeField] private HarpoonRopeCollider _ropeCollider;
        [SerializeField] private HarpoonRopeSettingsSO _ropeSettings;
        [Tooltip("Muzzle speed, m/s. The car's own velocity is added on top.")]
        [SerializeField, Min(1f)] private float _launchSpeed = 48f;
        [Tooltip("Share of normal gravity on the harpoon: a long, slowly bending arc.")]
        [SerializeField, Range(0f, 1f)] private float _gravityScale = 0.35f;
        [Tooltip("Projectile pivot to tip, meters (forward).")]
        [SerializeField, Min(0.1f)] private float _tipLength = 1.64f;
        [Tooltip("How deep the tip sinks into what it hits, meters.")]
        [SerializeField, Min(0f)] private float _embedDepth = 0.3f;
        [SerializeField, Min(0.01f)] private float _hitRadius = 0.06f;
        [SerializeField] private LayerMask _hitLayers;

        [Header("Hit assist (bodies and items)")]
        [Tooltip("Layers the assist may catch (players, creatures, world items). Dormant items are found without physics.")]
        [SerializeField] private LayerMask _assistLayers;
        [Tooltip("Catch radius around the harpoon for bodies right after the shot, meters.")]
        [SerializeField, Min(0f)] private float _assistRadiusNear = 0.35f;
        [Tooltip("Extra catch radius per meter flown: far shots forgive more.")]
        [SerializeField, Min(0f)] private float _assistRadiusPerMeter = 0.015f;
        [SerializeField, Min(0f)] private float _assistRadiusMax = 1.1f;
        [Tooltip("A shot that hits nothing for this long reels itself in.")]
        [SerializeField, Min(1f)] private float _maxFlightSeconds = 14f;
        [Tooltip("The server reels a flight in itself this long after the shooter should have (stalled or backgrounded tab).")]
        [SerializeField, Min(0.5f)] private float _serverFlightSlack = 2f;
        [Tooltip("A stuck harpoon tears out in world or car geometry once the rope is this much longer than when it hit. " +
                 "In a body or item it never tears; only its despawn frees it.")]
        [SerializeField, Min(1f)] private float _ropeSlack = 25f;
        [Tooltip("Reel speed, m/s; long reels speed up to finish within Max Reel Seconds.")]
        [SerializeField, Min(1f)] private float _reelSpeed = 18f;
        [SerializeField, Min(0.5f)] private float _maxReelSeconds = 6f;
        [SerializeField, Min(0f)] private float _fireCooldown = 0.5f;
        [Tooltip("Late-learned changes blend from the drawn pose over this time constant, seconds.")]
        [SerializeField, Min(0.01f)] private float _catchUpTime = 0.1f;
        [Tooltip("A prediction the server never confirmed is dropped after this long, seconds.")]
        [SerializeField, Min(0.5f)] private float _predictionTimeout = 2f;

        [Header("Catch drop")]
        [Tooltip("Where a reeled-in body is put, in launcher root space, first free spot wins.")]
        [SerializeField] private Vector3[] _dropSpots =
        {
            new(1.0f, 0f, -0.5f), new(-1.0f, 0f, -0.5f), new(1.1f, 0f, 0.7f), new(-1.1f, 0f, 0.7f),
            new(0f, 0f, 1.5f), new(0f, 0f, -2.4f),
        };
        [SerializeField] private LayerMask _bodyBlockingLayers;
        [SerializeField] private LayerMask _bodyFloorLayers;

        [Header("Prompts")]
        [SerializeField] private string _promptLoaded = "A / D  TURN    MOUSE  AIM    LMB  FIRE    E  LET GO";
        [SerializeField] private string _promptOut = "A / D  TURN    MOUSE  AIM    RMB / Q  REEL IN    E  LET GO";
        [SerializeField] private string _promptReeling = "A / D  TURN    MOUSE  AIM    REELING IN    E  LET GO";
        [SerializeField] private string _approachPrompt = "E  OPERATE     HOLD E  DISMANTLE";
        [SerializeField] private string _approachPromptOut = "E  OPERATE     REEL IN TO DISMANTLE";
        [SerializeField] private string _dismantleRefusedNotice = "REEL THE HARPOON IN FIRST.";

        private readonly NetworkVariable<HarpoonShotState> _shot = new(
            HarpoonShotState.Loaded(0, 0), NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private HarpoonShotState _view;
        private float _predictedAt = -1f;
        private bool _viewInitialized;

        private Vector3 _restLocalPosition;
        private Quaternion _restLocalRotation;
        private bool _drawnOut;
        private Vector3 _lastDrawnPosition;
        private Quaternion _lastDrawnRotation = Quaternion.identity;
        private bool _blendPending;
        private Vector3 _blendPosition;
        private Quaternion _blendRotation = Quaternion.identity;

        private Vector3 _prevTip;
        private bool _hasPrevTip;
        private ushort _sweptSeq;
        private Transform _shooterRoot;
        private ulong _shooterRootFor = ulong.MaxValue;

        private Vector3 _prevRootPosition;
        private Vector3 _rootVelocity;
        private bool _hasPrevRoot;

        private System.IDisposable _shiftSubscription;

        // World-space frame-to-frame caches follow a rebase (no blend/sweep/velocity spike across it).
        private void OnWorldShifted(Vector3 delta)
        {
            _lastDrawnPosition += delta; // _blendPosition is an offset: unchanged
            _prevTip += delta;
            _prevRootPosition += delta;
        }
        private float _nextFireAt;

        private IHarpoonTarget _draggedTarget;
        private HeldItemBase _ghostedItem; // reeled item that passes through players (every machine)
        private ushort _dragSeq;
        private bool _dragFinished;
        private Vector3 _dragOffset;
        private ushort _dockedSeq;

        private ushort _serverStuckSeq;
        private float _serverStuckLength;

        // Server: the Stuck state (by Seq) of a hit the creature survived, and when it reels back.
        private const double RecallDelaySeconds = 0.12;
        private ushort _recallSeq;
        private double _recallAt;

        private readonly RaycastHit[] _hits = new RaycastHit[16];
        private readonly System.Collections.Generic.List<IProximityActivated> _dormantCandidates = new();
        private WorldItemActivationDirector _itemDirector;

        private static Vector3 Gravity(float scale) => Physics.gravity * scale;
        private double Now => GameClock.ServerNow(NetworkManager);
        private bool IsHarpoonHome => _view.Phase == HarpoonPhase.Loaded || (_view.Phase == HarpoonPhase.Reeling && ReelProgress(Now) >= 1f);

        // ─── Lifecycle (called from the main part) ───────────────────────────

        private void InitializeShot()
        {
            _restLocalPosition = _projectile.localPosition;
            _restLocalRotation = _projectile.localRotation;
            EnsureShotDefaults();
            _view = _shot.Value;
            _viewInitialized = true;
            _dockedSeq = _view.Seq;
        }

        private bool IsHostClient(ulong id) => id == NetworkManager.ServerClientId;

        private void EnsureShotDefaults()
        {
            if (_hitLayers.value == 0)
                _hitLayers = LayerMask.GetMask("Default", "TransparentFX", "Water", "Train", "Railroad", "POI", "DefaultPlayer", "Creature", "WorldItem");
            if (_assistLayers.value == 0)
                _assistLayers = LayerMask.GetMask("DefaultPlayer", "Creature", "WorldItem");
            // Items are always assist targets, also on launchers built before they were.
            _assistLayers |= LayerMask.GetMask("WorldItem");
            if (_bodyBlockingLayers.value == 0)
                _bodyBlockingLayers = LayerMask.GetMask("Default", "TransparentFX", "Water", "Train", "Railroad", "POI", "DefaultPlayer", "WorldItem");
            if (_bodyFloorLayers.value == 0)
                _bodyFloorLayers = LayerMask.GetMask("Default", "TransparentFX", "Train", "Railroad", "POI");
        }

        private void ShutdownShot()
        {
            if (_draggedTarget != null && _draggedTarget.IsHarpoonDriver) _draggedTarget.Harpoon_AbortDrag();
            _draggedTarget = null;
            SetGhostedItem(null);
        }

        /// <summary>A reeled item must not shove anyone's CharacterController: ghost it against players on every machine.</summary>
        private void SetGhostedItem(HeldItemBase item)
        {
            if (ReferenceEquals(_ghostedItem, item)) return;
            if (_ghostedItem != null) _ghostedItem.SetHarpoonPlayerGhost(false);
            _ghostedItem = item != null ? item : null;
            if (_ghostedItem != null) _ghostedItem.SetHarpoonPlayerGhost(true);
        }

        /// <summary>Update: velocity sample, reconcile with the server, hit sweep, body drag, server bookkeeping.</summary>
        private void TickShot()
        {
            if (!_viewInitialized) return;
            SampleRootVelocity();
            ReconcileView();

            double now = Now;
            if (_view.Phase == HarpoonPhase.Flying && _view.Shooter == NetworkManager.LocalClientId) SweepFlight(now);
            DriveDraggedBody(now);
            if (_view.Phase == HarpoonPhase.Reeling && ReelProgress(now) >= 1f && _dockedSeq != _view.Seq)
            {
                _dockedSeq = _view.Seq;
                _audio.PlayDocked(transform.position);
            }
            if (IsServer) Server_TickShot(now);
        }

        private void SampleRootVelocity()
        {
            Vector3 position = transform.position;
            float dt = Time.deltaTime;
            if (_hasPrevRoot && dt > 1e-5f)
            {
                Vector3 raw = (position - _prevRootPosition) / dt;
                // A teleport (placement, restart) is not a velocity.
                if (raw.sqrMagnitude < 150f * 150f)
                    _rootVelocity = Vector3.Lerp(_rootVelocity, raw, 1f - Mathf.Exp(-dt / 0.12f));
            }
            _prevRootPosition = position;
            _hasPrevRoot = true;
        }

        // ─── View state: prediction vs server ────────────────────────────────

        private void ReconcileView()
        {
            HarpoonShotState server = _shot.Value;
            if (server.Equals(_view)) { _predictedAt = -1f; return; }

            bool serverNewer = HarpoonShotState.IsNewer(server.Seq, _view.Seq) || server.Seq == _view.Seq;
            bool predictionExpired = _predictedAt >= 0f && Time.time > _predictedAt + _predictionTimeout;
            if (serverNewer || predictionExpired) Adopt(server, blend: true);
        }

        private void Adopt(HarpoonShotState state, bool blend)
        {
            HarpoonShotState previous = _view;
            _view = state;
            _predictedAt = -1f;
            _blendPending = blend && _drawnOut;
            OnViewChanged(previous, state);
        }

        private void Predict(HarpoonShotState state)
        {
            HarpoonShotState previous = _view;
            _view = state;
            _predictedAt = Time.time;
            OnViewChanged(previous, state);
        }

        /// <summary>Sounds and sweep bookkeeping on any phase change, predicted or learned.</summary>
        private void OnViewChanged(HarpoonShotState previous, HarpoonShotState state)
        {
            if (previous.Seq == state.Seq && previous.Phase == state.Phase) return;
            Vector3 at = _drawnOut ? _lastDrawnPosition : _projectile.position;
            switch (state.Phase)
            {
                case HarpoonPhase.Flying:
                    _hasPrevTip = false;
                    if (previous.Phase != HarpoonPhase.Flying)
                    {
                        _audio.PlayFire(_projectile.position);
                        ShakeNearMount(CameraShake.Strength.Heavy, 0.5f);
                    }
                    break;
                case HarpoonPhase.Stuck:
                    _audio.PlayImpact(state.Hold == HarpoonHold.Object && ResolveTarget(state) != null, TryGetStuckPose(state, out Pose p) ? p.position : at);
                    ShakeNearMount(CameraShake.Strength.Light, 0.35f);
                    break;
                case HarpoonPhase.Reeling:
                    _audio.PlayReelStart(at);
                    ShakeNearMount(CameraShake.Strength.Medium, 0.6f);
                    break;
                case HarpoonPhase.Loaded when previous.Phase == HarpoonPhase.Reeling:
                    ShakeNearMount(CameraShake.Strength.Medium, 0.35f); // harpoon slams home
                    break;
            }
        }

        // Phase changes reach every peer, so each shakes itself; the operator feels it hardest.
        private void ShakeNearMount(float amplitude, float seconds) =>
            CameraShake.LocalAt(transform.position, _mountShakeRadius, amplitude * (_locallyOperated ? 1.8f : 1f), seconds);

        // ─── Operator input ──────────────────────────────────────────────────

        void IOperableStation.Owner_PrimaryAction()
        {
            if (!IsHarpoonHome || Time.time < _nextFireAt)
            {
                _audio.PlayDryFire(_projectile.position);
                CameraShake.Local(CameraShake.Strength.Tiny, 0.2f);
                return;
            }
            _nextFireAt = Time.time + _fireCooldown;

            ushort seq = (ushort)(_view.Seq + (_view.Phase == HarpoonPhase.Reeling ? 2 : 1));
            Vector3 origin = _projectile.position;
            Vector3 velocity = _pitchPivot.forward * _launchSpeed + _rootVelocity;
            double fireTime = Now;

            HarpoonShotState state = HarpoonShotState.Loaded(seq, NetworkManager.LocalClientId);
            state.Phase = HarpoonPhase.Flying;
            state.FireTime = fireTime;
            state.FireOrigin = WorldOrigin.ToShared(origin);
            state.FireVelocity = velocity;
            Predict(state);
            FireRpc(state.FireOrigin, velocity, fireTime);
        }

        void IOperableStation.Owner_SecondaryAction()
        {
            if (_view.Phase != HarpoonPhase.Flying && _view.Phase != HarpoonPhase.Stuck) return;
            RequestReel();
        }

        /// <summary>Operator (RMB) or the shooter's own flight timeout: reel from where the harpoon is drawn now.</summary>
        private void RequestReel()
        {
            double now = Now;
            if (!TryComputePose(_view, now, out Pose current)) current = new Pose(_lastDrawnPosition, _lastDrawnRotation);

            bool drags = _view.Phase == HarpoonPhase.Stuck && ResolveTarget(_view) is { CanBeDragged: true };
            HarpoonShotState state = _view;
            state.Seq = (ushort)(_view.Seq + 1);
            state.Phase = HarpoonPhase.Reeling;
            state.ReelTime = now;
            state.ReelFrom = transform.InverseTransformPoint(current.position);
            state.Drags = drags;
            Predict(state);
            ReelRpc(state.ReelFrom, now, drags);
        }

        // ─── Flight sweep (shooter only) ─────────────────────────────────────

        private void SweepFlight(double now)
        {
            float t = (float)Math.Max(0d, now - _view.FireTime);
            Vector3 velocity = _view.FireVelocity + Gravity(_gravityScale) * t;
            Vector3 position = FlightPosition(_view, t);
            Vector3 tip = position + velocity.normalized * _tipLength;

            if (!_hasPrevTip || _sweptSeq != _view.Seq)
            {
                _prevTip = WorldOrigin.FromShared(_view.FireOrigin) + _view.FireVelocity.normalized * _tipLength;
                _hasPrevTip = true;
                _sweptSeq = _view.Seq;
            }

            // The train moves its colliders in Update; the sweep must see where they are this frame.
            Physics.SyncTransforms();
            Vector3 delta = tip - _prevTip;
            float distance = delta.magnitude;
            if (distance > 1e-4f)
            {
                Vector3 direction = delta / distance;
                bool exact = TryFindHit(_prevTip, direction, distance, out RaycastHit hit);
                // A body near the line wins over a wall behind it, never over one in front of it.
                float flown = Vector3.Distance(WorldOrigin.FromShared(_view.FireOrigin), tip);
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

            if (t > _maxFlightSeconds || position.y < transform.position.y - 250f) RequestReel();
        }

        private bool TryFindHit(Vector3 from, Vector3 direction, float distance, out RaycastHit nearest)
        {
            nearest = default;
            bool found = false;
            Transform shooter = ShooterRoot();
            int count = Physics.SphereCastNonAlloc(from, _hitRadius, direction, _hits, distance, _hitLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                RaycastHit hit = _hits[i];
                Transform t = hit.collider.transform;
                if (t.IsChildOf(transform) || (shooter != null && t.IsChildOf(shooter))) continue;
                if (found && hit.distance >= nearest.distance) continue;
                if (hit.distance <= 0f) hit.point = hit.collider.ClosestPoint(from);
                nearest = hit;
                found = true;
            }
            return found;
        }

        /// <summary>
        /// Forgiving catch for living targets: a wide sweep (radius grows with distance flown) against bodies only.
        /// A caught body gets the harpoon re-aimed from where the tip was toward its center, as if the shot had been
        /// true, so it sinks into the torso. Needs a clear line from the tip to the body (no catching around walls).
        /// </summary>
        private bool TryFindAssistHit(Vector3 from, Vector3 direction, float distance, float flown,
            out Component body, out float bodyDistance, out Vector3 point, out Vector3 snappedDirection)
        {
            body = null;
            bodyDistance = float.MaxValue;
            point = default;
            snappedDirection = direction;
            float radius = Mathf.Min(_assistRadiusMax, _assistRadiusNear + flown * _assistRadiusPerMeter);
            if (radius <= _hitRadius) return false;

            Transform shooter = ShooterRoot();
            Collider bodyCollider = null;
            Bounds bodyBounds = default;
            int count = Physics.SphereCastNonAlloc(from, radius, direction, _hits, distance, _assistLayers, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                Collider c = _hits[i].collider;
                if (c.transform.IsChildOf(transform) || (shooter != null && c.transform.IsChildOf(shooter))) continue;
                if (_hits[i].distance >= bodyDistance) continue;
                IHarpoonTarget target = HarpoonTargets.Resolve(c);
                if (target == null || !target.CanBeDragged) continue;
                bodyCollider = c;
                body = c;
                bodyBounds = c.bounds;
                bodyDistance = _hits[i].distance;
            }

            // Dormant items far from every player have their colliders off: physics can't see them.
            if (TryFindDormantItem(from, direction, distance, radius, ref bodyDistance, out HeldItemBase item, out Bounds itemBounds))
            {
                bodyCollider = null;
                body = item;
                bodyBounds = itemBounds;
            }
            if (body == null) return false;

            Vector3 contactTip = from + direction * bodyDistance;
            Vector3 center = bodyBounds.center;
            Vector3 toCenter = center - contactTip;
            snappedDirection = toCenter.sqrMagnitude > 1e-6f ? toCenter.normalized : direction;

            if (Physics.Linecast(contactTip, center, out RaycastHit blocker, _hitLayers & ~_assistLayers, QueryTriggerInteraction.Ignore)
                && !blocker.collider.transform.IsChildOf(transform))
                return false;

            // Surface point where the re-aimed harpoon meets the body.
            float reach = toCenter.magnitude + bodyBounds.extents.magnitude + 1f;
            var ray = new Ray(center - snappedDirection * reach, snappedDirection);
            if (bodyCollider != null)
                point = bodyCollider.Raycast(ray, out RaycastHit surface, reach * 2f) ? surface.point : bodyCollider.ClosestPoint(contactTip);
            else
                point = bodyBounds.IntersectRay(ray, out float enter) ? ray.GetPoint(enter) : center;
            return true;
        }

        /// <summary>
        /// The nearest dormant item (colliders off) whose bounds come within <paramref name="radius"/> of the swept
        /// segment, closer along it than <paramref name="bestDistance"/>. Items with live colliders are left to physics.
        /// </summary>
        private bool TryFindDormantItem(Vector3 from, Vector3 direction, float distance, float radius,
            ref float bestDistance, out HeldItemBase best, out Bounds bestBounds)
        {
            best = null;
            bestBounds = default;
            if (_itemDirector == null) _registry.Value.TryGetFirst(out _itemDirector);
            return HarpoonDormantItems.TryFindNearSegment(_itemDirector, _dormantCandidates, from, direction, distance, radius,
                null, ref bestDistance, out best, out bestBounds);
        }

        private Transform ShooterRoot()
        {
            if (_shooterRootFor == _view.Shooter && _shooterRoot != null) return _shooterRoot;
            _shooterRootFor = _view.Shooter;
            _shooterRoot = null;
            foreach (PlayerComponentsContainer player in _registry.Value.GetAll<PlayerComponentsContainer>())
                if (player != null && player.IsSpawned && player.OwnerClientId == _view.Shooter) _shooterRoot = player.Root;
            return _shooterRoot;
        }

        private void ReportHit(Component collider, Vector3 point, Vector3 direction)
        {
            Quaternion rotation = Quaternion.LookRotation(direction, Vector3.up);
            Vector3 pivot = point + direction * _embedDepth - direction * _tipLength;

            HarpoonShotState state = _view;
            state.Seq = (ushort)(_view.Seq + 1);
            state.Phase = HarpoonPhase.Stuck;
            // The car is resolved a little inside what was hit: the pivot itself may sit outside the car's volume.
            ClassifyHold(collider, pivot, rotation, point + direction * 0.1f, ref state);
            Predict(state);
            ReportHitRpc(state.Hold, state.AnchorId, state.TargetId, state.StuckPosition, state.StuckRotation);
        }

        /// <summary>Train → car space; any spawned object → its root space; everything else → world.</summary>
        private void ClassifyHold(Component collider, Vector3 pivot, Quaternion rotation, Vector3 probe, ref HarpoonShotState state)
        {
            state.Hold = HarpoonHold.World;
            state.AnchorId = TrainAnchorRegistry.NoAnchor;
            state.TargetId = 0;
            state.StuckPosition = WorldOrigin.ToShared(pivot);
            state.StuckRotation = rotation;

            // An item wins over the car it may ride in: the harpoon holds the item, not the car.
            TrainAuthority train = collider.GetComponentInParent<HeldItemBase>() == null ? collider.GetComponentInParent<TrainAuthority>() : null;
            if (train != null)
            {
                TrainCarAnchor anchor = train.ResolveBestAnchorAt(probe);
                if (anchor == null) anchor = train.GetComponentInChildren<TrainCarAnchor>();
                if (anchor != null)
                {
                    state.Hold = HarpoonHold.Car;
                    state.AnchorId = anchor.AnchorId;
                    state.StuckPosition = anchor.transform.InverseTransformPoint(pivot);
                    state.StuckRotation = Quaternion.Inverse(anchor.transform.rotation) * rotation;
                }
                return;
            }

            NetworkObject owner = collider.GetComponentInParent<NetworkObject>();
            if (owner == null || !owner.IsSpawned) return;
            state.Hold = HarpoonHold.Object;
            state.TargetId = owner.NetworkObjectId;
            state.StuckPosition = owner.transform.InverseTransformPoint(pivot);
            state.StuckRotation = Quaternion.Inverse(owner.transform.rotation) * rotation;
        }

        // ─── Dragging a hooked body (its driver only) ────────────────────────

        private void DriveDraggedBody(double now)
        {
            bool dragNow = _view.Phase == HarpoonPhase.Reeling && _view.Drags;
            IHarpoonTarget target = dragNow ? ResolveTarget(_view) : null;
            SetGhostedItem(target as HeldItemBase);

            if (_draggedTarget != null && !IsSameDrag(target)) ReleaseDraggedTarget();
            if (target == null || !target.IsHarpoonDriver) return;

            if (_draggedTarget == null)
            {
                if (_dragFinished && _dragSeq == _view.Seq) return; // this reel already delivered its catch
                if (!target.CanBeDragged) return;
                _draggedTarget = target;
                _dragSeq = _view.Seq;
                _dragFinished = false;
                // World offset frozen at the grab: a dragged player turning the camera rotates the root, and
                // root.rotation * offset would swing the body around the harpoon (meters, through walls).
                Transform grabbed = target.HarpoonBody;
                _dragOffset = grabbed.rotation * _view.StuckPosition;
                target.Harpoon_BeginDrag();
            }

            if (ReelProgress(now) >= 1f)
            {
                LandDraggedTarget();
                return;
            }

            _draggedTarget.Harpoon_DragTo(ReelPosition(_view, now) - _dragOffset);
        }

        private bool IsSameDrag(IHarpoonTarget target) =>
            ReferenceEquals(_draggedTarget, target) && _dragSeq == _view.Seq
            && _draggedTarget.IsHarpoonDriver && _draggedTarget.CanBeDragged;

        /// <summary>
        /// The drag this machine drives was replaced by a newer state. The driver alone decides how a drag ends:
        /// if the reel is simply over (the server's clock got to "loaded" before ours, a new shot already flies), the
        /// catch lands as planned; anything else (body lost, picked up, despawned) lets it go where it is.
        /// </summary>
        private void ReleaseDraggedTarget()
        {
            IHarpoonTarget dragged = _draggedTarget;
            _draggedTarget = null;
            if (_dragFinished) return;
            _dragFinished = true;
            if (dragged is UnityEngine.Object unityObject && unityObject == null) return; // destroyed with its body

            bool reelOver = (_view.Phase == HarpoonPhase.Loaded || _view.Phase == HarpoonPhase.Flying)
                            && HarpoonShotState.IsNewer(_view.Seq, _dragSeq);
            if (reelOver && dragged.IsHarpoonDriver && dragged.CanBeDragged) dragged.Harpoon_EndDrag(FindDropSpot(dragged));
            else dragged.Harpoon_AbortDrag();
        }

        private void LandDraggedTarget()
        {
            IHarpoonTarget dragged = _draggedTarget;
            _draggedTarget = null;
            _dragFinished = true;
            dragged.Harpoon_EndDrag(FindDropSpot(dragged));
        }

        /// <summary>
        /// Standing bodies: first free _dropSpots spot clear of the operator, then any free one. Lying carcasses need
        /// floor all around (a sprawled body at a roof edge rolls off) and room for several of them, so they search
        /// rings around the column, nearest first, then with a smaller footprint. Last resort: the operator's own
        /// stand, known to hold a body. Never an unchecked spot: that put bodies inside geometry.
        /// </summary>
        private Vector3 FindDropSpot(IHarpoonTarget target)
        {
            // The train moved its colliders this frame; the checks must see them where they are.
            Physics.SyncTransforms();
            Transform body = target.HarpoonBody;
            float lying = target.HarpoonLyingRadius;
            bool operated = IsOperated;
            Vector3 operatorAt = OperatorPose.position;

            if (lying > 0f)
            {
                foreach (float scale in LyingFootprintScales)
                foreach (float ring in LyingRings)
                    for (int k = 0; k < LyingRingSteps; k++)
                    {
                        float angle = k * (360f / LyingRingSteps) * Mathf.Deg2Rad;
                        Vector3 spot = transform.TransformPoint(new Vector3(Mathf.Sin(angle), 0f, Mathf.Cos(angle)) * ring);
                        float radius = lying * scale;
                        if (operated && (spot - operatorAt).sqrMagnitude < (radius + 0.4f) * (radius + 0.4f)) continue;
                        if (BodySpace.CanLieAt(spot, radius, 0.5f, 0.6f, _bodyBlockingLayers, _bodyFloorLayers, body, transform))
                            return spot;
                    }
            }

            for (int pass = 0; pass < 2; pass++)
            {
                foreach (Vector3 local in _dropSpots)
                {
                    Vector3 spot = transform.TransformPoint(local);
                    if (pass == 0 && operated && (spot - operatorAt).sqrMagnitude < 0.8f * 0.8f) continue;
                    if (BodySpace.CanStandAt(spot, 0.3f, 1.7f, 0.6f, _bodyBlockingLayers, _bodyFloorLayers, body, transform))
                        return spot;
                }
            }
            return operatorAt;
        }

        [NoAutoStaticsCleanup] private static readonly float[] LyingFootprintScales = { 1f, 0.7f };
        [NoAutoStaticsCleanup] private static readonly float[] LyingRings = { 1.5f, 2.2f, 2.9f, 3.6f };
        private const int LyingRingSteps = 12;

        private IHarpoonTarget ResolveTarget(in HarpoonShotState state)
        {
            NetworkObject obj = ResolveObject(state);
            return obj != null ? HarpoonTargets.Resolve(obj) : null;
        }

        private NetworkObject ResolveObject(in HarpoonShotState state)
        {
            if (state.Hold != HarpoonHold.Object || state.TargetId == 0 || NetworkManager == null || NetworkManager.SpawnManager == null) return null;
            return NetworkManager.SpawnManager.SpawnedObjects.TryGetValue(state.TargetId, out NetworkObject obj) ? obj : null;
        }

        // ─── Formulas (identical on every machine) ───────────────────────────

        private Vector3 FlightPosition(in HarpoonShotState state, float t) =>
            WorldOrigin.FromShared(state.FireOrigin) + state.FireVelocity * t + 0.5f * t * t * Gravity(_gravityScale);

        private float ReelDuration(in HarpoonShotState state)
        {
            Vector3 column = transform.InverseTransformPoint(_yawPivot.position);
            float distance = Vector3.Distance(state.ReelFrom, column);
            float speed = Mathf.Max(_reelSpeed, distance / _maxReelSeconds);
            return Mathf.Max(0.05f, distance / speed);
        }

        private float ReelProgress(double now) =>
            _view.Phase != HarpoonPhase.Reeling ? 0f : Mathf.Clamp01((float)((now - _view.ReelTime) / ReelDuration(_view)));

        private Vector3 RestWorldPosition => _pitchPivot.TransformPoint(_restLocalPosition);
        private Quaternion RestWorldRotation => _pitchPivot.rotation * _restLocalRotation;

        /// <summary>Reel: straight home in launcher space, eased at the end so the harpoon seats instead of slamming.</summary>
        private Vector3 ReelPosition(in HarpoonShotState state, double now)
        {
            float s = Mathf.Clamp01((float)((now - state.ReelTime) / ReelDuration(state)));
            Vector3 from = transform.TransformPoint(state.ReelFrom);
            return Vector3.Lerp(from, RestWorldPosition, s);
        }

        private bool TryGetStuckPose(in HarpoonShotState state, out Pose pose)
        {
            pose = default;
            switch (state.Hold)
            {
                case HarpoonHold.World:
                    pose = new Pose(WorldOrigin.FromShared(state.StuckPosition), state.StuckRotation);
                    return true;
                case HarpoonHold.Car:
                    Transform anchor = ResolveAnchor(state.AnchorId);
                    if (anchor == null) return false;
                    pose = new Pose(anchor.TransformPoint(state.StuckPosition), anchor.rotation * state.StuckRotation);
                    return true;
                case HarpoonHold.Object:
                    NetworkObject obj = ResolveObject(state);
                    if (obj == null) return false;
                    pose = new Pose(obj.transform.TransformPoint(state.StuckPosition), obj.transform.rotation * state.StuckRotation);
                    return true;
            }
            return false;
        }

        /// <summary>Where this state puts the harpoon now. False: at home (Loaded, or a finished reel).</summary>
        private bool TryComputePose(in HarpoonShotState state, double now, out Pose pose)
        {
            pose = default;
            switch (state.Phase)
            {
                case HarpoonPhase.Flying:
                {
                    float t = (float)Math.Max(0d, now - state.FireTime);
                    Vector3 velocity = state.FireVelocity + Gravity(_gravityScale) * t;
                    pose = new Pose(FlightPosition(state, t), Quaternion.LookRotation(velocity, Vector3.up));
                    return true;
                }
                case HarpoonPhase.Stuck:
                    if (TryGetStuckPose(state, out pose)) return true;
                    pose = new Pose(_lastDrawnPosition, _lastDrawnRotation);
                    return _drawnOut;
                case HarpoonPhase.Reeling:
                {
                    float s = Mathf.Clamp01((float)((now - state.ReelTime) / ReelDuration(state)));
                    if (s >= 1f) return false;
                    // A dragged body carries the harpoon: draw it on the body, which its driver moves along the reel.
                    if (state.Drags && TryGetStuckPose(state, out pose)) return true;
                    Vector3 position = ReelPosition(state, now);
                    Vector3 away = position - _yawPivot.position;
                    Quaternion facing = away.sqrMagnitude > 1e-4f ? Quaternion.LookRotation(away, Vector3.up) : RestWorldRotation;
                    pose = new Pose(position, Quaternion.Slerp(facing, RestWorldRotation, s * s));
                    return true;
                }
            }
            return false;
        }

        // ─── Drawing (LateUpdate, after bodies and transforms settled) ───────

        private void LateUpdate()
        {
            if (!IsSpawned || !_viewInitialized) return;

            bool out_ = TryComputePose(_view, Now, out Pose pose);
            if (!out_)
            {
                if (_drawnOut)
                {
                    _projectile.SetLocalPositionAndRotation(_restLocalPosition, _restLocalRotation);
                    _drawnOut = false;
                }
                _blendPending = false;
                _blendPosition = Vector3.zero;
                _blendRotation = Quaternion.identity;
            }
            else
            {
                if (!_drawnOut)
                {
                    // Leaving the cannon: a late-learned shot starts from the muzzle, not from where it already is.
                    _lastDrawnPosition = _projectile.position;
                    _lastDrawnRotation = _projectile.rotation;
                    _blendPending = _predictedAt < 0f;
                }
                if (_blendPending)
                {
                    _blendPosition = _lastDrawnPosition - pose.position;
                    _blendRotation = _lastDrawnRotation * Quaternion.Inverse(pose.rotation);
                    _blendPending = false;
                }
                float k = Mathf.Exp(-Time.deltaTime / _catchUpTime);
                _blendPosition *= k;
                _blendRotation = Quaternion.Slerp(Quaternion.identity, _blendRotation, k);

                Vector3 position = pose.position + _blendPosition;
                Quaternion rotation = _blendRotation * pose.rotation;
                _projectile.SetPositionAndRotation(position, rotation);
                _lastDrawnPosition = position;
                _lastDrawnRotation = rotation;
                _drawnOut = true;
            }

            if (_rope != null && _launcherRopeEnd != null && _projectileRopeEnd != null)
                _rope.Draw(_launcherRopeEnd.position, _ropeGuide != null ? _ropeGuide.position : _launcherRopeEnd.position,
                    _projectileRopeEnd.position, _drawnOut,
                    taut: _view.Phase == HarpoonPhase.Reeling);
            if (_ropeCollider != null && _rope != null)
                _ropeCollider.Sync(IsRopeWalkable, _rope.FreeSpan, transform, _projectile, _ropeSettings);
            _audio.TickLoops(this, _view.Phase == HarpoonPhase.Reeling && _drawnOut);
        }

        /// <summary>Planks only on a rope tied to something that holds still relative to the world or the car.</summary>
        private bool IsRopeWalkable =>
            _ropeSettings != null && _ropeSettings.WalkableRope && _drawnOut && _view.Phase == HarpoonPhase.Stuck
            && (_view.Hold == HarpoonHold.World || _view.Hold == HarpoonHold.Car);

        // ─── Prompts ─────────────────────────────────────────────────────────

        string IOperableStation.ControlsPrompt => _view.Phase switch
        {
            HarpoonPhase.Flying or HarpoonPhase.Stuck => _promptOut,
            HarpoonPhase.Reeling when !IsHarpoonHome => _promptReeling,
            _ => _promptLoaded,
        };

        string IInteractionPrompt.InteractionPrompt =>
            !CanInteract ? null : IsHarpoonHome ? _approachPrompt : _approachPromptOut;

        // ─── Server ──────────────────────────────────────────────────────────

        private void Server_Write(HarpoonShotState state) => _shot.Value = state;

        /// <summary>Finishes a reel whose time is up (also before judging a new request), drops a lost shooter.</summary>
        private void Server_TickShot(double now)
        {
            Server_SettleReel(now);

            HarpoonShotState s = _shot.Value;
            if (s.Phase == HarpoonPhase.Flying)
            {
                if (!IsHostClient(s.Shooter) && !NetworkManager.ConnectedClients.ContainsKey(s.Shooter))
                {
                    s.Seq++;
                    s.Shooter = NetworkManager.ServerClientId; // the server sweeps the rest of the flight
                    Server_Write(s);
                    return;
                }
                // The shooter's own timeout never runs if its tab stalls; the harpoon must not fall forever.
                float t = (float)(now - s.FireTime);
                Vector3 at = FlightPosition(s, t);
                if (t > _maxFlightSeconds + _serverFlightSlack || at.y < transform.position.y - 300f)
                    Server_ForceReel(s, now, at, "flight timed out");
                return;
            }

            if (Server_TryMoveOntoCorpse(ref s)) return;
            if (s.Phase != HarpoonPhase.Stuck) return;
            if (!TryGetStuckPose(s, out Pose stuck))
            {
                // What it was stuck in is gone (butchered, despawned): nothing holds it any more.
                if (s.Hold == HarpoonHold.Object) Server_ForceReel(s, now, _drawnOut ? _lastDrawnPosition : _projectile.position, "held object is gone");
                return;
            }
            // A creature that survived the hit: the harpoon comes back by itself, after a beat so everyone sees it land.
            if (_recallSeq == s.Seq && now >= _recallAt)
            {
                Server_ForceReel(s, now, stuck.position, "creature survived the hit");
                return;
            }
            // A harpoon in a body or item (a crewmate on an expedition) pays out rope without limit; only its
            // despawn (above) frees it.
            if (s.Hold == HarpoonHold.Object) return;

            // Static geometry: the rope can't stretch; past its length at the hit plus slack, the harpoon tears out.
            float length = Vector3.Distance(stuck.position, _yawPivot.position);
            if (_serverStuckSeq != s.Seq)
            {
                _serverStuckSeq = s.Seq;
                _serverStuckLength = length;
            }
            if (length > _serverStuckLength + _ropeSlack) Server_ForceReel(s, now, stuck.position, "rope overstretched");
        }

        /// <summary>
        /// Server: the player the harpoon holds died (cold, owl, anything). The corpse spawns at the player's root with
        /// the root's yaw, so the same local pose puts the harpoon in the corpse exactly where it was in the body. It
        /// stays stuck (or keeps reeling, now dragging the corpse) until someone reels it in: bringing the dead home.
        /// </summary>
        private const float CorpseMatchRadius = 10f;

        private bool Server_TryMoveOntoCorpse(ref HarpoonShotState s)
        {
            if (s.Hold != HarpoonHold.Object) return false;
            if (s.Phase != HarpoonPhase.Stuck && !(s.Phase == HarpoonPhase.Reeling && s.Drags)) return false;
            NetworkObject held = ResolveObject(s);
            if (held == null || !held.TryGetComponent(out PlayerComponentsContainer player)) return false;
            if (player.Health == null || !player.Health.IsDead) return false;

            PlayerCorpse corpse = player.Health.Server_LastCorpse;
            if (corpse == null) return false; // no corpse (prefab missing): stays on the dead body, RMB still reels
            // Only this death's corpse: an old one from an earlier death lies somewhere else entirely.
            if ((corpse.transform.position - player.Root.position).sqrMagnitude > CorpseMatchRadius * CorpseMatchRadius) return false;
            s.Seq++; // a new drag on the corpse, not a continuation of the player's
            s.TargetId = corpse.NetworkObjectId;
            Server_Write(s);
            return true;
        }

        /// <summary>Server: reel in from <paramref name="from"/> without dragging anything.</summary>
        private void Server_ForceReel(HarpoonShotState s, double now, Vector3 from, string reason)
        {
            s.Seq++;
            s.Phase = HarpoonPhase.Reeling;
            s.ReelTime = now;
            s.ReelFrom = transform.InverseTransformPoint(from);
            s.Drags = false;
            Server_Write(s);
            if (DevBuild.IsEnabled) Debug.Log($"[{nameof(HarpoonLauncherMount)}] Server reeled the harpoon in: {reason}.", this);
        }

        private void Server_SettleReel(double now)
        {
            HarpoonShotState s = _shot.Value;
            if (s.Phase != HarpoonPhase.Reeling) return;
            if (now < s.ReelTime + ReelDuration(s)) return;
            Server_Write(HarpoonShotState.Loaded((ushort)(s.Seq + 1), s.Shooter));
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void FireRpc(Vector3 origin, Vector3 velocity, double fireTime, RpcParams rpcParams = default)
        {
            ulong sender = rpcParams.Receive.SenderClientId;
            double now = Now;
            // The shooter's clock may finish a reel a moment before ours.
            Server_SettleReel(now + 0.3d);
            HarpoonShotState s = _shot.Value;
            float speedSlack = _launchSpeed + _rootVelocity.magnitude + 8f;
            float originSlack = 3f + _rootVelocity.magnitude * 0.5f;

            string refusal = _operator.Value != sender ? "sender is not the operator"
                : s.Phase != HarpoonPhase.Loaded ? $"harpoon not loaded ({s.Phase})"
                : !WorldOrigin.RecentlyShifted && (WorldOrigin.FromShared(origin) - _projectile.position).sqrMagnitude > originSlack * originSlack ? "origin far from the muzzle"
                : velocity.sqrMagnitude > speedSlack * speedSlack ? "velocity too high"
                : null;
            if (refusal != null)
            {
                Debug.LogWarning($"[{nameof(HarpoonLauncherMount)}] Fire by client {sender} refused: {refusal}.", this);
                return;
            }

            HarpoonShotState state = HarpoonShotState.Loaded((ushort)(s.Seq + 1), sender);
            state.Phase = HarpoonPhase.Flying;
            state.FireTime = Math.Clamp(fireTime, now - 1d, now);
            state.FireOrigin = origin;
            state.FireVelocity = velocity;
            Server_Write(state);
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void ReportHitRpc(HarpoonHold hold, byte anchorId, ulong targetId, Vector3 position, Quaternion rotation,
            RpcParams rpcParams = default)
        {
            HarpoonShotState s = _shot.Value;
            if (s.Phase != HarpoonPhase.Flying || s.Shooter != rpcParams.Receive.SenderClientId) return;

            s.Seq++;
            s.Phase = HarpoonPhase.Stuck;
            s.Hold = hold;
            s.AnchorId = anchorId;
            s.TargetId = targetId;
            s.StuckPosition = position;
            s.StuckRotation = rotation;
            bool reelsBack = hold == HarpoonHold.Object && Server_ApplyLethalHit(ref s);
            Server_Write(s);
            if (!reelsBack) return;
            _recallSeq = s.Seq;
            _recallAt = Now + RecallDelaySeconds;
        }

        /// <summary>
        /// A creature that dies from the harpoon turns into its carcass right here; the harpoon moves over to the
        /// carcass at the same world pose (the shooter's prediction blends over). Returns true if the creature
        /// survived the hit and the harpoon should reel back by itself.
        /// </summary>
        private bool Server_ApplyLethalHit(ref HarpoonShotState s)
        {
            NetworkObject victim = ResolveObject(s);
            if (victim == null || !victim.TryGetComponent(out IHarpoonLethal lethal)) return false;

            Transform from = victim.transform;
            Vector3 position = from.TransformPoint(s.StuckPosition);
            Quaternion rotation = from.rotation * s.StuckRotation;
            HarpoonHitResult result = lethal.Server_TakeHarpoonHit(position + rotation * Vector3.forward * _tipLength);
            NetworkObject body = result.Body;
            if (body == null || !body.IsSpawned) return result.ReelsBack;

            s.TargetId = body.NetworkObjectId;
            s.StuckPosition = body.transform.InverseTransformPoint(position);
            s.StuckRotation = Quaternion.Inverse(body.transform.rotation) * rotation;
            return false;
        }

        [Rpc(SendTo.Server, InvokePermission = RpcInvokePermission.Everyone)]
        private void ReelRpc(Vector3 from, double reelTime, bool drags, RpcParams rpcParams = default)
        {
            ulong sender = rpcParams.Receive.SenderClientId;
            HarpoonShotState s = _shot.Value;
            if (s.Phase != HarpoonPhase.Flying && s.Phase != HarpoonPhase.Stuck) return;
            bool allowed = _operator.Value == sender || (s.Phase == HarpoonPhase.Flying && s.Shooter == sender);
            if (!allowed) return;

            // A held player who just died: the harpoon is in the corpse already, whatever the operator saw.
            Server_TryMoveOntoCorpse(ref s);
            double now = Now;
            s.Seq++;
            s.Phase = HarpoonPhase.Reeling;
            s.ReelTime = Math.Clamp(reelTime, now - 1d, now);
            s.ReelFrom = from;
            // The server decides what comes along: the operator may not have seen a death or a swap yet.
            s.Drags = ResolveTarget(s) is { CanBeDragged: true };
            if (s.Drags != drags && DevBuild.IsEnabled)
                Debug.Log($"[{nameof(HarpoonLauncherMount)}] Reel by client {sender}: drags {s.Drags} (client thought {drags}).", this);
            Server_Write(s);
        }
    }
}
