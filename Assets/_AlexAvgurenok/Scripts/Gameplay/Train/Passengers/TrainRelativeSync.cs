using Unity.Scripting.LifecycleManagement;
using Avgurenok.API;
using Avgurenok.Gameplay;
using System;
using System.Collections.Generic;
using Unity.Netcode;
using Unity.Netcode.Components;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.PlayerLoop;

/// <summary>
/// Syncs position/rotation in TRAIN-CAR-ANCHOR-local space instead of world space, eliminating
/// jitter caused by anchor offset desync between clients. NT keeps running while on the train —
/// observers simply overwrite its output every LateUpdate — and is only disabled while another
/// system owns the transform (held in a hand, worn on a head).
/// AttachToTrain / DetachFromTrain are called from HeldItemController and TrainBoardingZone.
///
/// Anchors: cars move independently and TrainAuthority.transform is a stationary root, so every
/// synced pose is local to the TrainCarAnchor (car body or coupling gap) the item rests on.
/// CurrentAnchorId travels as one byte; TrainAnchorRegistry resolves it identically on every machine.
///
/// Transition rule: NGO applies NetworkVariables sorted by backing-field NAME, not write order — here that is
/// CurrentAnchorId → IsRelativeToTrain → TrainLocal*. So no transition handler may read a
/// network value: they stash the last rendered WORLD pose instead, and LateUpdate re-expresses
/// it against the confirmed anchor. Continuity then holds whatever the delivery order is.
/// </summary>
[DefaultExecutionOrder(100)]
[RequireComponent(typeof(NetworkObject))]
[RequireComponent(typeof(NetworkTransform))]
[RequireComponent(typeof(NetworkRigidbody))]
[RequireComponent(typeof(Rigidbody))]
public class TrainRelativeSync : NetworkBehaviour
{
    [Header("References")]
    [Tooltip("Registry resolving anchor IDs to Transforms. Assign in Inspector or resolved via parent lookup.")]
    [SerializeField] private TrainAnchorRegistry _anchorRegistry;

    [Header("Observer Smoothing — On Train")]
    [Tooltip("Exponential smoothing speed in anchor-local space. 25–35 at 80 tick rate.")]
    [SerializeField] private float _onTrainSmoothSpeed = 30f;

    [Header("Observer Transition — Disembark Blend")]
    [Tooltip("Seconds to blend from last on-train visual toward NT output while its buffer ages out.")]
    [SerializeField] private float _disembarkBlendDuration = 0.35f;

    [Header("Rigidbody Settle on Train")]
    [Tooltip("Speed (m/s) below which item is considered at rest and goes kinematic.")]
    [SerializeField] private float _settleSpeedThreshold = 0.08f;

    [Tooltip("Seconds below settle threshold before going kinematic. 0.15 is a good default.")]
    [SerializeField] private float _settleDuration = 0.15f;

    [Header("Rigidbody Settle on Train")]
    [Tooltip("Interpolation restored when the body goes dynamic again. Interpolate — Extrapolate " +
             "is wrong here, see NotifyReleased.")]
    [SerializeField] private RigidbodyInterpolation _dynamicInterpolation = RigidbodyInterpolation.Interpolate;

    [Tooltip("Send rate for a settled (pinned) item, Hz. Its pose is constant, but observers " +
         "converge only while values keep arriving — this is error correction, not data. " +
         "0 = every frame.")]
    [SerializeField] private float _settledSendRate = 5f;

    private float _settledSendTimer;

    public NetworkVariable<bool> IsRelativeToTrain { get; } = new(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Owner
    );

    /// <summary>Which TrainCarAnchor this item's local space is measured against. See class doc.</summary>
    public NetworkVariable<byte> CurrentAnchorId { get; } = new(
        TrainAnchorRegistry.NoAnchor,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Owner
    );

    public NetworkVariable<Vector3> TrainLocalPosition { get; } = new(
        Vector3.zero,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Owner
    );

    public NetworkVariable<Quaternion> TrainLocalRotation { get; } = new(
        Quaternion.identity,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Owner
    );

    private NetworkTransform _networkTransform;
    private Rigidbody _rigidbody;
    private NetworkObject _networkObject;

    // Current anchor Transform (resolved from CurrentAnchorId via the registry) — null
    // whenever IsRelativeToTrain is false, on both owner and observers.
    private Transform _anchor;

    // Anchor delta tracking (FixedUpdate, owner — used before item settles).
    private Vector3 _prevAnchorWorldPos;
    private Vector3 _prevAnchorShift; // WorldOrigin.TotalShift when _prevAnchorWorldPos was measured
    private Quaternion _prevAnchorWorldRot;

    // Every write records the world frame it was measured in.
    private Vector3 PrevAnchorWorldPos
    {
        set { _prevAnchorWorldPos = value; _prevAnchorShift = WorldOrigin.TotalShift; }
    }

    // A world rebase moved item and car together: bring the old anchor pose into the current frame. A train
    // teleport (skip) is not a rebase and still carries the item.
    private void CatchUpPrevAnchorShift()
    {
        _prevAnchorWorldPos += WorldOrigin.TotalShift - _prevAnchorShift;
        _prevAnchorShift = WorldOrigin.TotalShift;
    }

