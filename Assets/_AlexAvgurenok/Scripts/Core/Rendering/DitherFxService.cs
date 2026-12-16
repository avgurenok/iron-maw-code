using Avgurenok.API;
using DG.Tweening;
using UnityEngine;

namespace Avgurenok.Core
{
    /// <summary>
    /// Lives in Persistent with the other global visual services.
    /// Registered manually in Bootstrapper._monoBehaviourServices.
    /// </summary>
    [DefaultExecutionOrder(-190)]
    public class DitherFxService : MonoBehaviour, IDitherFxService
    {
        private float _baseIntensity;
        private float _pulseIntensity;
        private float _continuousSpike;
        private Tween _pulseTween;

        public float CurrentIntensity =>
            Mathf.Clamp01(_baseIntensity + Mathf.Max(_pulseIntensity, _continuousSpike));

        private void OnEnable() => ServiceLocator.Resolve<IRuntimeRegistry>().Register(this);

        private void OnDisable()
        {
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry)) registry.Unregister(this);
            _pulseTween?.Kill();
        }

        public void SetBaseIntensity(float intensity01) => _baseIntensity = Mathf.Clamp01(intensity01);

        public void TriggerSpike(float intensity01, float holdSeconds, float fadeOutSeconds = 0.5f)
        {
            _pulseTween?.Kill();
            _pulseIntensity = Mathf.Clamp01(intensity01); // instant spike, smooth fade

            _pulseTween = DOTween.Sequence()
                .AppendInterval(Mathf.Max(holdSeconds, 0f))
                .Append(DOTween.To(() => _pulseIntensity, v => _pulseIntensity = v, 0f, Mathf.Max(fadeOutSeconds, 0.01f)));
        }

        public void SetContinuousSpike(float intensity01) => _continuousSpike = Mathf.Clamp01(intensity01);

        public void ResetForNewSession()
        {
            _pulseTween?.Kill();
            _baseIntensity = 0f;
            _pulseIntensity = 0f;
            _continuousSpike = 0f;
        }
    }
}