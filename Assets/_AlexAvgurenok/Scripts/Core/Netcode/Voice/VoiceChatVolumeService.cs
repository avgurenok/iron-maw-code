using Avgurenok.API;
using System;
using UnityEngine;

namespace Avgurenok.Core
{
    /// <summary>
    /// Lives on Bootstrap. Thin wrapper around IAudioWriteService scoped to MixerParameter.VoiceChatVolume —
    /// distinct from VoiceMixerService, which handles voice-backend mute/per-speaker attenuation, not the mixer.
    /// </summary>
    [DefaultExecutionOrder(-190)]
    public class VoiceChatVolumeService : MonoBehaviour, IVoiceChatVolumeService
    {
        public event Action<float> OnVoiceChatVolumeChanged;

        private const float DEFAULT_NORMALIZED = 0.75f; // 0 dB / unity gain
        private const float UNITY_GAIN_POINT = 0.75f;
        private const float MAX_BOOST_DB = 10f;

        private readonly Lazy<IAudioWriteService> _lazyAudio = new(() => ServiceLocator.Resolve<IAudioWriteService>());

        private void OnEnable() => ServiceLocator.Resolve<IRuntimeRegistry>().Register((IVoiceChatVolumeService)this);

        private void OnDisable() { if (ServiceLocator.TryResolve(out IRuntimeRegistry registry)) registry.Unregister((IVoiceChatVolumeService)this); }

        public float GetVoiceChatVolumeNormalized() =>
            _lazyAudio.Value.GetMixerVolumeNormalized_from_0_to_1(MixerParameter.VoiceChatVolume, UNITY_GAIN_POINT, MAX_BOOST_DB);

        public void SetVoiceChatVolumeNormalized(float value01)
        {
            float clamped = Mathf.Clamp01(value01);
            _lazyAudio.Value.SetMixerVolumeNormalized_from_0_to_1_ToDb(clamped, MixerParameter.VoiceChatVolume, UNITY_GAIN_POINT, MAX_BOOST_DB);
            OnVoiceChatVolumeChanged?.Invoke(clamped);
        }

        public void ResetForNewSession() => SetVoiceChatVolumeNormalized(DEFAULT_NORMALIZED);
    }
}