    // Anchor the _prevAnchorWorld* pair was measured on. A new owner or a re-resolved anchor starts with a stale or
    // zero pair: a zero quaternion threw "Rotation quaternions must be unit length" and the position delta teleported
    // the item by the car's whole world position (IRON-MAW-19, at station arrivals).
    private Transform _prevAnchorFor;

    // Observer: smooth interpolation. Holds ANCHOR-LOCAL values while on train, WORLD values
    // while held off-train (TickHeldOffTrain) — the mode variable says which.
    private Vector3 _smoothedLocalPosition;
    private Quaternion _smoothedLocalRotation;

    // Observer: deferred re-seed for board / anchor-hop. See class doc "Transition rule".
    private bool _needsSeed;
    private Vector3 _pendingSeedWorldPosition;
    private Quaternion _pendingSeedWorldRotation;

    // Observer: disembark blend state.
    private float _disembarkTimer;
    private Vector3 _disembarkStartPosition;
    private Quaternion _disembarkStartRotation;

    // Owner: settle state — once stopped, item goes kinematic and is pinned via LateUpdate.
    private float _settleTimer;
    private bool _isSettled;
    private Vector3 _settledLocalPos;
    private Quaternion _settledLocalRot;

    // True while held by a player — pauses settled position pinning without clearing _isSettled.
    private bool _isHeld;

    // True while the object is worn on a player's head — its transform is owned by Unity
    // parenting, so BOTH the owner and observer paths here must fully stand down.
    private bool _isWorn;

    // True while HeldItemBase has put the whole item to sleep — see SuspendForDormancy.
    private bool _suspendedForDormancy;

    // Owner, dynamic item on the train: car-space render pose, see RenderPoseWindow.
    private bool _hasPrevStepPose;
    private Vector3 _prevStepLocalPos;
    private Quaternion _prevStepLocalRot;
    private Vector3 _renderLocalPos;
    private Quaternion _renderLocalRot;
    private bool _renderPoseQueued;
    private bool _renderPoseApplied;
    private Vector3 _bodyPosBeforeRender;
    private Quaternion _bodyRotBeforeRender;

    private HeldItemBase _heldItem; // Null if the object is never held.

    private readonly Lazy<IRuntimeRegistry> _runtimeRegistry =
        new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
    private IDisposable _subscribe = null;

    // Cached alongside _anchorRegistry (same lifetime, same subscription) — used only by
    // Settle() to re-resolve which anchor an item actually landed on.
    private TrainAuthority _trainAuthority;

    // Config-agnostic authority check — identical to IsOwner in owner-authoritative mode.
    private bool CanCommitTransform => _networkTransform.IsServerAuthoritative() ? IsServer : IsOwner;

    public override void OnNetworkSpawn()
    {
        _networkTransform = GetComponent<NetworkTransform>();
        _rigidbody = GetComponent<Rigidbody>();
        _networkObject = GetComponent<NetworkObject>();
        _heldItem = GetComponent<HeldItemBase>();

        _subscribe = _runtimeRegistry.Value.Slot<TrainAnchorRegistry>().Bind(registry =>
        {
            Attach(registry);
            return () => Detach(registry);
        });
        void Attach(TrainAnchorRegistry registry)
        {
            _anchorRegistry = registry;
            _trainAuthority = registry.GetComponentInParent<TrainAuthority>();

            // The registry may arrive after a failed resolve below; without this retry the
            // observer stays stuck with _anchor == null.
            if (_anchor == null && IsRelativeToTrain.Value)
                _anchor = ResolveAnchor(CurrentAnchorId.Value);
        }
        void Detach(TrainAnchorRegistry registry)
        {
            if (_anchorRegistry != registry) return;
            _anchorRegistry = null;
            _trainAuthority = null;
        }

        _networkObject.AutoObjectParentSync = false;

        // Spawn payload delivers every variable at once, so reading them here is safe —
        // unlike the runtime transitions below, which must never read network state.
        _smoothedLocalPosition = IsRelativeToTrain.Value
            ? TrainLocalPosition.Value
            : WorldOrigin.FromShared(TrainLocalPosition.Value);
        _smoothedLocalRotation = TrainLocalRotation.Value;

        IsRelativeToTrain.OnValueChanged += OnRelativeModeChanged;
        CurrentAnchorId.OnValueChanged += OnAnchorIdChanged;
        if (_heldItem != null)
            _heldItem.IsHeld.OnValueChanged += OnHeldChanged;

        if (IsRelativeToTrain.Value)
            _anchor = ResolveAnchor(CurrentAnchorId.Value);

        RefreshNetworkTransformEnabled();
    }

    public override void OnNetworkDespawn()
    {
        IsRelativeToTrain.OnValueChanged -= OnRelativeModeChanged;
        CurrentAnchorId.OnValueChanged -= OnAnchorIdChanged;
        if (_heldItem != null)
            _heldItem.IsHeld.OnValueChanged -= OnHeldChanged;
        _subscribe?.Dispose();
        _subscribe = null;
    }

