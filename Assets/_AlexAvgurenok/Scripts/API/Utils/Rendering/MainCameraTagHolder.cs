using UnityEngine;

namespace Avgurenok.API
{
    /// <summary>
    /// Put on a scene's single camera (e.g. the menu) that should hold the MainCamera tag while the scene is alive.
    /// The scene tag alone is not enough: <see cref="MainCameraTag.Claim"/> strips it from other cameras, and if the menu
    /// scene is still loaded at that moment it loses the tag. This makes reclaiming it explicit.
    /// </summary>
    [RequireComponent(typeof(Camera))]
    [DisallowMultipleComponent]
    public class MainCameraTagHolder : MonoBehaviour
    {
        private Camera _camera;

        private void Awake() => _camera = GetComponent<Camera>();

        private void OnEnable() => MainCameraTag.Claim(_camera);

        private void OnDisable() => MainCameraTag.Release(_camera);
    }
}
