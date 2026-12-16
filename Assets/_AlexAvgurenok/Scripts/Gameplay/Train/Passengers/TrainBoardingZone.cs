using Avgurenok.Gameplay;
using System.Linq;
using UnityEngine;

/// <summary>
/// Part of the train's "on-board" volume (wagon interior, side ladder, coupling gap) with its own
/// TrainCarAnchor, since cars move independently. Boards players on Enter and disembarks them only
/// when they've left every zone; free items are attached on Enter only.
///
/// Multi-collider zones: put a kinematic Rigidbody + this component on the zone root and any number
/// of trigger Colliders as children. PhysX treats them as one compound trigger, so moving between
/// Boxes of the same zone fires no Exit/Enter. Use separate zones only for different anchors/priorities.
///
/// Overlapping zones: the coupling gap overlaps neighboring cars; TrainAuthority.ResolveBestAnchorAt()
/// re-checks all overlapped zones and picks the highest priority, regardless of event order.
///
/// Items are never detached here: kinematic jitter causes Enter/Exit flapping that resets the settle
/// timer. HeldItemController calls DetachFromTrain explicitly on intentional throws.
///
/// The volumes are feet volumes: a player boards when the root (feet) is inside one (ResolveBestAnchorAt is a point
/// test), and TrainPassenger.LateUpdate disembarks them once the feet leave, even if the capsule still overlaps. So a
/// box must never reach where a player on the ground can put their feet, jumps included (ground + 1.35 m).
///
/// Every collider here must be on a non-ground layer (e.g. "TrainTrigger"), otherwise the player's
/// SphereCast ground checks produce false positives.
/// </summary>
[RequireComponent(typeof(TrainCarAnchor))]
public class TrainBoardingZone : MonoBehaviour
{
    private TrainAuthority _trainAuthority;
    private TrainCarAnchor _anchor;
    private Rigidbody _body;

    public TrainCarAnchor Anchor => _anchor;

    /// <summary>All trigger Colliders of this zone; proximity checks treat them as one volume.</summary>
    public Collider[] ZoneColliders { get; private set; }

    private void Awake()
    {
        _trainAuthority = GetComponentInParent<TrainAuthority>();
        _anchor = GetComponent<TrainCarAnchor>();

        _body = GetComponent<Rigidbody>();

        // Disabled colliders (e.g. a platform toggled off for a hazard) shouldn't count.
        ZoneColliders = GetComponentsInChildren<Collider>(includeInactive: false)
            .Where(col => col.isTrigger)
            .ToArray();

        if (ZoneColliders.Length == 0)
            Debug.LogError(
                $"[TrainBoardingZone] '{name}': no trigger Colliders found in children. " +
                "Add at least one Collider with Is Trigger = true.", this);

        if (_trainAuthority == null)
            Debug.LogError(
                $"[TrainBoardingZone] TrainAuthority not found in hierarchy of '{name}'. " +
                "This component must be a child of the train root.", this);
    }

    // A stopped train lets this kinematic body fall asleep (sleepThreshold doesn't prevent it), and a
    // sleeping trigger reports no Enter/Exit even after the train moves again. Keep it awake.
    private void FixedUpdate()
    {
        if (_body != null && _body.IsSleeping()) _body.WakeUp();
    }

    private void OnTriggerEnter(Collider other)
    {
        if (_trainAuthority == null) return;

        if (other.TryGetComponent<TrainPassenger>(out var passenger))
            passenger.Board(BestAnchorFor(other));

        if (other.TryGetComponent<TrainRelativeSync>(out var itemSync))
        {
            // A dormant item has TrainRelativeSync disabled, so attaching without waking would leave it
            // flagged as riding but never following the car. Only the owner may write Activity.
            if (other.TryGetComponent(out HeldItemBase heldItem) && heldItem.IsDormant && heldItem.IsOwner)
                heldItem.WakeForInteraction();

            itemSync.AttachToTrain(BestAnchorFor(other));
        }
    }

    // Enter fires only on the transition, so a player already inside (spawned on the deck, train
    // placed around them on restart, Disembark() called while inside) would never board. Catch up here.
    private void OnTriggerStay(Collider other)
    {
        if (_trainAuthority == null) return;

        if (other.TryGetComponent<TrainPassenger>(out var passenger) && passenger.IsOwner && passenger.CurrentAnchor == null)
            passenger.Board(BestAnchorFor(other));
    }

    private void OnTriggerExit(Collider other)
    {
        if (_trainAuthority == null) return;

        if (other.TryGetComponent<TrainPassenger>(out var passenger))
            HandlePassengerExit(passenger, other);

        // Items are intentionally not detached here (see class doc).
    }

    /// <summary>Highest-priority anchor among all zones the object currently overlaps.</summary>
    private TrainCarAnchor BestAnchorFor(Collider other)
        => _trainAuthority.ResolveBestAnchorAt(other);

    /// <summary>
    /// Disembarks only when the player has left the whole train. Crossing wagon A to B fires Exit(A)
    /// one physics step before Enter(B); without this check the player would disembark for a tick,
    /// causing a visible snap. If still inside any zone, re-board onto the best anchor instead.
    /// </summary>
    private void HandlePassengerExit(TrainPassenger passenger, Collider other)
    {
        // Not other.bounds.center: a disabled CharacterController (ladder climb) keeps stale bounds,
        // which would block Disembark forever.
        if (_trainAuthority.IsInsideAnyBoardingZone(other.transform.position))
        {
            TrainCarAnchor best = BestAnchorFor(other);
            if (best != null) passenger.Board(best);
            return;
        }

        passenger.Disembark();
    }
}
