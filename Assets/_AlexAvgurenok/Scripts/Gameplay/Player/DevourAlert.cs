using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Corrupted machine alert in the screen center once the Persecutor starts devouring the Carrier (irreversible).
    /// Blood red, hard shake, topmost on the HUD canvas; only Screen Space - Overlay UI (pause menu) covers it.
    /// Local, from the replicated Persecutor state. Built by PlayerInteractor for the local owner.
    /// </summary>
    public class DevourAlert : MonoBehaviour
    {
        private const int TextScale = 2;
        private const float ShakePixels = 2f;
        private const float FadeSeconds = 0.5f;

        private static readonly Color32 Blood = new(150, 18, 18, 255);

        private SightingCaption _caption;
        private PersecutorMonster _monster;
        private bool _shown;

        public static DevourAlert Create(Camera camera, PaperFontSO font, Color shadow)
        {
            if (camera == null || font == null) return null;
            SightingCaption caption = SightingCaption.Create(camera, font, shadow, 0f);
            caption.Style(TextScale, Blood, ShakePixels);
            caption.SetSortingOrder(HudOrder.DevourAlert);
            DevourAlert alert = caption.gameObject.AddComponent<DevourAlert>();
            alert._caption = caption;
            return alert;
        }

        private void Update()
        {
            if (_monster == null || !_monster.IsSpawned)
            {
                _monster = null;
                if (ServiceLocator.TryResolve(out IRuntimeRegistry registry)) registry.TryGetFirst(out _monster);
            }

            bool doomed = _monster != null && _monster.IsSpawned && _monster.IsTrainDoomed;
            if (doomed == _shown) return;
            _shown = doomed;
            if (doomed)
                _caption.Play(Loc.T(
                    "{CARRIER 03 IS NOT ON THE ROUTE.}\n{YOU WILL BE COLLECTED.}"),
                    0.025f, 0.025f, 0.35f);
            else
                _caption.FadeOut(FadeSeconds);
        }
    }
}
