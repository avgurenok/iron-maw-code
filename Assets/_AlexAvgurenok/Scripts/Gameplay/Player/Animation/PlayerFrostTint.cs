using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Frost on the LIVING body: PlayerWarmth.FrostStage (replicated to all) drives the FrostTintView target.
    /// The living body never reaches the peak (only _livingPeakShare); full frost is reserved for the heat-loss
    /// statue (PlayerCorpse) so death reads as a separate final step.
    /// </summary>
    public class PlayerFrostTint : MonoBehaviour
    {
        [SerializeField, RequiredValue] private FrostTintView _view;
        [SerializeField, RequiredValue] private PlayerHealth _health;

        [Tooltip("Share of peak frost at the living body's last stage. 1 matches the statue.")]
        [SerializeField, Range(0f, 1f)] private float _livingPeakShare = 0.7f;

        private PlayerWarmth _warmth;

        private void OnEnable() => _health.OnBodyStateChanged += HandleBodyStateChanged;
        private void OnDisable() => _health.OnBodyStateChanged -= HandleBodyStateChanged;

        private void Update()
        {
            if (_warmth == null)
            {
                PlayerComponentsContainer player = PlayerComponentsContainer.Of(this);
                _warmth = player != null ? player.Warmth : null;
                if (_warmth == null || !_warmth.IsSpawned) { _warmth = null; return; }
            }

            _view.Target = (float)_warmth.FrostStage / PlayerWarmth.FrostStages * _livingPeakShare;
        }

        // Damage looks only swap textures now (ForgottenAppearance); kept as a cheap guard for any material swap.
        private void HandleBodyStateChanged(ForgottenDamageState _, ForgottenDamageState __) => _view.Reapply();
    }
}
