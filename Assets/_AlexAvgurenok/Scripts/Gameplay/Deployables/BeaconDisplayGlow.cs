using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Lit Carrier beacon on a shop vitrine (added by BeaconItem.ApplyToDisplay): the lamp glass and a small point light
    /// flicker with the same flame as an installed beacon, so the crew sees what they are buying. Purely local, no glow.
    /// </summary>
    public class BeaconDisplayGlow : MonoBehaviour
    {
        private const float FlameFloor = 0.15f, FlameHz = 0.6f, GlassFloor = 0.6f;

        private Renderer[] _renderers;
        private Light _light;
        private Color _color;
        private float _glassBrightness;
        private float _lightIntensity;
        private int _seed;
        private MaterialPropertyBlock _block;

        public void Setup(Renderer[] renderers, Light lamp, Color color, float glassBrightness, int seed)
        {
            _renderers = renderers;
            _light = lamp;
            _color = color;
            _glassBrightness = glassBrightness;
            _lightIntensity = lamp != null ? lamp.intensity : 0f;
            _seed = seed;
            _block = new MaterialPropertyBlock();
        }

        private void Update()
        {
            if (_renderers == null) return;
            float flame = BeaconBlinkPattern.Flame(Time.time, _seed, FlameFloor, FlameHz);
            BeaconPalette.ApplyToLamp(_renderers, _color, _glassBrightness * Mathf.Lerp(GlassFloor, 1f, flame), _block);
            if (_light != null) _light.intensity = _lightIntensity * flame;
        }
    }
}