    /// <summary>
    /// From here on we are an observer, but _smoothedLocal* was never maintained while we were
    /// the writer. Rebase it onto the pose actually on screen, or the first TickOnTrain lerps in
    /// from a stale number. _anchor is deliberately KEPT — observers need it.
    /// </summary>
    public override void OnLostOwnership()
    {
        _isSettled = false;
        _isHeld = false;
        _settleTimer = 0f;
        _prevAnchorFor = null; // the pair goes stale while we only observe; reseed if ownership comes back
        RebaseSmoothingToCurrentTransform();
    }

    /// <summary>Car anchor this item currently rides, on owner and observers; null off the train.</summary>
    public Transform RidingAnchor => IsRelativeToTrain.Value ? _anchor : null;

    private Transform ResolveAnchor(byte anchorId) => _anchorRegistry != null ? _anchorRegistry.Resolve(anchorId) : null;

    private void FixedUpdate()
    {
        if (_isWorn)
        {
            _prevAnchorFor = null;
            return;
        }
        if (!IsOwner || !IsRelativeToTrain.Value || _anchor == null)
        {
            _prevAnchorFor = null; // off the car or not ours: the pair stops tracking it
            return;
        }

        if (_prevAnchorFor != _anchor)
        {
            PrevAnchorWorldPos =_anchor.position;
            _prevAnchorWorldRot = _anchor.rotation;
            _prevAnchorFor = _anchor;
            _hasPrevStepPose = false;
        }

        if (_isSettled)
        {
            // _isSettled checked first — NetworkRigidbody (order 0) may reset isKinematic.
            if (!_rigidbody.isKinematic)
            {
                _rigidbody.linearVelocity = Vector3.zero;
                _rigidbody.angularVelocity = Vector3.zero;
                _rigidbody.isKinematic = true;
                _rigidbody.interpolation = RigidbodyInterpolation.None;
                _rigidbody.constraints = RigidbodyConstraints.FreezeAll;
            }

            if (!_isHeld)
            {
                // Pin rb.position to keep item inside trigger zone; LateUpdate handles exact render pos.
                _rigidbody.position = _anchor.TransformPoint(_settledLocalPos);
                _rigidbody.rotation = _anchor.rotation * _settledLocalRot;
            }

            PrevAnchorWorldPos =_anchor.position;
            _prevAnchorWorldRot = _anchor.rotation;
        }
        else if (!_rigidbody.isKinematic)
        {
            // Dynamic item (falling / bouncing before settle). The anchor-space render pose replaces Rigidbody
            // interpolation, which smooths in world space, trails the car and writes the transform itself.
            if (_rigidbody.interpolation != RigidbodyInterpolation.None)
                _rigidbody.interpolation = RigidbodyInterpolation.None;

            StepLocalPose(out _prevStepLocalPos, out _prevStepLocalRot);
            _hasPrevStepPose = true;
            ApplyAnchorDeltaToRigidbody();
            CheckSettle();
        }
        else
        {
            // Held (kinematic from Equip) — keep prev pos fresh for first post-drop delta.
            PrevAnchorWorldPos =_anchor.position;
            _prevAnchorWorldRot = _anchor.rotation;
        }
    }

    /// <summary>
    /// Owner-only. Pins the item where it is right now (kinematic in its car's frame) without waiting for it to come to
    /// rest: for bodies that can't stand on their own (a frozen statue). Detaches if no car is under it.
    /// </summary>
    public void Owner_SettleNow()
    {
        if (!IsOwner || !IsSpawned || !IsRelativeToTrain.Value || _anchor == null || _isHeld) return;
        Settle();
    }

    private void CheckSettle()
    {
        bool nearRest =
            _rigidbody.linearVelocity.sqrMagnitude < _settleSpeedThreshold * _settleSpeedThreshold &&
            _rigidbody.angularVelocity.sqrMagnitude < _settleSpeedThreshold * _settleSpeedThreshold;

        if (nearRest)
        {
            _settleTimer += Time.fixedDeltaTime;
            if (_settleTimer >= _settleDuration)
                Settle();
        }
        else
        {
            _settleTimer = 0f;
        }
    }

