using Avgurenok.API;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Avgurenok.Core
{
    /// <summary>
    /// Lives on Bootstrap (Persistent scene). Local (non-networked) voice mixer over PhotonVoiceBackend:
    /// - local mute = Recorder.TransmitEnabled off. A real toggle: the mic stays open, nothing is sent.
    /// - remote volume = per-speaker gain, remembered per LobbyPlayerId and re-applied whenever that
    ///   player's voice stream (re)links — a speaker can appear long after the UI slider was moved.
    ///
    /// The Dissonance version (DissonanceComms mute, VoicePlayerState volume, mute-threshold slider)
    /// is in Scripts/Disabled_Dissonance~.
    /// </summary>
    [DefaultExecutionOrder(-190)]
    public class VoiceMixerService : MonoBehaviour, IVoiceMixerService
    {
        public event Action<bool> OnLocalMicMuteChanged;

        [SerializeField, RequiredValue] private PhotonVoiceBackend _backend;

        private readonly Dictionary<string, float> _desiredRemoteVolume = new();

        private readonly Lazy<IInputReadService> _lazyInput = new(() => ServiceLocator.Resolve<IInputReadService>());

        private bool _isLocalMicMuted;

        private void OnEnable()
        {
            ServiceLocator.Resolve<IRuntimeRegistry>().Register(this);

            _lazyInput.Value.OnPlayerToggleVoiceMute += ToggleLocalMicMuted;
            _lazyInput.Value.OnUIToggleVoiceMute += ToggleLocalMicMuted;

            _backend.OnSpeakerLinked += HandleSpeakerLinked;
        }

        private void OnDisable()
        {
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry)) registry.Unregister(this);

            _lazyInput.Value.OnPlayerToggleVoiceMute -= ToggleLocalMicMuted;
            _lazyInput.Value.OnUIToggleVoiceMute -= ToggleLocalMicMuted;

            if (_backend != null) _backend.OnSpeakerLinked -= HandleSpeakerLinked;
        }

        public void SetLocalMicMuted(bool muted)
        {
            _isLocalMicMuted = muted;
            _backend.SetTransmitEnabled(!muted);
            OnLocalMicMuteChanged?.Invoke(muted);
        }

        public bool IsLocalMicMuted() => _isLocalMicMuted;

        private void ToggleLocalMicMuted() => SetLocalMicMuted(!_isLocalMicMuted);

        public void SetRemoteVolume(string lobbyPlayerId, float value01)
        {
            float clamped = Mathf.Clamp01(value01);
            _desiredRemoteVolume[lobbyPlayerId] = clamped;
            if (_backend.TryGetSpeaker(lobbyPlayerId, out var speaker))
                speaker.SetUserVolume(clamped);
        }

        public float GetRemoteVolume(string lobbyPlayerId) =>
            _desiredRemoteVolume.TryGetValue(lobbyPlayerId, out var v) ? v : 1f;

        public void ResetForNewSession()
        {
            SetLocalMicMuted(false);
            _desiredRemoteVolume.Clear();
        }

        // A player's voice just (re)linked; re-apply the volume set earlier.
        private void HandleSpeakerLinked(IronMawVoiceSpeaker speaker) =>
            speaker.SetUserVolume(GetRemoteVolume(speaker.LobbyPlayerId));
    }
}
