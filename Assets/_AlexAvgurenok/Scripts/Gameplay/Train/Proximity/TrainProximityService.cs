using Avgurenok.API;
using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Server-authoritative distance of each player from the train plus a discrete tier
    /// (Safe/Warning/Danger/...) with downgrade hysteresis. Single source of truth for hunter
    /// spawning: subscribe to OnPlayerSustainedTier.
    ///
    /// Distance is measured to the WHOLE consist body (see TrainDistanceSampler), not one point under
    /// the nose, otherwise a player in the rear car counts as "far". The body is sampled ONCE per tick.
    ///
    /// Results go into NetworkVariables on the player's PlayerTrainProximity, which all clients read
    /// for local FX/audio without extra RPCs. Lives on the game scene and registers in IRuntimeRegistry,
    /// since it depends on the session's TrainAuthority and players.
    /// </summary>
    [DefaultExecutionOrder(100)] // After TrainAuthority (-600) and PlayerComponentsContainer (-100).
    public class TrainProximityService : MonoBehaviour, ITrainProximityService
    {
        [Header("Config")]
        [SerializeField, RequiredValue] private TrainProximityConfig _config;

        [Header("Tick Rate")]
        [Tooltip(
            "How often (seconds) the server recomputes each player's distance/tier. Tiers change slowly " +
            "(tens of meters) and NetworkVariable traffic costs bandwidth; 0.2 s = 5 Hz is plenty for discrete " +
            "events. Continuous FX are computed locally on the client (TrainWarmthDirector), not from this value.")]
        [SerializeField, Min(0.02f)] private float _serverTickInterval = 0.2f;

        public TrainProximityConfig Config => _config;

        public event Action<string, int, float> OnPlayerSustainedTier;
        public event Action<string, int, int> OnPlayerTierChanged;

        /// <summary>
        /// Server-only raw state per LobbyPlayerId; only its results are replicated via PlayerTrainProximity.
        /// Keyed by LobbyPlayerId (not ClientId/instance) so it survives a reconnect on a new NetworkObject.
        /// </summary>
        private sealed class PlayerTrackingState
        {
            public PlayerTrainProximity Proximity;
            public int LastTier;
            public float SecondsInCurrentTierOrWorse;
        }

        private readonly Dictionary<string, PlayerTrackingState> _stateByLobbyId = new();

        // Reverse index so Unregister can find the lobby id without GetComponent on a despawning object.
        private readonly Dictionary<PlayerTrainProximity, string> _lobbyIdByProximity = new();

        private TrainAuthority _trainAuthority;
        private IRuntimeRegistry _runtimeRegistry;
        private IDisposable _playerSubscription;
        private IDisposable _trainSubscription;
        private float _tickTimer;

        // Reused body sample buffer; the train shape is shared by all players within a tick.
        private Vector3[] _bodySamples;

        private void Awake()
        {
            _runtimeRegistry = ServiceLocator.Resolve<IRuntimeRegistry>();
            _runtimeRegistry.Register(this); // Indexed both as ITrainProximityService and as the concrete type.

            _bodySamples = new Vector3[Mathf.Max(2, _config.TrainBodySampleCount)];
        }

        private void OnEnable()
        {
            _trainSubscription = _runtimeRegistry.Slot<TrainAuthority>().Bind(authority => { _trainAuthority = authority; return () => _trainAuthority = null; });

            _playerSubscription = _runtimeRegistry.Subscribe<PlayerTrainProximity>(
                onAdd: HandlePlayerProximityRegistered,
                onRemove: HandlePlayerProximityUnregistered);
        }

        private void OnDisable()
        {
            _trainSubscription?.Dispose();
            _trainSubscription = null;
            _playerSubscription?.Dispose();
            _playerSubscription = null;
        }

        private void OnDestroy()
        {
            _runtimeRegistry?.Unregister(this);
        }

        private void HandlePlayerProximityRegistered(PlayerTrainProximity proximity)
        {
            var container = PlayerComponentsContainer.Of(proximity);
            if (container == null)
            {
                Debug.LogError(
                    $"[{nameof(TrainProximityService)}] PlayerTrainProximity on '{proximity.name}' has no " +
                    $"owning PlayerComponentsContainer — cannot resolve identity, player won't be tracked.", proximity);
                return;
            }

            if (container.IsIdentityResolved)
            {
                RegisterTrackedPlayer(container.LobbyPlayerId, proximity);
                return;
            }

            // Identity not resolved yet; wait for the event once.
            container.OnIdentityResolved += HandleIdentityResolvedLate;

            void HandleIdentityResolvedLate(PlayerComponentsContainer resolved)
            {
                container.OnIdentityResolved -= HandleIdentityResolvedLate;
                if (proximity != null) RegisterTrackedPlayer(resolved.LobbyPlayerId, proximity);
            }
        }

        private void RegisterTrackedPlayer(string lobbyPlayerId, PlayerTrainProximity proximity)
        {
            _lobbyIdByProximity[proximity] = lobbyPlayerId;
            _stateByLobbyId[lobbyPlayerId] = new PlayerTrackingState
            {
                Proximity = proximity,
                LastTier = 0,
                SecondsInCurrentTierOrWorse = 0f,
            };
        }

        private void HandlePlayerProximityUnregistered(PlayerTrainProximity proximity)
        {
            if (_lobbyIdByProximity.Remove(proximity, out string lobbyPlayerId))
                _stateByLobbyId.Remove(lobbyPlayerId);
        }

        private void Update()
        {
            if (NetworkManager.Singleton == null || !NetworkManager.Singleton.IsListening) return;
            if (!NetworkManager.Singleton.IsServer) return;
            if (_trainAuthority == null) return;

            _tickTimer += Time.deltaTime;
            if (_tickTimer < _serverTickInterval) return;

            float elapsedSinceLastTick = _tickTimer;
            _tickTimer = 0f;

            int sampleCount = TrainDistanceSampler.SampleBody(
                _trainAuthority, _config.TrainBodyLengthMeters, _config.OffsetAnchorAlongBody, _bodySamples);
            if (sampleCount < 2) return;

            foreach (var kvp in _stateByLobbyId)
                ServerTickPlayer(kvp.Key, kvp.Value, sampleCount, elapsedSinceLastTick);
        }

        private void ServerTickPlayer(string lobbyPlayerId, PlayerTrackingState state, int sampleCount, float deltaTime)
        {
            if (state.Proximity == null) return; // Despawned between tick and removal event.

            var relative = TrainDistanceSampler.Resolve(_bodySamples, sampleCount, state.Proximity.transform.position);

            // Two axes: tier from effective distance (player-controlled), lag independently.
            float distance = TrainDistanceSampler.ToEffectiveDistance(
                relative, _config.AheadAllowanceMultiplier, _config.BehindAllowanceMultiplier);

            state.Proximity.Server_SetDistance(distance);
            state.Proximity.Server_SetLag(relative.BehindMeters, _config.ResolveLagState(relative.BehindMeters));

            ServerApplyTier(lobbyPlayerId, state, distance, deltaTime);
        }

        private void ServerApplyTier(string lobbyPlayerId, PlayerTrackingState state, float distance, float deltaTime)
        {
            int newTier = ResolveTierWithHysteresis(distance, state.LastTier);

            if (newTier != state.LastTier)
            {
                int previousTier = state.LastTier;
                state.LastTier = newTier;

                state.Proximity.Server_SetTier(newTier);
                OnPlayerTierChanged?.Invoke(lobbyPlayerId, previousTier, newTier);
            }

            // Counts consecutive seconds outside Safe, NOT seconds in this specific tier.
            if (newTier > 0) state.SecondsInCurrentTierOrWorse += deltaTime;
            else state.SecondsInCurrentTierOrWorse = 0f;

            state.Proximity.Server_SetSecondsInCurrentTierOrWorse(state.SecondsInCurrentTierOrWorse);
            OnPlayerSustainedTier?.Invoke(lobbyPlayerId, newTier, state.SecondsInCurrentTierOrWorse);
        }

        /// <summary>
        /// Tiers rise immediately, any number of levels per tick. They fall at most one level per tick and only
        /// once distance drops below the current threshold minus hysteresis — preventing border flicker and
        /// sticking on an inflated tier after a teleport, while still passing through every intermediate tier.
        /// </summary>
        private int ResolveTierWithHysteresis(float distance, int previousTier)
        {
            var tiers = _config.Tiers;

            // Rising: strictest tier whose threshold is crossed, no hysteresis.
            int risingTier = 0;
            for (int i = 0; i < tiers.Count; i++)
            {
                if (distance >= tiers[i].MinDistance) risingTier = i + 1;
                else break;
            }

            if (risingTier >= previousTier) return risingTier;

            // Falling: at most one tier per tick, hysteresis against the current tier's threshold.
            float previousTierThreshold = tiers[previousTier - 1].MinDistance;
            float downgradeThreshold = previousTierThreshold - _config.DowngradeHysteresisMeters;

            return distance < downgradeThreshold ? previousTier - 1 : previousTier;
        }

        public float GetDistance(string lobbyPlayerId) =>
            _stateByLobbyId.TryGetValue(lobbyPlayerId, out var state) && state.Proximity != null
                ? state.Proximity.DistanceMeters
                : 0f;

        public int GetTier(string lobbyPlayerId) =>
            _stateByLobbyId.TryGetValue(lobbyPlayerId, out var state) && state.Proximity != null
                ? state.Proximity.TierIndex
                : 0;
    }
}