    /// <summary>
    /// Decide train-relative vs world-space based on where the item ACTUALLY landed, and
    /// re-resolve the BEST anchor for that landing spot — a thrown item can drift from the
    /// car it was thrown from into the coupling gap or the neighboring car before it settles,
    /// so the anchor it settles onto isn't necessarily the one it was attached to mid-flight.
    /// </summary>
    private void Settle()
    {
        // Body pose, not transform: this step's anchor carry has moved the body, but the transform only
        // catches up after the simulation. Pinning the transform pose put the item one frame of train
        // travel behind, i.e. inside the wall it rested against.
        Vector3 restPosition = _rigidbody.position;
        Quaternion restRotation = _rigidbody.rotation;

        TrainCarAnchor landedAnchor = _trainAuthority != null
            ? _trainAuthority.ResolveBestAnchorAt(restPosition)
            : null;

        if (landedAnchor == null)
        {
            DetachFromTrain();
            return;
        }

        if (landedAnchor.transform != _anchor)
            SwitchAnchor(landedAnchor);

        // Zero velocities before setting isKinematic — Unity throws on kinematic bodies.
        _rigidbody.linearVelocity = Vector3.zero;
        _rigidbody.angularVelocity = Vector3.zero;
        _rigidbody.isKinematic = true;
        _rigidbody.collisionDetectionMode = CollisionDetectionMode.Discrete;
        _rigidbody.interpolation = RigidbodyInterpolation.None; // Required.
        _rigidbody.constraints = RigidbodyConstraints.FreezeAll;

        _settledLocalPos = _anchor.InverseTransformPoint(restPosition);
        _settledLocalRot = Quaternion.Inverse(_anchor.rotation) * restRotation;

        _isSettled = true;

        // Broadcast the settled pose in the SAME frame the anchor id changed, so observers
        // never spend a tick composing a fresh anchor against a stale local offset.
        TrainLocalPosition.Value = _settledLocalPos;
        TrainLocalRotation.Value = _settledLocalRot;
        _settledSendTimer = _settledSendRate > 0f ? 1f / _settledSendRate : 0f;
    }

    private void LateUpdate()
    {
        if (_isWorn || !IsSpawned) return;
        if (IsOwner)
        {
            if (HeldByAnyone)
            {
                if (IsRelativeToTrain.Value && _anchor != null)
                    BroadcastLocalTransform();
                else
                    BroadcastWorldTransform(); // Held off the train.
            }
            else if (IsRelativeToTrain.Value && _anchor != null && IsSpawned)
            {
                if (_isSettled)
                {
                    transform.position = _anchor.TransformPoint(_settledLocalPos);
                    transform.rotation = _anchor.rotation * _settledLocalRot;

                    // The pose is constant, but the stream is what pulls observers out of accumulated
                    // smoothing error. Throttle it, never silence it.
                    if (_settledSendRate > 0f)
                    {
                        _settledSendTimer -= Time.deltaTime;
                        if (_settledSendTimer > 0f) return;
                        _settledSendTimer = 1f / _settledSendRate;
                    }
                }
                else if (!_rigidbody.isKinematic)
                {
                    // The transform trails the car here (see RenderPoseWindow), so it must not feed observers either.
                    UpdateRenderPose();
                    TrainLocalPosition.Value = _renderLocalPos;
                    TrainLocalRotation.Value = _renderLocalRot;
                    return;
                }

                BroadcastLocalTransform();
            }
            return;
        }

        if (IsRelativeToTrain.Value)
            TickOnTrain();
        else if (HeldByAnyone)
            TickHeldOffTrain();
        else if (_disembarkTimer > 0f)
            TickDisembarkBlend();
    }

    private void BroadcastWorldTransform()
    {
        // World mode travels in the shared (unshifted) frame: a floating-origin rebase never changes it.
        TrainLocalPosition.Value = WorldOrigin.ToShared(transform.position);
        TrainLocalRotation.Value = transform.rotation;
    }

    private void TickHeldOffTrain()
    {
        // World mode: _smoothed* is this machine's world pose. A rebase or teleport snaps instead of lerping across it.
        Vector3 target = WorldOrigin.FromShared(TrainLocalPosition.Value);
        if (WorldOrigin.IsJump(target - _smoothedLocalPosition)) _smoothedLocalPosition = target;
        float t = 1f - Mathf.Exp(-_onTrainSmoothSpeed * Time.deltaTime);
        _smoothedLocalPosition = Vector3.Lerp(_smoothedLocalPosition, target, t);
        _smoothedLocalRotation = Quaternion.Slerp(_smoothedLocalRotation, TrainLocalRotation.Value, t);
        transform.position = _smoothedLocalPosition;
        transform.rotation = _smoothedLocalRotation;
    }

    /// <summary>Switches the object to train-relative mode, anchored to a specific car/coupling. Called from HeldItemController or TrainBoardingZone.</summary>
    public void AttachToTrain(TrainCarAnchor anchor)
    {
        if (!IsOwner || !IsSpawned || anchor == null) return;
        if (_isSettled && _anchor == anchor.transform) return;

        SwitchAnchor(anchor);
        _settleTimer = 0f;
        _isSettled = false;
        IsRelativeToTrain.Value = true;

        RefreshNetworkTransformEnabled();
        BroadcastLocalTransform();
    }

