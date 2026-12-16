using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Avgurenok.API
{
    /// <summary>
    /// The only place that hands out the MainCamera tag.
    /// <c>Camera.main</c> returns the first enabled tagged camera it finds, so two tagged cameras give a
    /// nondeterministic answer. In multiplayer the player prefab spawns per participant, so the tag must never
    /// live in the prefab; <see cref="Claim"/> grants it and strips it from every other camera in all loaded scenes.
    /// </summary>
    public static partial class MainCameraTag
    {
        public const string Tag = "MainCamera";
        private const string Untagged = "Untagged";

        [AutoStaticsCleanup]
        private static Camera _holder;

        /// <summary>The camera currently holding the tag, or null.</summary>
        public static Camera Holder => _holder != null ? _holder : null;

        /// <summary>
        /// Gives the tag to this camera and removes it from all others. Call only from the owner branch
        /// (see PlayerCameraController.ActivateLocalCamera).
        /// </summary>
        public static void Claim(Camera camera)
        {
            if (camera == null) return;

            Camera[] all = Object.FindObjectsByType<Camera>(FindObjectsInactive.Include);
            for (int i = 0; i < all.Length; i++)
            {
                Camera other = all[i];
                if (other == camera || !other.CompareTag(Tag)) continue;
                other.tag = Untagged;
            }

            camera.tag = Tag;
            _holder = camera;
        }

        /// <summary>
        /// Ensures the camera does not carry the tag. For non-owner copies of the player prefab, so they never
        /// compete for Camera.main even if the tag ends up in the prefab.
        /// </summary>
        public static void Deny(Camera camera)
        {
            if (camera == null || !camera.CompareTag(Tag)) return;
            camera.tag = Untagged;
            if (_holder == camera) _holder = null;
        }

        /// <summary>
        /// Removes the tag only if this camera holds it; otherwise a despawning old player would strip the new one's tag.
        /// </summary>
        public static void Release(Camera camera)
        {
            if (camera == null || _holder != camera) return;
            camera.tag = Untagged;
            _holder = null;
        }
    }
}
