using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>The camera declares how it should be rendered itself; no calls from coordinators.</summary>
    [RequireComponent(typeof(Camera))]
    public class RetroCameraBinder : MonoBehaviour
    {
        [SerializeField, Tooltip("False for menu and loading-screen cameras.")]
        private bool _renderPixelated = true;

        private Camera _camera;
        private IRenderResolutionWriteService _service;

        private void Awake() => _camera = GetComponent<Camera>();

        private void OnEnable()
        {
            if (!ServiceLocator.TryResolve(out IRenderResolutionWriteService service))
            {
                Debug.LogWarning("[RetroCameraBinder] Render resolution service is not registered.", this);
                return;
            }
            _service = service;
            _service.RegisterCamera(_camera, _renderPixelated);
        }

        private void OnDisable()
        {
            _service?.UnregisterCamera(_camera);
            _service = null;
        }
    }
}