    /// <summary>Returns the object to world-space NT sync. Called from HeldItemController or TrainBoardingZone.</summary>
    public void DetachFromTrain()
    {
        if (!IsOwner || !IsSpawned) return;

        if (_isSettled)
        {
            if (!_isHeld)
            {
                _rigidbody.constraints = RigidbodyConstraints.None;
                _rigidbody.isKinematic = false;
                _rigidbody.interpolation = _dynamicInterpolation; // Settle() turned it off.

                // Use the prefab-authored mode, same as HeldItemBase.Unequip (the other exit to a free
                // world body), so both paths agree. Fallback for objects without HeldItemBase.
                _rigidbody.collisionDetectionMode = _heldItem != null
                    ? _heldItem.AuthoredCollisionMode
                    : CollisionDetectionMode.ContinuousDynamic;
            }
            _settledLocalPos = Vector3.zero;
            _settledLocalRot = Quaternion.identity;
            _isSettled = false;
        }
        else if (!_rigidbody.isKinematic && CanCommitTransform)
        {
            // Riding turned it off for the car-space render pose; a free world body smooths the usual way.
            _rigidbody.interpolation = _dynamicInterpolation;
        }

        _settleTimer = 0f;
        _hasPrevStepPose = false;
        _anchor = null;

        BroadcastWorldTransform();
        IsRelativeToTrain.Value = false;
        CurrentAnchorId.Value = TrainAnchorRegistry.NoAnchor;

        RefreshNetworkTransformEnabled();

        // A resting item produces no deltas, so a bad observer pose here would never be corrected.
        // One reliable teleport prevents that.
        Owner_TeleportNetworkTransform();
    }

    /// <summary>Injects the anchor registry when the train is spawned at runtime.</summary>
    public void SetAnchorRegistry(TrainAnchorRegistry registry) => _anchorRegistry = registry;

    /// <summary>
    /// Dormant items need no pose work; disabling removes FixedUpdate/LateUpdate from Unity's lists
    /// (~1800 world items). The flag matters more than enabled: OnValueChanged delegates still fire
    /// on a disabled component and would otherwise re-enable NT on a sleeping item.
    /// See HeldItemBase.Dormancy.cs.
    /// </summary>
    public void SuspendForDormancy(bool suspended)
    {
        _suspendedForDormancy = suspended;
        enabled = !suspended;

        // On wake NT may still need to stay off for our own reasons (held, riding), so recompute.
        if (!suspended) RefreshNetworkTransformEnabled();
    }

    /// <summary>
    /// Owner writes the current world pose into the TrainLocal* variables, which already hold world
    /// values in world mode. No separate rest-pose variables: on ~1800 items they'd bloat the scene
    /// spawn payload paid by every joining player.
    /// </summary>
    public void CommitWorldRestPose()
    {
        if (!IsOwner || !IsSpawned) return;
        BroadcastWorldTransform();
    }

    /// <summary>
    /// Reads the replicated world rest pose. False if the item is attached to the train, where
    /// the pose is car-relative.
    /// </summary>
    public bool TryGetReplicatedWorldRestPose(out Vector3 position, out Quaternion rotation)
    {
        if (IsRelativeToTrain.Value)
        {
            position = transform.position;
            rotation = transform.rotation;
            return false;
        }

        position = WorldOrigin.FromShared(TrainLocalPosition.Value);
        rotation = TrainLocalRotation.Value;
        return true;
    }

    /// <summary>
    /// Called by HeldItemController on equip — pauses position pinning so HeldItemBase
    /// can drive the transform freely without _isSettled being cleared.
    /// </summary>
    public void NotifyHeld()
    {
        _isHeld = true;
        RefreshNetworkTransformEnabled();
    }

    /// <summary>
    /// Called by Hat on EVERY client when the hat goes on/off a head. Unlike NotifyHeld (owner
    /// only, transform still broadcast), a worn item is parented locally on every machine — so
    /// the observer reconstruction here would fight that parenting every LateUpdate.
    /// </summary>
    public void NotifyWorn(bool worn)
    {
        bool wasWorn = _isWorn;
        _isWorn = worn;

        // Coming off a head: the smoothing buffer still holds whatever local pose the item had
        // BEFORE it was worn. Rebase it onto where the hat actually is, or observers see it fly
        // from the head to a stale point before the first fresh state lands.
        if (wasWorn && !worn && !IsOwner)
            RebaseSmoothingToCurrentTransform();

        RefreshNetworkTransformEnabled();
    }

    private void RebaseSmoothingToCurrentTransform()
    {
        bool onTrain = IsRelativeToTrain.Value && _anchor != null;

        _smoothedLocalPosition = onTrain
            ? _anchor.InverseTransformPoint(transform.position)
            : transform.position;
        _smoothedLocalRotation = onTrain
            ? Quaternion.Inverse(_anchor.rotation) * transform.rotation
            : transform.rotation;
    }

    /// <summary>
    /// Called by HeldItemController on drop — clears settled state so the item
    /// falls freely and re-settles at its new position. _isHeld is also cleared.
    /// </summary>
    public void NotifyReleased()
    {
        _isHeld = false;
        // Clear settled state — otherwise LateUpdate would immediately snap the item
        // back to the old _settledLocalPos before physics has a chance to move it.
        _isSettled = false;
        _settleTimer = 0f;

        // PrepareRigidbodyForHold() and Settle() force interpolation off; restore it on authority only,
        // since NetworkRigidbody keeps observers at None so NT owns the smoothing. On the train the
        // anchor-space render pose does the smoothing instead.
        bool riding = IsRelativeToTrain.Value && _anchor != null;
        if (CanCommitTransform)
            _rigidbody.interpolation = riding ? RigidbodyInterpolation.None : _dynamicInterpolation;

        // The drop pose was placed against the car's current pose; carry from there, not from the last
        // physics step, or a frame without a step adds one frame of travel twice.
        if (riding)
        {
            PrevAnchorWorldPos =_anchor.position;
            _prevAnchorWorldRot = _anchor.rotation;
        }
        _hasPrevStepPose = false;

        RefreshNetworkTransformEnabled();
    }

