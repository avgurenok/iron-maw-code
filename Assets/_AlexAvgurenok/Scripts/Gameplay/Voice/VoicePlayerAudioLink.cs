using Avgurenok.API;
using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Lives on the voice backend's Speaker prefab (Photon Voice, IronMawVoiceSpeaker), next to the
    /// IVoiceSpeakerOutput it drives. This is the POLICY: from VoiceProximityController's spatial
    /// facts it decides how a remote voice should sound; the output executes it on whatever audio
    /// engine the platform has (Unity mixer on desktop, native Web Audio nodes in the browser).
    ///
    /// Instances may be reused for a different speaker — per-speaker state resets in OnEnable and
    /// whenever the output's LobbyPlayerId changes, never in Awake. 🔁
    ///
    /// Four independent axes:
    /// - POSITION: the output's anchor follows the speaker's avatar every frame (3D voice). No
    ///   avatar (lobby, menus) → spatial blend 0, the voice is "in your head".
    /// - LOUDSPEAKER: a speaker operating a Carrier loudspeaker is heard only from its horns (route Loudspeaker).
    /// - ROUTING: Dry / train echo by the SPEAKER's own space; SEVERED overrides both when exactly
    ///   one of the two sides has lost the train's warmth.
    /// - OCCLUSION: a low-pass cutoff — hull, ice, or severance, densest wins.
    /// - COLOUR: pitch/reverb belong to the route itself (mixer group effects / web route preset),
    ///   not to scripted parameters. Nothing here touches AudioMixerSnapshot, so VoidDreadDirector
    ///   keeps exclusive ownership of snapshot blending. 🎚️
    ///
    /// ⚠️ The voice backend lives in Persistent — a speaker can already be talking in the MainMenu
    /// lobby BEFORE VoiceProximityController spawns in the game scene, so we subscribe instead of
    /// doing a one-shot TryGetFirst.
    /// </summary>
    public class VoicePlayerAudioLink : MonoBehaviour
    {
        [Header("Occlusion (Low-Pass)")]
        [Tooltip("Cutoff when speaker and listener share the same space — effectively 'off'.")]
        [SerializeField] private float _openCutoffHz = 22000f;
        [Tooltip("Cutoff when a wall/hull separates speaker and listener — muffled.")]
        [SerializeField] private float _occludedCutoffHz = 800f;
        [SerializeField] private float _occlusionTransitionSeconds = 0.4f;

        [Tooltip("Cutoff when either side is frozen. Noticeably more muffled than a wall: ice should " +
                 "read as a denser barrier than the car hull.")]
        [SerializeField] private float _frostCutoffHz = 350f;

        [Tooltip("Cutoff when exactly one side is past the critical threshold. Higher than the hull and " +
                 "far higher than ice: the voice must stay INTELLIGIBLE so a teammate can still say 'come back'.")]
        [SerializeField] private float _severedCutoffHz = 1000f;

        [Tooltip("Transition into/out of severance. Shorter than regular occlusion so entering the " +
                 "critical tier reads as an event, not a gradual slide.")]
        [SerializeField] private float _severanceTransitionSeconds = 0.18f;

        [Header("Poll Rate")]
        [Tooltip("How often (seconds) to re-check train state. No need to check every frame.")]
        [SerializeField] private float _checkInterval = 0.35f;

        private IVoiceSpeakerOutput _output;
        private VoiceProximityController _owner;
        private IDisposable _ownerSubscription;

        private string _boundLobbyPlayerId;
        private float _checkTimer;
        private VoiceRoute? _lastRoute;
        private float _lastCutoff = -1f;
        private VoiceMode? _lastMode;

        /// <summary>Radio: flat, dry, unmuffled. Watched: flat, but routed and muffled as heard standing beside the speaker. Spatial: 3D.</summary>
        /// <summary>Loudspeaker: the speaker operates a Carrier loudspeaker; heard only from its horns, no occlusion or severance.</summary>
        private enum VoiceMode { Radio, Watched, Spatial, Loudspeaker }

        private void Awake()
        {
            _output = GetComponent<IVoiceSpeakerOutput>();
            if (_output == null)
                Debug.LogError($"[{nameof(VoicePlayerAudioLink)}] No {nameof(IVoiceSpeakerOutput)} on '{name}' — voice colouring is off.", this);
        }

        private void OnEnable()
        {
            ResetSpeakerState();

            // 🔁 Reactive, not one-shot: the controller may not exist yet (lobby scene).
            _ownerSubscription = ServiceLocator.Resolve<IRuntimeRegistry>().Slot<VoiceProximityController>().Bind(controller => { _owner = controller; return () => _owner = null; });
        }

        private void OnDisable()
        {
            _ownerSubscription?.Dispose();
            _ownerSubscription = null;
            _owner = null;
        }

        private void ResetSpeakerState()
        {
            _checkTimer = 0f;
            _lastRoute = null;
            _lastCutoff = -1f;
            _lastMode = null;
            if (_output == null) return;
            _output.SetSpatialBlend(0f);
            _output.SetRoute(VoiceRoute.Dry);
            _output.SetLowpass(_openCutoffHz, 0f);
        }

        private void LateUpdate()
        {
            if (_output == null) return;

            string speakerId = _output.LobbyPlayerId;
            if (speakerId != _boundLobbyPlayerId)
            {
                _boundLobbyPlayerId = speakerId;
                ResetSpeakerState();
            }

            // 🍃 No controller (lobby) or idle output — voice plays flat and dry.
            // The game ending mid-muffle must not carry the muffle into the lobby either.
            if (_owner == null || string.IsNullOrEmpty(speakerId))
            {
                _output.SetAudible(true);
                EnterMode(VoiceMode.Radio);
                return;
            }

            // Every frame, so a living listener never catches the first syllables of a dead speaker.
            _output.SetAudible(_owner.IsAudibleToLocal(speakerId));

            // Radio (dead to dead): flat and dry, like the lobby. Watched (the contributor a ghost spectates): flat too,
            // but with the echo and muffle of their own space, as if standing beside them; the spatial state already
            // judges with the watched contributor as the listener. Every mode switch starts from a clean slate.
            // Loudspeaker beats Watched and Spatial: the voice comes ONLY out of the horns, for every listener, with no
            // train/off-train difference (the output handles range, directivity and the megaphone colour itself).
            Transform horn = null;
            VoiceMode mode = _owner.IsHeardAsRadio(speakerId) ? VoiceMode.Radio
                : _owner.TryGetSpeakerLoudspeakerHorn(speakerId, out horn) ? VoiceMode.Loudspeaker
                : _owner.IsWatchedSpeaker(speakerId) ? VoiceMode.Watched
                : VoiceMode.Spatial;
            EnterMode(mode);
            if (mode == VoiceMode.Radio) return;

            if (mode == VoiceMode.Loudspeaker)
            {
                _output.Anchor.SetPositionAndRotation(horn.position, horn.rotation);
                _output.SetSpatialBlend(1f);
                ApplyRoute(VoiceRoute.Loudspeaker);
                ApplyCutoff(_openCutoffHz, _occlusionTransitionSeconds);
                return;
            }

            if (mode == VoiceMode.Spatial)
            {
                // 📍 Every frame: the anchor must not lag behind a moving avatar.
                bool hasAvatar = _owner.TryGetSpeakerMouthPosition(speakerId, out var mouth);
                if (hasAvatar) _output.Anchor.position = mouth;
                _output.SetSpatialBlend(hasAvatar ? 1f : 0f);
            }

            _checkTimer -= Time.deltaTime;
            if (_checkTimer > 0f) return;
            _checkTimer = _checkInterval;

            if (!_owner.TryGetSpatialState(speakerId, out var state)) return;

            ApplyRoute(ResolveRoute(state));
            ApplyCutoff(ResolveCutoff(state), state.IsWarmthSevered ? _severanceTransitionSeconds : _occlusionTransitionSeconds);
        }

        /// <summary>Switches between radio, watched and 3D handling; a switch resets route, muffle and spatial blend.</summary>
        private void EnterMode(VoiceMode mode)
        {
            if (_lastMode != mode)
            {
                ResetSpeakerState();
                _lastMode = mode;
            }
            if (mode != VoiceMode.Spatial) _output.SetSpatialBlend(0f);
        }

        // Severance overrides the space-based choice; train echo would only get in the way then.
        private static VoiceRoute ResolveRoute(VoiceSpatialState state)
        {
            if (state.IsWarmthSevered) return VoiceRoute.Severed;
            return state.SpeakerOnTrain ? VoiceRoute.TrainEcho : VoiceRoute.Dry;
        }

        private void ApplyRoute(VoiceRoute route)
        {
            if (_lastRoute == route) return;
            _lastRoute = route;
            _output.SetRoute(route);
        }

        // Barriers don't stack, the densest wins; stacking would turn into unreadable mush.
        private float ResolveCutoff(VoiceSpatialState state)
        {
            float cutoff = _openCutoffHz;
            if (state.IsOccluded) cutoff = Mathf.Min(cutoff, _occludedCutoffHz);
            if (state.IsWarmthSevered) cutoff = Mathf.Min(cutoff, _severedCutoffHz);
            if (state.IsFrostMuffled) cutoff = Mathf.Min(cutoff, _frostCutoffHz);
            return cutoff;
        }

        private void ApplyCutoff(float targetCutoff, float transitionSeconds)
        {
            if (Mathf.Approximately(_lastCutoff, targetCutoff)) return;
            _lastCutoff = targetCutoff;
            _output.SetLowpass(targetCutoff, transitionSeconds);
        }
    }
}
