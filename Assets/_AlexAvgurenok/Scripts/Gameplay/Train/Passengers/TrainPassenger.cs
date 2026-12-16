using Avgurenok.Gameplay;
using System;
using Unity.Netcode;
using UnityEngine;

[DefaultExecutionOrder(50)]
public class TrainPassenger : NetworkBehaviour
{
    [Header("Train Sync")]
    [Tooltip("Position send interval while on train (sec). 0.05 = 20 Hz.")]
    [SerializeField] private float _sendInterval = 0.05f;

    /// <summary>True while the player is riding the train. Read by TrainPassengerProxy and HeldItemController.</summary>
    public NetworkVariable<bool> IsOnTrain { get; } = new(
        false,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Owner
    );

    /// <summary>
    /// Anchor (car body or coupling gap) currently ridden; LocalPositionOnTrain is relative to it.
    /// TrainAnchorRegistry.NoAnchor while IsOnTrain is false.
    /// </summary>
    public NetworkVariable<byte> CurrentAnchorId { get; } = new(
        TrainAnchorRegistry.NoAnchor,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Owner
    );

    /// <summary>Position in CurrentAnchorId's local space. Only meaningful when IsOnTrain == true.</summary>
    public NetworkVariable<Vector3> LocalPositionOnTrain { get; } = new(
        Vector3.zero,
        NetworkVariableReadPermission.Everyone,
        NetworkVariableWritePermission.Owner
    );

    private CharacterController _cc;
    private PlayerCameraController _camera; // owner only

    private TrainCarAnchor _anchor;
    private TrainAuthority _anchorTrain; // train of _anchor, cached on Board

    // Float slop for the feet-outside check; the volumes already keep riders' feet well inside.
    private const float ZoneExitSlack = 0.1f;
    private Vector3 _prevAnchorWorldPos;
    private Vector3 _prevAnchorShift; // WorldOrigin.TotalShift when _prevAnchorWorldPos was measured
    private Quaternion _prevAnchorWorldRot;

    [Header("Inherited Velocity")]
    [Tooltip("Anchor velocity sampling smoothing (sec). Damps jitter from the bogie damper.")]
    [SerializeField] private float _anchorVelocitySmoothTime = 0.12f;
    private Vector3 _anchorVelocity;
    private Vector3 _anchorVelocitySmoothing;

    private float _sendTimer;

    /// <summary>
    /// Car/coupling anchor currently ridden, or null. HeldItemSlots attaches held items to the same
    /// anchor; PlayerController uses it to decide whether to call ConsumeAnchorDelta().
    /// </summary>
    public TrainCarAnchor CurrentAnchor => _anchor;

    /// <summary>
    /// Fired on the owner the frame the player leaves the train. Payload = world velocity of the
    /// exact point they were standing on, so a dismount from a car on a curve inherits the arc too.
    /// </summary>
    public event Action<Vector3> OnDisembarked;

    /// <summary>
    /// Consumes this frame's anchor delta as a world-space move. Called synchronously by
    /// PlayerController.ApplyMove(), which applies it as a rigid carry before _cc.Move(), so there is no stale read.
    /// yawDegrees = how far the car turned; the view already turned with it (see ComputeAnchorDelta).
    /// Returns zero when not riding an anchor.
    /// </summary>
    public Vector3 ConsumeAnchorDelta(out float yawDegrees)
    {
        yawDegrees = 0f;
        if (_anchor == null) return Vector3.zero;
        return ComputeAnchorDelta(out yawDegrees);
    }

    /// <summary>
    /// Where a point riding rigidly with this player lands after this frame's carry: unchanged once the delta was
    /// consumed (PlayerController, order 100), else moved by the car's motion since the last carry. Lets owner code
    /// that runs before the carry (item Update) place world effects where the rider is drawn this frame.
    /// </summary>
    public Vector3 CarryPending(Vector3 worldPoint)
    {
        if (!IsOwner || _anchor == null) return worldPoint;
        Vector3 prevPos = _prevAnchorWorldPos + (WorldOrigin.TotalShift - _prevAnchorShift);
        Quaternion rotDelta = _anchor.transform.rotation * Quaternion.Inverse(_prevAnchorWorldRot);
        return _anchor.transform.position + rotDelta * (worldPoint - prevPos);
    }

    /// <summary>
    /// Whether worldPos is still inside any boarding zone of the current train, e.g. after a ladder
    /// moved the player directly. The train is resolved through the current anchor; false if none.
    /// </summary>
    public bool IsStillInsideCurrentTrainZones(Vector3 worldPos)
    {
        return _anchor != null && _anchorTrain != null && _anchorTrain.IsInsideAnyBoardingZone(worldPos);
    }

    public override void OnNetworkSpawn()
    {
        _cc = GetComponent<CharacterController>();
        if (IsOwner) _camera = PlayerComponentsContainer.Of(this).CameraController;
    }

