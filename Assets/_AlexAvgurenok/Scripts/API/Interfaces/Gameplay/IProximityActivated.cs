using UnityEngine;

namespace Avgurenok.API
{
    /// <summary>
    /// An object that only needs to be fully alive near the local player (collider, particles, trigger zone).
    /// With ~30,000 scene objects the cost is CPU (PhysX broadphase, particle simulation), not rendering.
    /// WorldItemActivationDirector decides when to toggle; the implementation only reports position/radius
    /// and toggles idempotently. SetProximityActive is a purely local, per-client switch and must never
    /// touch network state or gameplay flags.
    /// </summary>
    public interface IProximityActivated
    {
        /// <summary>World point the distance is measured from. Constant for static objects.</summary>
        Vector3 ActivationPosition { get; }

        /// <summary>
        /// Activation radius in meters; zero or less uses the director default. Objects with their own volume
        /// (trigger zones) must request a radius LARGER than their size, or the player can end up inside a disabled trigger.
        /// </summary>
        float ActivationRadius { get; }

        /// <summary>Called only on state change, but must tolerate repeats.</summary>
        void SetProximityActive(bool active);

        /// <summary>
        /// false = temporarily out of the director's control (picked up, zone being destroyed).
        /// The director drops it from the index on the next pass without calling SetProximityActive.
        /// </summary>
        bool WantsProximityGating { get; }
    }
}
