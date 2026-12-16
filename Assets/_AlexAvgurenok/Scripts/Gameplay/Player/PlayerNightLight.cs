using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>Faint shadowless point light around the local player only; never created on remote peers.</summary>
    public class PlayerNightLight : NetworkBehaviour
    {
        [SerializeField] private Transform _anchor;
        [SerializeField] private Vector3 _localOffset = new(0f, 0.25f, 0f);
        [SerializeField] private Color _color = new(1f, 0.86f, 0.68f);
        [SerializeField, Min(0f)] private float _intensity = 0.35f;
        [SerializeField, Min(0.1f)] private float _range = 6f;

        private Light _light;

        public override void OnNetworkSpawn()
        {
            if (!IsOwner) return;

            var go = new GameObject("NightLight_Local");
            go.transform.SetParent(_anchor != null ? _anchor : transform, false);
            go.transform.localPosition = _localOffset;

            _light = go.AddComponent<Light>();
            _light.type = LightType.Point;
            _light.color = _color;
            _light.intensity = _intensity;
            _light.range = _range;
            _light.shadows = LightShadows.None;
            _light.renderMode = LightRenderMode.ForcePixel;
            _light.cullingMask = ~0;
        }

        public override void OnNetworkDespawn()
        {
            if (_light != null) Destroy(_light.gameObject);
            _light = null;
        }
    }
}
