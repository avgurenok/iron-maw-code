using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// "DAY N" across the top of the screen when the train rolls out of a station onto a new leg (N = leg + 1, the
    /// player-facing name of a leg). Blood crimson, trembling, held for a few seconds, then dissolved. Purely local:
    /// every client shows its own from the replicated phase. Built by PlayerInteractor for the local owner.
    /// </summary>
    public class DayBanner : MonoBehaviour
    {
        private const int TextScale = 3;
        private const float ShakePixels = 1f;
        private const float HoldSeconds = 5f;
        private const float FadeSeconds = 0.8f;
        private const float TopMargin = 40f;

        private static readonly Color32 Crimson = new(158, 24, 28, 255);

        private SightingCaption _caption;
        private StationDirector _stations;
        private float _fadeAt = float.PositiveInfinity;

        public static DayBanner Create(Camera camera, PaperFontSO font, Color shadow)
        {
            if (camera == null || font == null) return null;
            float offsetY = RetroGrid.ReferenceResolution.y * 0.5f - TopMargin;
            SightingCaption caption = SightingCaption.Create(camera, font, shadow, offsetY);
            caption.Style(TextScale, Crimson, ShakePixels);
            DayBanner banner = caption.gameObject.AddComponent<DayBanner>();
            banner._caption = caption;
            return banner;
        }

        private void Update()
        {
            if (_stations == null)
            {
                if (ServiceLocator.TryResolve(out IRuntimeRegistry registry) && registry.TryGetFirst(out _stations))
                    _stations.OnPhaseChanged += HandlePhaseChanged;
                return;
            }

            if (Time.unscaledTime >= _fadeAt)
            {
                _fadeAt = float.PositiveInfinity;
                _caption.FadeOut(FadeSeconds);
            }
        }

        private void OnDestroy()
        {
            if (_stations != null) _stations.OnPhaseChanged -= HandlePhaseChanged;
        }

        private void HandlePhaseChanged(StationPhase phase, int station)
        {
            if (phase != StationPhase.Cruising) return;
            _caption.Play(Loc.F("{{DAY {0}}}", station + 1), 0.06f, 0.06f, 0f);
            _fadeAt = Time.unscaledTime + _caption.TypingSeconds + HoldSeconds;
        }
    }
}
