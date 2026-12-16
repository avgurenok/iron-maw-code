using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Controls line near the bottom of the screen ("A / D  TURN    MOUSE  AIM    E  LET GO"). Same paper font,
    /// dithered fade and slip as ContributorNotice, its own line so it never fights the machine notices.
    /// Two sources: whoever owns the current mode calls Show() every frame (operating a device, carrying the launcher),
    /// and the aimed interactable's IInteractionPrompt is shown on its own. The line fades out shortly after both stop.
    /// Built by PlayerInteractor for the local owner, found through IRuntimeRegistry.
    /// </summary>
    public class ControlPromptCaption : ContributorNotice
    {
        private IRuntimeRegistry _registry;
        private IInteractionPredictor _predictor;

        private float _noticeUntil;

        // Heart (6..22), stamina ring (to ~48) and mic icon sit bottom-left; long translated lines must not run under them.
        protected override float BottomLeftHudWidth => 54f;

        /// <summary>A notice that must outlast the aimed target's own prompt (a refusal reason): ambient prompts wait.</summary>
        public void ShowNotice(string text, Color ink, float seconds)
        {
            _noticeUntil = Time.unscaledTime + seconds;
            ShowAlarm(text, ink, seconds);
        }

        // Every other Show() on this line (mode controls, hat, aimed prompt) waits while the notice is up.
        protected override bool BlocksPlainShow => Time.unscaledTime < _noticeUntil;

        protected override void Update()
        {
            if (_registry == null) ServiceLocator.TryResolve(out _registry);
            if (_predictor == null) _registry?.TryGetFirst(out _predictor);

            if (Time.unscaledTime >= _noticeUntil && _predictor != null && _predictor.Current.Interactable is IInteractionPrompt prompt)
            {
                string text = prompt.InteractionPrompt;
                if (!string.IsNullOrEmpty(text)) Show(TranslateLines(text));
            }

            base.Update();
        }
    }
}