    /// <summary>
    /// Re-points _anchor without any world-space jump: TrainLocalPosition is always
    /// recomputed fresh against whatever _anchor currently is (see BroadcastLocalTransform),
    /// so switching the reference frame here never moves the item — only the NUMBERS
    /// describing where it sits change, not its actual world position.
    /// </summary>
    private void SwitchAnchor(TrainCarAnchor anchor)
    {
        _anchor = anchor.transform;
        PrevAnchorWorldPos =_anchor.position;
        _prevAnchorWorldRot = _anchor.rotation;
        _prevAnchorFor = _anchor;
        _hasPrevStepPose = false; // step poses were measured against the old anchor

        if (IsSpawned) CurrentAnchorId.Value = anchor.AnchorId;
    }

    /// <summary>Body pose relative to the car pose the last physics step used (_prevAnchorWorld*).</summary>
    private void StepLocalPose(out Vector3 position, out Quaternion rotation)
    {
        CatchUpPrevAnchorShift();
        Quaternion inverse = Quaternion.Inverse(_prevAnchorWorldRot);
        Vector3 scale = _anchor.lossyScale;
        position = Vector3.Scale(inverse * (_rigidbody.position - _prevAnchorWorldPos),
            new Vector3(1f / scale.x, 1f / scale.y, 1f / scale.z));
        rotation = inverse * _rigidbody.rotation;
    }

    /// <summary>
    /// Owner, dynamic item on the train: interpolates the last two step poses in car space, the way Rigidbody
    /// interpolation does in world space, and queues the result to be composed with the car's current pose.
    /// </summary>
    private void UpdateRenderPose()
    {
        StepLocalPose(out Vector3 position, out Quaternion rotation);
        if (!_hasPrevStepPose)
        {
            _prevStepLocalPos = position;
            _prevStepLocalRot = rotation;
            _hasPrevStepPose = true;
        }

        float alpha = Mathf.Clamp01((float)(Time.timeAsDouble - Time.fixedTimeAsDouble) / Time.fixedDeltaTime);
        _renderLocalPos = Vector3.Lerp(_prevStepLocalPos, position, alpha);
        _renderLocalRot = Quaternion.Slerp(_prevStepLocalRot, rotation, alpha);
        RenderPoseWindow.Enqueue(this);
    }

    /// <summary>
    /// A dynamic body moves only on physics steps while the car moves every frame, so its transform trails the car
    /// by up to a step of travel (0.5 m at 25 m/s) and flickers. The car-space render pose lives in the transform
    /// only while the frame renders: written after every LateUpdate, put back to the body pose at the very start
    /// of the next frame, before input, FixedUpdate or any SyncTransforms. A leftover write would reach PhysX as a
    /// teleport (autoSyncTransforms is off) and the next anchor carry would add the car's travel twice.
    /// Both points are player loop systems: Application.onBeforeRender fires too early in this Unity version.
    /// </summary>
    [NoAutoStaticsCleanup]
    private static class RenderPoseWindow
    {
        private struct ApplyMarker { }
        private struct RestoreMarker { }

        private static readonly List<TrainRelativeSync> Queued = new();
        private static bool _installed;
        private static int _lastEnqueueFrame = -1;
        private static int _lastApplyFrame = -1;
        private static int _lastRestoreFrame = -1;

        public static void Enqueue(TrainRelativeSync item)
        {
            // Anything that rebuilds the player loop from an older copy drops our systems; heal before render
            // poses pile up in transforms the next SyncTransforms would push into PhysX.
            int frame = Time.frameCount;
            bool restoreLost = _lastRestoreFrame < _lastApplyFrame && frame > _lastApplyFrame;
            bool applyLost = _lastApplyFrame < _lastEnqueueFrame && frame > _lastEnqueueFrame;
            if (restoreLost || applyLost)
            {
                Restore();
                _installed = false;
            }

            Install();
            _lastEnqueueFrame = frame;
            if (item._renderPoseQueued) return;
            item._renderPoseQueued = true;
            Queued.Add(item);
        }

        private static void Apply()
        {
            _lastApplyFrame = Time.frameCount;
            foreach (TrainRelativeSync item in Queued)
            {
                if (item == null || item._renderPoseApplied || item._anchor == null) continue;

                Transform t = item.transform;
                item._bodyPosBeforeRender = t.position;
                item._bodyRotBeforeRender = t.rotation;
                t.SetPositionAndRotation(item._anchor.TransformPoint(item._renderLocalPos),
                    item._anchor.rotation * item._renderLocalRot);
                item._renderPoseApplied = true;
            }
        }

