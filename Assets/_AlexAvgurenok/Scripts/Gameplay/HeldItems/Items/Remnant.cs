﻿using UnityEngine;
using UnityEngine.Serialization;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Sellable loot: anything human-made the crew carries to a Repository's altar well for money (AltarIntake).
    /// Prefabs live in Prefabs/HeldItems/Remnants; the value is per prefab.
    /// </summary>
    public partial class Remnant : HeldItemBase
    {
        [Header("Remnant")]
        [Tooltip("Money the altar issues for this item.")]
        [SerializeField, Min(0), FormerlySerializedAs("_vouchers")] private int _money = 1;

        [Tooltip("Per-item price spread: each spawned copy is worth base x (1 +/- this), like Lethal Company scrap.")]
        [SerializeField, Range(0f, 0.5f)] private float _priceSpread = 0.15f;

        private int _rolled = -1;

        // Fuel value lives on HeldItemBase: by material, deliberately not tied to the money.
        /// <summary>Rolled price (x the anomaly multiplier). Deterministic from the NetworkObjectId, so every peer agrees without syncing.</summary>
        public int Money
        {
            get
            {
                int money = BaseMoney;
                return money <= 0 || !IsAnomalous ? money : Mathf.Max(1, Mathf.RoundToInt(money * AnomalyValueMultiplier));
            }
        }

        private int BaseMoney
        {
            get
            {
                if (_rolled >= 0) return _rolled;
                if (_money <= 0 || _priceSpread <= 0f) return _money;
                var netObject = NetworkObject;
                if (netObject == null || !netObject.IsSpawned) return _money;
                var rng = new System.Random(unchecked((int)(netObject.NetworkObjectId * 2654435761UL)));
                float factor = 1f + ((float)rng.NextDouble() * 2f - 1f) * _priceSpread;
                _rolled = Mathf.Max(1, Mathf.RoundToInt(_money * factor));
                return _rolled;
            }
        }
    }
}
