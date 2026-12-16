using System;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Replicated curse of an anomalous Remnant. Everything the owner needs before the settings asset is reachable
    /// (value, weight, pickup hold, sticky time) rides here, so every peer agrees from the first frame.
    /// </summary>
    public struct AnomalyState : INetworkSerializeByMemcpy, IEquatable<AnomalyState>
    {
        public AnomalyType Type;
        /// <summary>Altar value x ValuePercent / 100.</summary>
        public ushort ValuePercent;
        /// <summary>Weight x WeightPercent / 100.</summary>
        public ushort WeightPercent;
        public byte HoldTenths;
        public byte StickySeconds;

        public bool Equals(AnomalyState other) => Type == other.Type && ValuePercent == other.ValuePercent
            && WeightPercent == other.WeightPercent && HoldTenths == other.HoldTenths && StickySeconds == other.StickySeconds;

        public override bool Equals(object obj) => obj is AnomalyState other && Equals(other);
        public override int GetHashCode() => HashCode.Combine(Type, ValuePercent, WeightPercent, HoldTenths, StickySeconds);
    }

    /// <summary>Anomalous (cursed) Remnant state. Server sets it; AnomalousRemnant (added on every peer) does the rest.</summary>
    public partial class Remnant
    {
        private readonly NetworkVariable<AnomalyState> _anomaly = new(default,
            NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        // Server: the curse currently works (carried, or aboard / within the off-train grace). Drives the outline pulse.
        private readonly NetworkVariable<bool> _curseActive = new(false,
            NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private AnomalyState _pendingAnomaly;
        private AnomalousRemnant _anomalyView;

        public AnomalyType Anomaly => _anomaly.Value.Type;
        public bool IsAnomalous => _anomaly.Value.Type != AnomalyType.None;
        public bool IsCurseActive => _curseActive.Value;
        public AnomalousRemnant AnomalyView => _anomalyView;
        public float StickySeconds => _anomaly.Value.StickySeconds;

        private float AnomalyValueMultiplier => _anomaly.Value.ValuePercent / 100f;
        protected override float WeightScale => IsAnomalous ? _anomaly.Value.WeightPercent / 100f : 1f;
        protected override float MinPickupHoldSeconds => IsAnomalous ? _anomaly.Value.HoldTenths / 10f : 0f;
        public override bool RefusesVoluntaryDrop => _anomalyView != null && _anomalyView.Owner_IsStuck;
        public override void OnVoluntaryDropRefused() { if (_anomalyView != null) _anomalyView.Owner_ExplainStuck(); }

        /// <summary>
        /// Server: curses this item. Before Spawn (LandmarkLootSpawner) the state is held and published in
        /// OnNetworkSpawn, so it travels in the spawn payload; after Spawn (cheats) it replicates at once.
        /// </summary>
        public void Server_SetAnomaly(AnomalyType type, AnomalySettingsSO settings, float valueRoll)
        {
            var state = new AnomalyState { Type = type };
            if (type != AnomalyType.None)
            {
                if (settings == null)
                {
                    Debug.LogError($"[{nameof(Remnant)}] {name}: no AnomalySettingsSO, anomaly {type} refused.", this);
                    return;
                }
                if (Size != ItemSize.Big) Debug.LogWarning($"[{nameof(Remnant)}] {name} is not a Big item; anomalies should be.", this);
                Vector2 value = settings.ValueMultiplier;
                state.ValuePercent = (ushort)Mathf.Clamp(Mathf.RoundToInt(Mathf.Lerp(value.x, value.y, valueRoll) * 100f), 100, ushort.MaxValue);
                state.WeightPercent = (ushort)Mathf.Clamp(Mathf.RoundToInt(settings.For(type).WeightScale * 100f), 100, ushort.MaxValue);
                state.HoldTenths = (byte)Mathf.Clamp(Mathf.RoundToInt(settings.PickupHoldSeconds * 10f), 0, byte.MaxValue);
                state.StickySeconds = (byte)Mathf.Clamp(Mathf.RoundToInt(settings.StickySeconds), 0, byte.MaxValue);
            }

            if (!IsSpawned)
            {
                _pendingAnomaly = state;
                return;
            }
            if (!IsServer) return;
            _anomaly.Value = state;
        }

        internal void Server_SetCurseActive(bool active)
        {
            if (IsServer && _curseActive.Value != active) _curseActive.Value = active;
        }

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            if (IsServer && _pendingAnomaly.Type != AnomalyType.None)
            {
                _anomaly.Value = _pendingAnomaly;
                _pendingAnomaly = default;
            }
            _anomaly.OnValueChanged += OnAnomalyChanged;
            ApplyAnomaly();
        }

        public override void OnNetworkDespawn()
        {
            _anomaly.OnValueChanged -= OnAnomalyChanged;
            if (_anomalyView != null) Destroy(_anomalyView);
            _anomalyView = null;
            base.OnNetworkDespawn();
        }

        private void OnAnomalyChanged(AnomalyState previous, AnomalyState current) => ApplyAnomaly();

        private void ApplyAnomaly()
        {
            if (!IsAnomalous)
            {
                if (_anomalyView != null) Destroy(_anomalyView);
                _anomalyView = null;
                return;
            }
            if (_anomalyView == null) _anomalyView = gameObject.AddComponent<AnomalousRemnant>();
            _anomalyView.Bind(this);
        }
    }
}
