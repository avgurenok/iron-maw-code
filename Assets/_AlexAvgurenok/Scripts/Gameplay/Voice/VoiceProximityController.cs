using Avgurenok.API;
using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Raw spatial facts for one speaker relative to the local listener — no audio
    /// decisions here, just "who is where and in what state". VoicePlayerAudioLink
    /// turns this into mixer/filter values.
    /// </summary>
    public readonly struct VoiceSpatialState
    {
        public readonly bool SpeakerOnTrain;
        public readonly bool ListenerOnTrain;
        public readonly bool SpeakerFrozen;
        public readonly bool ListenerFrozen;
        public readonly bool SpeakerSevered;
        public readonly bool ListenerSevered;

        public VoiceSpatialState(bool speakerOnTrain, bool listenerOnTrain,
                                 bool speakerFrozen = false, bool listenerFrozen = false,
                                 bool speakerSevered = false, bool listenerSevered = false)
        {
            SpeakerOnTrain = speakerOnTrain;
            ListenerOnTrain = listenerOnTrain;
            SpeakerFrozen = speakerFrozen;
            ListenerFrozen = listenerFrozen;
            SpeakerSevered = speakerSevered;
            ListenerSevered = listenerSevered;
        }

        /// <summary>Listener and speaker are on opposite sides of the hull — voice should be occluded.</summary>
        public bool IsOccluded => SpeakerOnTrain != ListenerOnTrain;

        /// <summary>
        /// Symmetric: a frozen player sounds muffled AND hears others muffled. One frozen side is enough.
        /// </summary>
        public bool IsFrostMuffled => SpeakerFrozen || ListenerFrozen;

        /// <summary>
        /// XOR, not OR (unlike frost): if both are past the threshold together they must still coordinate.
        /// The effect signals that the link degrades BETWEEN players, when one stayed by the fire and one did not.
        /// </summary>
        public bool IsWarmthSevered => SpeakerSevered != ListenerSevered;
    }

    /// <summary>
    /// Single point of control for proximity voice chat atmosphere.
    /// Does NOT own general SFX — only resolves "where is this speaker relative to
    /// the train and the listener", for VoicePlayerAudioLink to act on. 🎙️
    ///
    /// Resolves speakers via IPlayerRegistry: LobbyPlayerId (it rides in the voice stream's
    /// UserData) → PlayerComponentsContainer. Local player found the same way, since
    /// PlayerController/CameraController are only registered for the local player,
    /// but PlayerComponentsContainer is registered for everyone.
    /// </summary>
    public class VoiceProximityController : MonoBehaviour, IRuntimable
    {
        [Header("Config")]
        [Tooltip("Same asset as TrainProximityService; supplies SeveredTierIndex so the voice degradation " +
                 "threshold stays in sync with the hunter spawn threshold.")]
        [SerializeField, RequiredValue] private TrainProximityConfig _proximityConfig;

        [Tooltip("Mouth height above the player pivot, in meters; where the 3D voice comes from.")]
        [SerializeField] private float _mouthHeight = 1.6f;

        private readonly Lazy<IRuntimeRegistry> _registry =
            new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        private IDisposable _localPlayerSubscription;
        private IDisposable _trainSubscription;

        private PlayerComponentsContainer _localPlayerContainer;
        private TrainAuthority _trainAuthority;

        private void OnEnable()
        {
            _registry.Value.Register(this);

            _localPlayerSubscription = _registry.Value.Subscribe<PlayerComponentsContainer>(
                onAdd: TryClaimAsLocalPlayer,
                onRemove: container => { if (_localPlayerContainer == container) _localPlayerContainer = null; });

            _trainSubscription = _registry.Value.Slot<TrainAuthority>().Bind(train => { _trainAuthority = train; return () => _trainAuthority = null; });
        }

        private void OnDisable()
        {
            _registry.Value.Unregister(this);
            _localPlayerSubscription?.Dispose();
            _trainSubscription?.Dispose();
        }

        private void TryClaimAsLocalPlayer(PlayerComponentsContainer container)
        {
            // 🧍 PlayerComponentsContainer is registered for every player — filter by owner.
            if (container.PlayerController != null && container.PlayerController.IsOwner)
                _localPlayerContainer = container;
        }

        /// <summary>
        /// Resolves the speaker via their LobbyPlayerId. Reverb depends on the
        /// SPEAKER's space; occlusion — on the two sides DIFFERING; frost — on either side
        /// being frozen; severance — on exactly one side having lost the train's warmth. 🎙️📐
        /// </summary>
        public bool TryGetSpatialState(string speakerLobbyPlayerId, out VoiceSpatialState state)
        {
            state = default;
            if (_trainAuthority == null || _localPlayerContainer == null) return false;
            if (!TryResolveSpeakerContainer(speakerLobbyPlayerId, out var speaker)) return false;

            state = BuildState(speaker.transform.position, IsFrozen(speaker), IsSevered(speaker));
            return true;
        }

        /// <summary>
        /// Generic overload for any world sound source (e.g. footsteps). speakerSevered is always false:
        /// world sounds already go through the world bus that TrainWarmthAudio muffles, so it would apply twice.
        /// </summary>
        public bool TryGetSpatialState(Vector3 sourceWorldPosition, out VoiceSpatialState state)
        {
            state = default;
            if (_trainAuthority == null || _localPlayerContainer == null) return false;

            state = BuildState(sourceWorldPosition, speakerFrozen: false, speakerSevered: false);
            return true;
        }

        private VoiceSpatialState BuildState(Vector3 sourcePosition, bool speakerFrozen, bool speakerSevered)
        {
            PlayerComponentsContainer listener = Listener;
            return new VoiceSpatialState(
                speakerOnTrain: _trainAuthority.IsInsideAnyBoardingZone(sourcePosition),
                listenerOnTrain: _trainAuthority.IsInsideAnyBoardingZone(listener.transform.position),
                speakerFrozen: speakerFrozen,
                listenerFrozen: IsFrozen(listener),
                speakerSevered: speakerSevered,
                listenerSevered: IsSevered(listener));
        }

        /// <summary>
        /// Whose ears the local machine hears with: the local player's, or, while its ghost spectates, the watched
        /// contributor's (the audio listener rides on the camera, so 3D follows by itself; this covers the effects).
        /// </summary>
        private PlayerComponentsContainer Listener =>
            PlayerGhost.LocalSpectateTarget != null ? PlayerGhost.LocalSpectateTarget : _localPlayerContainer;

        /// <summary>
        /// True when the speaker sounds "in the head" (2D, dry, unmuffled) instead of from its avatar: the dead talk to
        /// the dead over a radio that reaches across the whole map, like the lobby.
        /// </summary>
        public bool IsHeardAsRadio(string speakerLobbyPlayerId)
        {
            if (_localPlayerContainer == null || !TryResolveSpeakerContainer(speakerLobbyPlayerId, out var speaker)) return false;
            return IsDead(speaker) && IsDead(_localPlayerContainer);
        }

        /// <summary>
        /// True for the contributor the local ghost spectates: heard 2D, yet with the echo and muffle of their own space
        /// (TryGetSpatialState then compares them with themself: same space, their frost, no severance).
        /// </summary>
        public bool IsWatchedSpeaker(string speakerLobbyPlayerId) =>
            PlayerGhost.LocalSpectateTarget != null
            && TryResolveSpeakerContainer(speakerLobbyPlayerId, out var speaker)
            && speaker == PlayerGhost.LocalSpectateTarget;

        // IsFreezingOrFrozen, not IsFrozen: the voice must muffle along with the freeze ramp.
        private static bool IsFrozen(PlayerComponentsContainer container) =>
            container != null && container.FrozenState != null && container.FrozenState.IsFreezingOrFrozen;

        // TierIndex is replicated to everyone, so remote severance is known locally without an RPC.
        // Lagging behind is NOT severance even at a critical tier: the lagging player must still be
        // able to call for the brake or hook, since only the crew can save them.
        private bool IsSevered(PlayerComponentsContainer container)
        {
            if (container == null || container.TrainProximity == null) return false;
            if (container.TrainProximity.LagState != TrainLagState.None) return false;

            return container.TrainProximity.TierIndex >= _proximityConfig.SeveredTierIndex;
        }

        /// <summary>
        /// The dead (ghosts included) talk only among themselves: a living listener does not hear a dead speaker, while
        /// the dead hear everyone. True when there is no avatar to judge by (lobby).
        /// </summary>
        public bool IsAudibleToLocal(string speakerLobbyPlayerId)
        {
            if (_localPlayerContainer == null || !TryResolveSpeakerContainer(speakerLobbyPlayerId, out var speaker)) return true;
            return !IsDead(speaker) || IsDead(_localPlayerContainer);
        }

        private static bool IsDead(PlayerComponentsContainer container) =>
            container != null && container.Health != null && container.Health.IsSpawned && container.Health.IsDead;

        /// <summary>
        /// Voice origin: avatar position plus mouth height. Returns false when there is no avatar
        /// (lobby, menus, not spawned yet), in which case the voice plays non-spatial.
        /// </summary>
        public bool TryGetSpeakerMouthPosition(string speakerLobbyPlayerId, out Vector3 position)
        {
            position = default;
            if (!TryResolveSpeakerContainer(speakerLobbyPlayerId, out var speaker)) return false;
            position = speaker.transform.position + Vector3.up * _mouthHeight;
            return true;
        }

        /// <summary>
        /// Horn mouth of the Carrier loudspeaker the speaker operates right now (the operator NetVar is replicated, so
        /// every client resolves it locally). False when they operate nothing or another kind of station.
        /// </summary>
        public bool TryGetSpeakerLoudspeakerHorn(string speakerLobbyPlayerId, out Transform horn)
        {
            horn = null;
            if (!TryResolveSpeakerContainer(speakerLobbyPlayerId, out var speaker) || !speaker.IsSpawned) return false;
            if (OperableStations.FindOperatedBy(speaker.OwnerClientId) is not LoudspeakerMount mount) return false;
            horn = mount.HornPoint;
            return horn != null;
        }

        private bool TryResolveSpeakerContainer(string speakerLobbyPlayerId, out PlayerComponentsContainer container)
        {
            container = null;
            if (string.IsNullOrEmpty(speakerLobbyPlayerId)) return false;

            if (!_registry.Value.TryGetFirst<IPlayerRegistry>(out var playerRegistry))
            {
                // Called from LateUpdate: the registry is legitimately gone during shutdown, session leave
                // and menu return, and Application.quitting can fire after it is torn down. Not an error.
                return false;
            }
            return playerRegistry.TryResolveContainer(speakerLobbyPlayerId, out container);
        }
    }
}