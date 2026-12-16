using UnityEngine;

namespace Avgurenok.API
{
    /// <summary>
    /// A world object that may be outlined from a distance ("something worth leaving the train for").
    /// Unlike <see cref="IHighlightable"/> (one item under the crosshair), this covers many silhouettes far away.
    ///
    /// Not an IRuntimable on purpose: IRuntimeRegistry.Register reflects over interfaces and allocates per object,
    /// which is a noticeable hitch for thousands of items at scene load. Only <c>WorldMarkDirector</c> is registered
    /// there; items register directly with it (same scheme as WorldItemActivationDirector).
    ///
    /// The director keeps two lists: static items (position cached once, scanned in chunks across frames) and moving
    /// items such as those inside train cars (position read live, all checked every frame). The mode is fixed at
    /// registration; an object that stops being static must unregister and re-register (HeldItemBase does this on
    /// GoDormant/WakeUp).
    /// </summary>
    public interface IWorldMarkable
    {
        /// <summary>World point for distance checks. Read once at registration for static objects, every frame otherwise.</summary>
        Vector3 MarkPosition { get; }

        /// <summary>
        /// true = never moves, position can be cached (dormant item in the snow).
        /// false = moves or may move (lies in a train car, falling after a throw). Read only at registration.
        /// </summary>
        bool HasStaticPosition { get; }

        /// <summary>
        /// Renderers for the silhouette. Must be cached by the implementation: this getter is hit every outline frame,
        /// and GetComponentsInChildren here would allocate per item per frame.
        /// </summary>
        Renderer[] MarkRenderers { get; }

        /// <summary>
        /// false = temporarily skip marking (held, burned out, no longer relevant).
        /// Checked only for already selected nearby objects, not during the scan.
        /// </summary>
        bool WantsMarking { get; }
    }
}
