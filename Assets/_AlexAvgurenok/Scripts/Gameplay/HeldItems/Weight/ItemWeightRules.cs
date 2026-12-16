using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Single place that turns an item's weight (kg) into gameplay: E hold time to pick up a Big item, walk speed and
    /// sprint stamina drain while it is in hand. Each effect lerps from its Light value at LightKg to its Heavy value
    /// at HeavyKg (clamped), shaped by the curve. Small items are weightless here unless ApplyToSmall is on.
    /// Asset: Settings/ItemWeightRules (Preloaded Assets), read through Instance.
    /// </summary>
    [CreateAssetMenu(fileName = "ItemWeightRules", menuName = "IRON MAW/Item Weight Rules")]
    public class ItemWeightRules : PreloadedSettings<ItemWeightRules>
    {
        [Header("Weight range")]
        [Tooltip("At or below this weight an item gets the Light values, kg.")]
        [SerializeField, Min(0f)] private float _lightKg = 5f;
        [Tooltip("At or above this weight an item gets the Heavy values, kg. The harpoon launcher should sit here.")]
        [SerializeField, Min(0.1f)] private float _heavyKg = 60f;
        [Tooltip("Maps the normalized weight (0 light .. 1 heavy) to effect strength. Linear by default.")]
        [SerializeField] private AnimationCurve _response = AnimationCurve.Linear(0f, 0f, 1f, 1f);
        [Tooltip("Small items also slow, drain and need a hold. Off: Small items ignore weight.")]
        [SerializeField] private bool _applyToSmall;

        [Header("Pickup hold (E), seconds; Big items only")]
        [SerializeField, Min(0f)] private float _pickupHoldLight = 0.35f;
        [SerializeField, Min(0f)] private float _pickupHoldHeavy = 1.6f;

        [Header("Walk speed multiplier in hand")]
        [SerializeField, Range(0.1f, 1f)] private float _speedLight = 0.92f;
        [SerializeField, Range(0.1f, 1f)] private float _speedHeavy = 0.5f;

        [Header("Sprint stamina drain multiplier in hand")]
        [SerializeField, Min(1f)] private float _staminaDrainLight = 1.1f;
        [SerializeField, Min(1f)] private float _staminaDrainHeavy = 1.6f;

        /// <summary>Seconds E must be held to pick the item up; 0 = instant.</summary>
        public float PickupHoldSeconds(HeldItemBase item) =>
            item.Size == ItemSize.Big ? Evaluate(item.WeightKg, _pickupHoldLight, _pickupHoldHeavy) : 0f;

        /// <summary>
        /// Walk speed multiplier while the item is in hand (1 = no effect). <paramref name="penaltyScale"/> shrinks the
        /// slowdown (outfit perk HeavyCarryPenaltyScale: 0.4 turns 0.5 into 0.8).
        /// </summary>
        public float SpeedMultiplier(HeldItemBase item, float penaltyScale = 1f) =>
            Affects(item) ? 1f - (1f - Evaluate(item.WeightKg, _speedLight, _speedHeavy)) * penaltyScale : 1f;

        /// <summary>Sprint stamina drain multiplier while the item is in hand (1 = no effect); penaltyScale as above.</summary>
        public float StaminaDrainMultiplier(HeldItemBase item, float penaltyScale = 1f) =>
            Affects(item) ? 1f + (Evaluate(item.WeightKg, _staminaDrainLight, _staminaDrainHeavy) - 1f) * penaltyScale : 1f;

        private bool Affects(HeldItemBase item) => item != null && (item.Size == ItemSize.Big || _applyToSmall);

        private float Evaluate(float kg, float light, float heavy)
        {
            float t = Mathf.InverseLerp(_lightKg, Mathf.Max(_lightKg + 0.01f, _heavyKg), kg);
            return Mathf.LerpUnclamped(light, heavy, Mathf.Clamp01(_response.Evaluate(t)));
        }
    }
}
