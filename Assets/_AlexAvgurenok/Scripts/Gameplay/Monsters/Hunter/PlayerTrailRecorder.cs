using Avgurenok.API;
using System;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Server-only recorder of this player's off-train path into a FootstepTrail — the data
    /// TrailHunter walks. Records by distance moved, not by footstep events, so jumps and
    /// ledge climbs land in the trail exactly as they happened.
    ///
    /// Lives on the PlayerPrefab root, since the trail position is the body position. At "home" (Safe tier,
    /// train, or a warming station) the whole trail is erased and the hunter has nowhere left to go.
    /// </summary>
    [DefaultExecutionOrder(-90)]
    public class PlayerTrailRecorder : NetworkBehaviour, IRuntimable
    {
        [Tooltip("Seconds a node stays walkable for the monster. Must cover the longest trail / monster speed.")]
        [SerializeField] private float _huntableLifetimeSeconds = 400f;

        [Tooltip("A new node every N meters. Denser than a footstep so the monster moves smoothly.")]
        [SerializeField, Min(0.05f)] private float _nodeSpacingMeters = 0.3f;

        /// <summary>Server-only, null on clients.</summary>
        public FootstepTrail Trail { get; private set; }

        /// <summary>Tier 0 from TrainProximityService — the single source of truth for "home".</summary>
        public bool IsInSafeTier => _proximity == null || _proximity.TierIndex <= 0;

        public bool IsOnTrain => _train != null && _train.IsInsideAnyBoardingZone(transform.position);

        /// <summary>Server-only. Home: Safe tier, the train, or under a warming station roof.</summary>
        public bool IsHome => IsInSafeTier || IsOnTrain || (_warmth != null && _warmth.IsWarming);

        /// <summary>Whether the trail owner is alive. The dead are neither hunted nor counted as company.</summary>
        public bool IsAlive => _health != null && !_health.IsDead;

        public PlayerComponentsContainer Player { get; private set; }

        private PlayerTrainProximity _proximity;
        private PlayerWarmth _warmth;
        private PlayerHealth _health;
        private TrainAuthority _train;
        private Vector3 _lastRecordedPosition;
        private bool _hasFirstNode;

        private readonly Lazy<IRuntimeRegistry> _registry =
            new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        private IDisposable _trainSubscription;

        // The trail is world points; a rebase would turn its next step into a 1 km segment (instant hunt eligibility).
        private void Awake() => WorldOrigin.Subscribe(this, delta => Trail?.Shift(delta));

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();

            Player = PlayerComponentsContainer.Of(this);
            _proximity = Player.TrainProximity;
            _warmth = Player.Warmth;
            _health = Player.Health;
            _registry.Value.Register(this);

            _trainSubscription = _registry.Value.Slot<TrainAuthority>().Bind(train => { _train = train; return () => _train = null; });

            if (IsServer)
                Trail = new FootstepTrail { HuntableLifetimeSeconds = _huntableLifetimeSeconds };
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();

            _trainSubscription?.Dispose();
            _registry.Value.Unregister(this);
        }

        private void Update()
        {
            if (!IsServer || Trail == null) return;
            Server_TickTrail();
        }

        private void Server_TickTrail()
        {
            // Back home: drop the whole trail at once, so a returning player never finds the
            // hunter still mid-path behind them. Edge-triggered via NodeCount.
            if (IsHome || !IsAlive)
            {
                if (Trail.NodeCount > 0) Trail.Clear();
                _hasFirstNode = false;
                return;
            }

            if (!IsOnTrain) RecordIfMovedEnough();
            Trail.TrimAged(Time.time);
        }

        private void RecordIfMovedEnough()
        {
            Vector3 position = transform.position;

            if (!_hasFirstNode)
            {
                Trail.RecordStep(position, Time.time);
                _lastRecordedPosition = position;
                _hasFirstNode = true;
                return;
            }

            if ((position - _lastRecordedPosition).sqrMagnitude < _nodeSpacingMeters * _nodeSpacingMeters)
            {
                Trail.TouchHead(Time.time);
                return;
            }

            Trail.RecordStep(position, Time.time);
            _lastRecordedPosition = position;
        }
    }
}