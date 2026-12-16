using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.UI;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Stun on the LOCAL screen: instant black, short hold, then a slow fade back in.
    /// Callable from anywhere via <c>ScreenStunFX.Play()</c>.
    /// Purely local visual: netcode delivers the event to the owner (e.g. PlayerWarmth.StrikeStunRpc), which calls Play via PlayerStunFeedback.
    /// A lazily created layer of the local HUD canvas (<see cref="HudOrder.Stun"/>): above the heat-loss screen, below
    /// every HUD element. Alphas simply stack over HeatLossScreenFX. Dies with that canvas. Uses unscaled time.
    /// </summary>
    public sealed partial class ScreenStunFX : MonoBehaviour
    {
        public const float DefaultHoldSeconds = 0.15f;
        public const float DefaultFadeSeconds = 2.5f;

        [AutoStaticsCleanup]
        private static ScreenStunFX _instance;

        private Image _black;
        private float _holdUntil;
        private float _fadeStart;
        private float _fadeEnd;
        private float _peak = 1f;

        /// <summary>True while the stun darkens the screen at all.</summary>
        public static bool IsActive => _instance != null && _instance.enabled;

        /// <summary>
        /// Instantly darkens to <paramref name="peakAlpha"/> (1 = black), holds, then fades in.
        /// A weaker stun never lightens an ongoing darker one; repeated hits keep the longer remaining fade.
        /// </summary>
        public static void Play(float fadeSeconds = DefaultFadeSeconds, float holdSeconds = DefaultHoldSeconds, float peakAlpha = 1f)
        {
            if (_instance == null && HudCanvas.TryGetLocal(out HudCanvas hud)) _instance = Create(hud);
            if (_instance == null) return; // no local player camera: nothing to darken
            _instance.Begin(Mathf.Max(0f, holdSeconds), Mathf.Max(0.01f, fadeSeconds), Mathf.Clamp01(peakAlpha));
        }

        /// <summary>Removes the stun immediately (restart, death, cutscene).</summary>
        public static void Clear()
        {
            if (_instance == null) return;
            _instance.SetAlpha(0f);
            _instance.enabled = false;
        }

        private void Begin(float hold, float fade, float peak)
        {
            _peak = enabled ? Mathf.Max(_peak, peak) : peak;
            float now = Time.unscaledTime;
            float remainingFade = enabled ? Mathf.Max(0f, _fadeEnd - Mathf.Max(now, _fadeStart)) : 0f;

            _holdUntil = Mathf.Max(enabled ? _holdUntil : 0f, now + hold);
            _fadeStart = _holdUntil;
            _fadeEnd = _fadeStart + Mathf.Max(fade, remainingFade);

            SetAlpha(_peak);
            enabled = true;
        }

        private void Update()
        {
            float now = Time.unscaledTime;
            if (now < _fadeStart)
            {
                SetAlpha(_peak);
                return;
            }

            float t = Mathf.InverseLerp(_fadeStart, _fadeEnd, now);
            if (t >= 1f)
            {
                Clear();
                return;
            }

            float a = 1f - t;
            SetAlpha(_peak * a * a); // dark for long, then brightens faster, like coming to
        }

        private void SetAlpha(float alpha)
        {
            Color c = _black.color;
            c.a = alpha;
            _black.color = c;
            _black.enabled = alpha > 0.002f && !PlayerDeathCamera.IsActive;
        }

        private void OnDestroy()
        {
            if (_instance == this) _instance = null;
        }

        private static ScreenStunFX Create(HudCanvas hud)
        {
            GameObject root = hud.CreateLayer("[ScreenStun]", HudOrder.Stun, pixelPerfect: false).gameObject;

            var go = new GameObject("Black", typeof(RectTransform)) { layer = root.layer };
            go.transform.SetParent(root.transform, false);
            var rt = (RectTransform)go.transform;
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = Vector2.zero;
            rt.offsetMax = Vector2.zero;

            var image = go.AddComponent<Image>();
            image.color = new Color(0f, 0f, 0f, 0f);
            image.raycastTarget = false;
            image.enabled = false;

            var fx = root.AddComponent<ScreenStunFX>();
            fx._black = image;
            fx.enabled = false;
            return fx;
        }
    }
}
