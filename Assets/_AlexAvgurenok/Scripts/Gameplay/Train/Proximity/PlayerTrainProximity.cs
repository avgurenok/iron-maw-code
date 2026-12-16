using Avgurenok.API;
using System;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Lives on the player prefab and only holds/replicates what TrainProximityService computes each tick.
    ///
    /// Two independent axes that must not be mixed:
    ///   • Tier — how far the player wandered; a gradient they control. Drives cold, silence, the hunter.
    ///   • Lag — the train leaving without you. With the train faster than running, the gap grows on its
    ///     own, so it's only a binary alarm for the crew (brake, hook), never the hunter on top.
    /// </summary>
    [DefaultExecutionOrder(-100)]
    public class PlayerTrainProximity : NetworkBehaviour, IRuntimable
    {
        // Written only by the server (TrainProximityService), read by everyone.
        private readonly NetworkVariable<float> _distanceMeters = new(0f,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<int> _tierIndex = new(0,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Server);

        // Seconds continuously in this tier OR worse — the only signal safe to hang a monster spawn on.
        private readonly NetworkVariable<float> _secondsInCurrentTierOrWorse = new(0f,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Server);

        // Second axis. Replicated to all because the main consumers are teammates on the train,
        // who pull the brake and fire the hook.
        private readonly NetworkVariable<float> _behindMeters = new(0f,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Server);

        private readonly NetworkVariable<int> _lagState = new(0,
            NetworkVariableReadPermission.Everyone,
            NetworkVariableWritePermission.Server);

        /// <summary>Effective distance including direction cost; the tier is computed from it.</summary>
        public float DistanceMeters => _distanceMeters.Value;

        /// <summary>0 = Safe (inside the first threshold), increasing with severity.</summary>
        public int TierIndex => _tierIndex.Value;

        /// <summary>Seconds continuously outside Safe; resets on returning to Safe.</summary>
        public float SecondsInCurrentTierOrWorse => _secondsInCurrentTierOrWorse.Value;

        /// <summary>Meters behind the tail of the train; 0 if beside or ahead.</summary>
        public float BehindMeters => _behindMeters.Value;

        /// <summary>Lag state, computed by the server from config thresholds.</summary>
        public TrainLagState LagState => (TrainLagState)_lagState.Value;

        /// <summary>Fires on every client on tier change. Args: previousTier, newTier.</summary>
        public event Action<int, int> OnTierChanged;

        /// <summary>Fires on every client on lag state change. Args: previous, new.</summary>
        public event Action<TrainLagState, TrainLagState> OnLagStateChanged;

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();

            ServiceLocator.Resolve<IRuntimeRegistry>().Register(this);

            // -= before += keeps this idempotent if NGO double-spawns without a despawn (hard reconnect).
            _tierIndex.OnValueChanged -= HandleTierValueChanged;
            _tierIndex.OnValueChanged += HandleTierValueChanged;

            _lagState.OnValueChanged -= HandleLagValueChanged;
            _lagState.OnValueChanged += HandleLagValueChanged;
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();

            _tierIndex.OnValueChanged -= HandleTierValueChanged;
            _lagState.OnValueChanged -= HandleLagValueChanged;

            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry)) registry.Unregister(this);
        }

        private void HandleTierValueChanged(int previousTier, int newTier) => OnTierChanged?.Invoke(previousTier, newTier);

        private void HandleLagValueChanged(int previous, int current) =>
            OnLagStateChanged?.Invoke((TrainLagState)previous, (TrainLagState)current);

        /// <summary>Server-only; called only by TrainProximityService.</summary>
        internal void Server_SetDistance(float distanceMeters)
        {
            if (!IsServer) return;
            _distanceMeters.Value = distanceMeters;
        }

        /// <summary>Server-only; called only by TrainProximityService.</summary>
        internal void Server_SetTier(int tierIndex)
        {
            if (!IsServer) return;
            _tierIndex.Value = tierIndex;
        }

        /// <summary>Server-only; called only by TrainProximityService.</summary>
        internal void Server_SetSecondsInCurrentTierOrWorse(float seconds)
        {
            if (!IsServer) return;
            _secondsInCurrentTierOrWorse.Value = seconds;
        }

        /// <summary>Server-only; called only by TrainProximityService.</summary>
        internal void Server_SetLag(float behindMeters, TrainLagState state)
        {
            if (!IsServer) return;
            _behindMeters.Value = behindMeters;
            _lagState.Value = (int)state;
        }
    }
}