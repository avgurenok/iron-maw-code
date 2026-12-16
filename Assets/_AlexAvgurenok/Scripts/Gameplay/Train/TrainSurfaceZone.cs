using System.Linq;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Marks a train volume whose floor is NOT metal (currently the Belly's wooden decking around
    /// the firebox). Anything inside a boarding zone but outside every TrainSurfaceZone counts as metal.
    ///
    /// Trigger colliders live in children. Keep them LOW (ankle height): the check uses the foot
    /// position, and a tall volume would poke through the ceiling onto the metal roof.
    ///
    /// Do not parent under TrainBoardingZone: TrainAuthority folds every trigger under a boarding
    /// zone into its volume, so the Belly floor would count as a separate boarding area.
    /// </summary>
    public class TrainSurfaceZone : MonoBehaviour
    {
        [SerializeField] private GroundSurface _surface = GroundSurface.Wood;

        public GroundSurface Surface => _surface;

        /// <summary>
        /// Read directly instead of cached in Awake: TrainAuthority collects zones in its own
        /// Awake (execution order -600), before any Awake here runs.
        /// </summary>
        public Collider[] CollectColliders()
            => GetComponentsInChildren<Collider>(includeInactive: false)
                .Where(col => col.isTrigger)
                .ToArray();

#if UNITY_EDITOR
        private void OnDrawGizmosSelected()
        {
            Gizmos.color = _surface == GroundSurface.Wood
                ? new Color(0.75f, 0.45f, 0.15f, 0.8f)
                : new Color(0.6f, 0.7f, 0.8f, 0.8f);

            foreach (BoxCollider box in GetComponentsInChildren<BoxCollider>())
            {
                Gizmos.matrix = box.transform.localToWorldMatrix;
                Gizmos.DrawWireCube(box.center, box.size);
            }
        }
#endif
    }
}
