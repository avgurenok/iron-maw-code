using Unity.Scripting.LifecycleManagement;
using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// The world seed in small type at the top of the screen, once per game: shown a moment after the local player
    /// spawns (so the screen fades have finished), held for a few seconds, then dissolved. It proves the world is
    /// random and lets a recorded run be reproduced from the footage alone. Shown again only for a different seed
    /// (new lobby, new run); a respawn within the same game stays silent. Purely local, built by PlayerInteractor.
    /// </summary>
    public partial class SeedBanner : MonoBehaviour
    {
        private const int TextScale = 1;
        private const float ShowDelaySeconds = 3.5f;
        private const float HoldSeconds = 9f;
        private const float FadeSeconds = 1f;
        private const float TopMargin = 12f;

        private static readonly Color32 Ink = new(214, 208, 190, 255);

        [AutoStaticsCleanup]
        private static ulong? s_lastShownSeed = null;

        private SightingCaption _caption;
        private float _showAt;
        private float _fadeAt = float.PositiveInfinity;
        private bool _shown;

        public static SeedBanner Create(Camera camera, PaperFontSO font, Color shadow)
        {
            if (camera == null || font == null) return null;
            float offsetY = RetroGrid.ReferenceResolution.y * 0.5f - TopMargin;
            SightingCaption caption = SightingCaption.Create(camera, font, shadow, offsetY);
            caption.Style(TextScale, Ink, 0f);
            SeedBanner banner = caption.gameObject.AddComponent<SeedBanner>();
            banner._caption = caption;
            banner._showAt = Time.unscaledTime + ShowDelaySeconds;
            return banner;
        }

        private void Update()
        {
            if (!_shown)
            {
                if (Time.unscaledTime < _showAt) return;
                if (!ServiceLocator.TryResolve(out IWorldSeedService seeds) || !seeds.HasSeed) return;
                _shown = true;
                if (s_lastShownSeed == seeds.Seed) return;
                s_lastShownSeed = seeds.Seed;
                _caption.Play(Loc.F("SEED {0}", SeedGenerator.Format(seeds.Seed)), 0.04f, 0.04f, 0f);
                _fadeAt = Time.unscaledTime + _caption.TypingSeconds + HoldSeconds;
                return;
            }

            if (Time.unscaledTime >= _fadeAt)
            {
                _fadeAt = float.PositiveInfinity;
                _caption.FadeOut(FadeSeconds);
            }
        }
    }
}