        private static void Restore()
        {
            _lastRestoreFrame = Time.frameCount;
            foreach (TrainRelativeSync item in Queued)
            {
                if (item == null) continue;
                if (item._renderPoseApplied)
                    item.transform.SetPositionAndRotation(item._bodyPosBeforeRender, item._bodyRotBeforeRender);
                item._renderPoseApplied = false;
                item._renderPoseQueued = false;
            }
            Queued.Clear();
        }

        // Re-inserted by marker type, like UniTask does: survives domain reloads without stacking copies.
        private static void Install()
        {
            if (_installed) return;
            _installed = true;

            PlayerLoopSystem loop = PlayerLoop.GetCurrentPlayerLoop();
            for (int i = 0; i < loop.subSystemList.Length; i++)
            {
                Type phase = loop.subSystemList[i].type;
                if (phase != typeof(Initialization) && phase != typeof(PreLateUpdate)) continue;

                var systems = new List<PlayerLoopSystem>(loop.subSystemList[i].subSystemList);
                systems.RemoveAll(s => s.type == typeof(RestoreMarker) || s.type == typeof(ApplyMarker));
                if (phase == typeof(Initialization))
                {
                    systems.Add(new PlayerLoopSystem { type = typeof(RestoreMarker), updateDelegate = Restore });
                }
                else
                {
                    int lateUpdate = systems.FindIndex(s => s.type == typeof(PreLateUpdate.ScriptRunBehaviourLateUpdate));
                    systems.Insert(lateUpdate + 1, new PlayerLoopSystem { type = typeof(ApplyMarker), updateDelegate = Apply });
                }
                loop.subSystemList[i].subSystemList = systems.ToArray();
            }
            PlayerLoop.SetPlayerLoop(loop);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            Queued.Clear();
            _installed = false;
            _lastEnqueueFrame = -1;
            _lastApplyFrame = -1;
            _lastRestoreFrame = -1;
        }
    }

    private void BroadcastLocalTransform()
    {
        TrainLocalPosition.Value = _anchor.InverseTransformPoint(transform.position);
        TrainLocalRotation.Value = Quaternion.Inverse(_anchor.rotation) * transform.rotation;
    }

    private void ApplyAnchorDeltaToRigidbody()
    {
        Vector3 anchorPos = _anchor.position;
        Quaternion anchorRot = _anchor.rotation;

        CatchUpPrevAnchorShift();
        Vector3 posDelta = anchorPos - _prevAnchorWorldPos;
        Quaternion rotDelta = Quaternion.Normalize(anchorRot * Quaternion.Inverse(_prevAnchorWorldRot));

        Vector3 rotContribution =
            (_prevAnchorWorldPos + rotDelta * (_rigidbody.position - _prevAnchorWorldPos))
            - _rigidbody.position;

        // Teleport, like the car itself (a zero-velocity transform sync). With MovePosition the solver let items
        // thrown at a wall of a moving train keep creeping into it instead of pushing them back out.
        Vector3 carried = _rigidbody.position + posDelta + rotContribution;
        // The whole body turns with the car, velocities included: otherwise an item in flight keeps its world
        // heading and course while the car turns under it, and in a curve it spins and veers inside the car.
        // Normalized: float drift from chaining deltas every step over an hour-long run trips Unity's unit-length check.
        Quaternion turned = Quaternion.Normalize(rotDelta * _rigidbody.rotation);
        _rigidbody.position = carried;
        _rigidbody.rotation = turned;
        _rigidbody.linearVelocity = rotDelta * _rigidbody.linearVelocity;
        _rigidbody.angularVelocity = rotDelta * _rigidbody.angularVelocity;
        // RenderPoseWindow's restore leaves the transform dirty with the pre-carry pose, and the sync before the
        // step would push it back over the body: the item would stop riding and fall off the train.
        transform.SetPositionAndRotation(carried, turned);

        PrevAnchorWorldPos =anchorPos;
        _prevAnchorWorldRot = anchorRot;
    }

    private void TickOnTrain()
    {
        if (_anchor == null)
        {
            // Registry not ready yet — leave NT's world pose showing instead of freezing.
            _anchor = ResolveAnchor(CurrentAnchorId.Value);
            if (_anchor == null) return;
        }

        if (_needsSeed) SeedAgainstCurrentAnchor();

        float t = 1f - Mathf.Exp(-_onTrainSmoothSpeed * Time.deltaTime);

        _smoothedLocalPosition = Vector3.Lerp(
            _smoothedLocalPosition, TrainLocalPosition.Value, t);
        _smoothedLocalRotation = Quaternion.Slerp(
            _smoothedLocalRotation, TrainLocalRotation.Value, t);

        transform.position = _anchor.TransformPoint(_smoothedLocalPosition);
        transform.rotation = _anchor.rotation * _smoothedLocalRotation;
    }

    /// <summary>
    /// Re-expresses the stashed WORLD pose in the (now confirmed) anchor's local space. No
    /// teleport: this frame renders at the exact same world point as the last one, just
    /// measured against a different parent — which is what makes an anchor hop invisible.
    /// </summary>
    private void SeedAgainstCurrentAnchor()
    {
        _smoothedLocalPosition = _anchor.InverseTransformPoint(_pendingSeedWorldPosition);
        _smoothedLocalRotation = Quaternion.Inverse(_anchor.rotation) * _pendingSeedWorldRotation;
        _needsSeed = false;
    }

