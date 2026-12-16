using UnityEngine;

namespace Avgurenok.API
{
    /// <summary>
    /// Anything that can be outlined by OutlineCustomPass when predicted as the
    /// next interaction target. IInteractable and IDraggable both inherit this.
    /// </summary>
    public interface IHighlightable
    {
        /// <summary>
        /// Renderers to outline. No default and no hierarchy search: every implementer
        /// lists its renderers explicitly (a [SerializeField] MeshRenderer[] filled by
        /// hand in the inspector). Auto-gathering kept pulling in the wrong meshes —
        /// logic and mesh rarely share a hierarchy. Must return a cached array: it's
        /// polled every frame for the aimed target. 🎯
        /// </summary>
        Renderer[] GetOutlineRenderers();
    }
}
