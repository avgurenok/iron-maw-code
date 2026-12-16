using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.UI;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Short black dip (self-cut stroke) or colored flash (starfall impact) of the LOCAL screen: instant attack, quick recovery.
    /// Created lazily on the first Play as a layer of the local HUD canvas (<see cref="HudOrder.DimPulse"/>): below
    /// every HUD element, above the heat-loss screen. Dies with that canvas; the next Play builds it again.
    /// </summary>
    public partial class ScreenDimPulse : MonoBehaviour
    {
        private const float Attack = 0.04f;

        [AutoStaticsCleanup]
        private static ScreenDimPulse _instance;

        private Image _image;
        private Color _color = Color.black;
        private float _peak;
        private float _recover = 0.3f;
        private float _time = float.MaxValue;

        /// <param name="peak">Max black alpha, 0..1.</param>
        /// <param name="recover">Seconds from peak back to clear.</param>
        public static void Play(float peak, float recover) => Play(Color.black, peak, recover);

        /// <summary>Same pulse in <paramref name="color"/> (a light flash, e.g. a starfall impact).</summary>
        public static void Play(Color color, float peak, float recover)
        {
            if (_instance == null)
            {
                if (!HudCanvas.TryGetLocal(out HudCanvas hud)) return; // no local player camera: nothing to dim
                _instance = hud.CreateLayer("[ScreenDimPulse]", HudOrder.DimPulse, pixelPerfect: false).gameObject.AddComponent<ScreenDimPulse>();
                _instance.Build();
            }

            _instance._color = color;
            _instance._peak = peak;
            _instance._recover = Mathf.Max(0.05f, recover);
            _instance._time = 0f;
        }

        private void Build()
        {
            var go = new GameObject("Dim", typeof(RectTransform)) { layer = gameObject.layer };
            go.transform.SetParent(transform, false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;

            _image = go.AddComponent<Image>();
            _image.color = new Color(0f, 0f, 0f, 0f);
            _image.raycastTarget = false;
            _image.enabled = false;
        }

        private void Update()
        {
            if (_time == float.MaxValue) return;

            _time += Time.unscaledDeltaTime;
            float a = _time < Attack
                ? _time / Attack
                : 1f - (_time - Attack) / _recover;
            a = Mathf.Clamp01(a);
            a *= a; // ease out the tail

            _image.color = new Color(_color.r, _color.g, _color.b, a * _peak);
            _image.enabled = a > 0.002f;
            if (_time >= Attack + _recover) _time = float.MaxValue;
        }

        private void OnDestroy()
        {
            if (_instance == this) _instance = null;
        }
    }
}