    private void TickDisembarkBlend()
    {
        _disembarkTimer -= Time.deltaTime;

        float progress = 1f - Mathf.Clamp01(_disembarkTimer / _disembarkBlendDuration);
        float t = Mathf.SmoothStep(0f, 1f, progress);

        // NT already outputs the current position (Update); blend from the last on-train point.
        transform.position = Vector3.Lerp(_disembarkStartPosition, transform.position, t);
        transform.rotation = Quaternion.Slerp(_disembarkStartRotation, transform.rotation, t);
    }

    /// <summary>
    /// Never reads TrainLocal* here: those apply after this callback (see class doc). The last
    /// rendered world pose is the only value guaranteed correct.
    /// </summary>
    private void OnRelativeModeChanged(bool _, bool isRelative)
    {
        if (IsOwner) return;

        if (isRelative)
        {
            if (_anchor == null) _anchor = ResolveAnchor(CurrentAnchorId.Value);
            StashSeedFromCurrentTransform(); // no-op if OnAnchorIdChanged already stashed
            _disembarkTimer = 0f;
        }
        else
        {
            _anchor = null;
            _needsSeed = false;

            if (HeldByAnyone)
            {
                // Buffer switches meaning here: anchor-local → world, see field doc.
                _smoothedLocalPosition = transform.position;
                _smoothedLocalRotation = transform.rotation;
            }
            else
            {
                _disembarkStartPosition = transform.position;
                _disembarkStartRotation = transform.rotation;
                _disembarkTimer = _disembarkBlendDuration;
            }
        }

        RefreshNetworkTransformEnabled();
    }

    /// <summary>
    /// Observer-side anchor switch: on board (old anchor null), mid-ride car↔coupling hop
    /// (old anchor valid), or detach (NoAnchor). Capturing the WORLD pose under the OLD anchor
    /// BEFORE re-pointing is what makes a hop seamless — the same world point is re-expressed
    /// against a different parent instead of misreading the old local offset in the new anchor's space.
    /// </summary>
    private void OnAnchorIdChanged(byte _, byte newAnchorId)
    {
        if (IsOwner) return;

        if (newAnchorId == TrainAnchorRegistry.NoAnchor)
        {
            _anchor = null;
            return;
        }

        if (_anchor != null)
        {
            _pendingSeedWorldPosition = _anchor.TransformPoint(_smoothedLocalPosition);
            _pendingSeedWorldRotation = _anchor.rotation * _smoothedLocalRotation;
            _needsSeed = true;
        }
        else
        {
            StashSeedFromCurrentTransform();
        }

        _anchor = ResolveAnchor(newAnchorId);
    }

    private void StashSeedFromCurrentTransform()
    {
        if (_needsSeed) return; // an older-anchor stash is strictly better — keep it

        _pendingSeedWorldPosition = transform.position;
        _pendingSeedWorldRotation = transform.rotation;
        _needsSeed = true;
    }

    private bool HeldByAnyone => _heldItem != null && _heldItem.IsHeld.Value;

    private void OnHeldChanged(bool _, bool isHeld)
    {
        // Held off-train: rebase the smoothing buffer to world space, or it pops for a frame.
        if (!IsOwner && !IsRelativeToTrain.Value && isHeld)
        {
            _smoothedLocalPosition = transform.position;
            _smoothedLocalRotation = transform.rotation;
        }
        RefreshNetworkTransformEnabled();
    }

    /// <summary>
    /// NT stands down whenever ANOTHER writer owns the transform: HeldItemBase parents the item
    /// to a hand, Hat parents it to a head, and TickOnTrain rebuilds the pose in anchor space
    /// while riding. Two writers on one transform is never "the later one wins" — it is a race.
    /// </summary>
    private void RefreshNetworkTransformEnabled()
    {
        // Dormancy is another writer (scene placement or a one-shot rest pose); only
        // HeldItemBase.WakeUp re-enables NT, via DormantNetworkTransform.Wake.
        if (_suspendedForDormancy) return;

        bool shouldRun = !_isWorn && !IsRelativeToTrain.Value && !HeldByAnyone && !(IsOwner && _isHeld);
        if (_networkTransform == null || shouldRun == _networkTransform.enabled) return;

        _networkTransform.enabled = shouldRun;
        if (shouldRun) Owner_TeleportNetworkTransform();
    }

    /// <summary>
    /// Coming back from a hand: observers buffered states they never consumed while NT was off,
    /// so their interpolator baseline is stale. A teleport state is ReliableSequenced and resets
    /// them with full-precision values instead of sliding in from wherever they left off.
    /// </summary>
    private void Owner_TeleportNetworkTransform()
    {
        if (!IsSpawned || !CanCommitTransform) return;
        _networkTransform.Teleport(transform.position, transform.rotation, transform.localScale);
    }
}