    /// <summary>
    /// Owner: board the given anchor. Re-boarding the same anchor is ignored, since resetting
    /// _prevAnchorWorldPos/Rot mid-frame causes a one-frame stutter on a rotating anchor.
    /// </summary>
    public void Board(TrainCarAnchor anchor)
    {
        if (!IsOwner || anchor == null) return;
        if (_anchor == anchor) return;

        // Reset only when boarding from the ground: a car/coupling hop keeps velocity continuous,
        // and zeroing it would rob jumps off the coupling of momentum.
        if (_anchor == null)
        {
            _anchorVelocity = Vector3.zero;
            _anchorVelocitySmoothing = Vector3.zero;
        }

        _anchor = anchor;
        _anchorTrain = anchor.GetComponentInParent<TrainAuthority>();

        _prevAnchorWorldPos = anchor.transform.position;
        _prevAnchorShift = WorldOrigin.TotalShift;
        _prevAnchorWorldRot = anchor.transform.rotation;

        if (!IsSpawned) return;

        // Write CurrentAnchorId + LocalPositionOnTrain BEFORE IsOnTrain so observers receive
        // all three in the same tick and don't reconstruct against a stale/zero anchor.
        CurrentAnchorId.Value = anchor.AnchorId;
        LocalPositionOnTrain.Value = anchor.transform.InverseTransformPoint(transform.position);

        IsOnTrain.Value = true;
    }

    /// <summary>
    /// Called on the owner when the player has left ALL boarding zones on the train.
    /// TrainBoardingZone.HandlePassengerExit() is responsible for ensuring this is not
    /// called for inter-wagon transitions where the player is still inside another zone.
    /// </summary>
    public void Disembark()
    {
        if (!IsOwner) return;
        if (_anchor == null) return;

        _anchor = null;

        if (IsSpawned)
        {
            IsOnTrain.Value = false;
            CurrentAnchorId.Value = TrainAnchorRegistry.NoAnchor;
        }

        OnDisembarked?.Invoke(_anchorVelocity);
    }

    private void Update()
    {
        if (!IsOwner || _anchor == null) return;

        if (!_cc.enabled)
            transform.position += ComputeAnchorDelta(out _);
    }

    // Runs after PlayerController.ApplyMove() (order 100) has consumed this frame's
    // anchor delta — transform.position is fully settled before we snapshot it.
    private void LateUpdate()
    {
        if (!IsOwner || _anchor == null) return;
        // Leaving to the menu shuts NGO down while we still tick; writes then only log a warning.
        if (!IsSpawned || NetworkManager.ShutdownInProgress) return;

        // Zones are feet volumes, but OnTriggerExit waits for the whole capsule: a rider who stepped off the
        // door step onto the ground beside it still overlaps the step box and would ride on. Checked here, after
        // CarryWithTrain synced the car colliders to the pose the rider was carried with, so a fast train's
        // stale PhysX pose can't drop a rider standing near a zone edge. A ladder climb (CC off) moves the
        // root itself and settles the zone on exit (LadderClimbController).
        if (_cc.enabled && _anchorTrain != null && !_anchorTrain.IsWithinBoardingZones(transform.position, ZoneExitSlack))
        {
            Disembark();
            return;
        }

        _sendTimer -= Time.deltaTime;
        if (_sendTimer <= 0f)
        {
            _sendTimer = _sendInterval;
            LocalPositionOnTrain.Value = _anchor.transform.InverseTransformPoint(transform.position);
        }
    }

    /// <summary>
    /// This frame's anchor delta as a world-space move; advances the previous-pose bookkeeping.
    /// Shared by ConsumeAnchorDelta() and Update()'s CC-disabled (ladder) branch. Also turns the view by the
    /// car's heading change, so a rider never feels a curve on the camera, wherever they stand in the car.
    /// </summary>
    private Vector3 ComputeAnchorDelta(out float yawDegrees)
    {
        Vector3 anchorPos = _anchor.transform.position;
        Quaternion anchorRot = _anchor.transform.rotation;

        // A world rebase moved rider and car together: bring the old pose into the current frame. A train
        // teleport (skip) is NOT a rebase and must still carry the rider.
        _prevAnchorWorldPos += WorldOrigin.TotalShift - _prevAnchorShift;
        _prevAnchorShift = WorldOrigin.TotalShift;

        Vector3 posDelta = anchorPos - _prevAnchorWorldPos;
        Quaternion rotDelta = anchorRot * Quaternion.Inverse(_prevAnchorWorldRot);
        Vector3 rotContribution =
            (_prevAnchorWorldPos + rotDelta * (transform.position - _prevAnchorWorldPos))
            - transform.position;

        yawDegrees = Mathf.DeltaAngle(Heading(_prevAnchorWorldRot), Heading(anchorRot));
        if (_camera != null && yawDegrees != 0f) _camera.AddCarriedYaw(yawDegrees);

        _prevAnchorWorldPos = anchorPos;
        _prevAnchorWorldRot = anchorRot;

        Vector3 delta = posDelta + rotContribution;
        SampleAnchorVelocity(delta);
        return delta;
    }

    // Atan2, not Vector3.SignedAngle: per-frame turns are a fraction of a degree, where acos loses precision.
    private static float Heading(Quaternion rotation)
    {
        Vector3 forward = rotation * Vector3.forward;
        return Mathf.Atan2(forward.x, forward.z) * Mathf.Rad2Deg;
    }

    /// <summary>Per-frame anchor delta → smoothed world velocity. Raw frame deltas are too noisy.</summary>
    private void SampleAnchorVelocity(Vector3 frameDelta)
    {
        if (Time.deltaTime <= 0f) return;

        _anchorVelocity = Vector3.SmoothDamp(
            _anchorVelocity,
            frameDelta / Time.deltaTime,
            ref _anchorVelocitySmoothing,
            Mathf.Max(0.0001f, _anchorVelocitySmoothTime));
    }
}