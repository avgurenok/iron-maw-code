using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Explicit surface for a collider; wins over the material binding in GroundSurfaceMaterialsSO.
    /// Use it for colliders without a renderer (the frozen lake box) or to override a material.
    /// </summary>
    public class GroundSurfaceTag : MonoBehaviour
    {
        [SerializeField] private GroundSurface _surface = GroundSurface.Ice;

        public GroundSurface Surface
        {
            get => _surface;
            set => _surface = value;
        }
    }
}
