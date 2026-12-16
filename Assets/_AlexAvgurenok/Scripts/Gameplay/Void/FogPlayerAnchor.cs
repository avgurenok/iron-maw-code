using Avgurenok.API;
using System;
using UnityEngine;
using VolumetricFogAndMist2;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Binds the Volumetric Fog 2 volume to the local player's camera.
    ///
    /// VF2 defaults to <c>Camera.main</c>, but the player camera only appears after the network
    /// spawn and gets the tag (see <see cref="MainCameraTag"/>) even later, once the loading screen ends.
    /// An explicit binding is order-independent. Without it the 140x60x140 fog box stays where the scene
    /// placed it.
    ///
    /// Fog noise is world-space (USE_WORLD_SPACE_NOISE in CommonsURP.hlsl), so the moving volume
    /// does not drag its pattern along.
    /// </summary>
    public class FogPlayerAnchor : MonoBehaviour
    {
        [Tooltip("Fog volume that should follow the player camera.")]
        [SerializeField, RequiredValue] private VolumetricFog _fog;

        private Transform _cameraTransform;
        private IDisposable _cameraSubscription;

        private readonly Lazy<IRuntimeRegistry> _registry =
            new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        private void Start()
        {
            // Before the player exists the volume would sit at the origin rendering nothing useful.
            _fog.gameObject.SetActive(false);
            BrightPicture.Changed += OnBrightPictureChanged;

            // PlayerCameraController registers in OnNetworkSpawn, which may happen before or after Start().
            _cameraSubscription = _registry.Value.Subscribe<PlayerCameraController>(
                onAdd: cam => Bind(cam.Camera),
                onRemove: cam =>
                {
                    if (_cameraTransform != cam.Camera.transform) return;
                    Unbind();
                });
        }

        private void OnDestroy()
        {
            BrightPicture.Changed -= OnBrightPictureChanged;
            _cameraSubscription?.Dispose();
        }

        private void OnBrightPictureChanged(bool _) => _fog.gameObject.SetActive(_cameraTransform != null && !BrightPicture.Enabled);

        private void Bind(Camera camera)
        {
            _cameraTransform = camera.transform;
            _fog.followTarget = _cameraTransform;
            _fog.updateModeCamera = camera;
            _fog.gameObject.SetActive(!BrightPicture.Enabled);
        }

        private void Unbind()
        {
            _cameraTransform = null;
            _fog.followTarget = null;
            _fog.updateModeCamera = null;
            _fog.gameObject.SetActive(false);
        }
    }
}
