using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Marks a Transform as a valid local-space reference frame for players/items riding
    /// the train — one per TrainCarBody (car interior) and one per TrainCoupling (the
    /// inter-car gap). Since cars now move independently (flexible coupling, no longer a
    /// single rigid TrainAuthority transform), every passenger/item must measure its local
    /// position against the SPECIFIC anchor it's physically standing on, not a shared root.
    ///
    /// Pure geometry marker — no NetworkBehaviour, no per-frame logic. TrainCarBody/
    /// TrainCoupling already drive this Transform every frame; this component just tags
    /// it as a valid attachment target and gives it a stable network-friendly Id.
    /// </summary>
    [DefaultExecutionOrder(-35)]
    public class TrainCarAnchor : MonoBehaviour
    {
        [Tooltip(
            "Boarding-zone priority when a player/item sits inside overlapping zones " +
            "(e.g. coupling gap overlapping a car's edge). Higher wins. Car interiors " +
            "default to 0, the coupling gap should be set higher (e.g. 10) so a player " +
            "mid-transition is anchored to the coupling, not yanked by whichever car " +
            "zone's OnTriggerEnter happened to fire last.")]
        [SerializeField] private int _priority;

        /// <summary>
        /// Stable index assigned by TrainAnchorRegistry at scene-load, identical on every
        /// machine (same scene, same deterministic child order) — this is what actually
        /// goes over the network instead of a NetworkObjectReference, since anchors are
        /// static scene geometry with no network identity of their own.
        /// </summary>
        public byte AnchorId { get; internal set; }

        public int Priority => _priority;
    }
}