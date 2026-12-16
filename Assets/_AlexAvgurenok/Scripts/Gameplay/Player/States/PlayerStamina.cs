using System;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Sprint stamina: drains while running, recovers otherwise. On depletion fires OnExhausted
    /// and locks sprinting until stamina recovers past _recoveryThreshold.
    /// Recovery is intentionally slower while walking to punish over-sprinting.
    /// </summary>
    public class PlayerStamina : MonoBehaviour
    {
        [Header("Stamina")]
        [SerializeField] private float _maxStamina = 10f;

        [Tooltip("Units drained per second while sprinting.")]
        [SerializeField] private float _drainRate = 1f;

        [Tooltip("Units drained once per successful jump from any state. Must exceed drainRate x jump airtime (~0.8 s), otherwise bunny hopping beats plain running.")]
        [SerializeField, Min(0f)] private float _jumpCost = 1.5f;

        [Tooltip("Seconds after landing from a jump during which stamina does not recover (recovery is also blocked in the air).")]
        [SerializeField, Min(0f)] private float _postJumpRecoveryLock = 0.7f;

        [Tooltip("Units recovered per second while idle or crouching.")]
        [SerializeField] private float _recoveryRateAtRest = 2f;

        [Tooltip("Units recovered per second while walking (intentionally slower than rest).")]
        [SerializeField] private float _recoveryRateMoving = 0.8f;

        [Tooltip("Fraction of max stamina required to exit the Exhausted state and allow sprinting again.")]
        [SerializeField, Range(0f, 1f)] private float _recoveryThreshold = 0.25f;

        [Tooltip("Recovery multiplier while Exhausted, so the lockout doesn't drag on.")]
        [SerializeField, Min(1f)] private float _exhaustedRecoveryMultiplier = 1.5f;

        [Header("HUD (canvas pixels, 640x360 reference = 1 px of the 360p RT)")]
        [SerializeField] private Vector2 _hudAnchor = new(0f, 0f);
        [Tooltip("Ring center. Sits right of the health heart (x 6-22).")]
        [SerializeField] private Vector2 _hudOffset = new(86f, 16f);
        [Tooltip("Outer diameter. The 10x11 runner + 2 px gap + ring needs at least ~22.")]
        [SerializeField, Min(8)] private int _hudDiameter = 20;
        [SerializeField, Min(1)] private int _hudThickness = 2;
        [SerializeField] private Color _hudColor = new(0.73f, 0.67f, 0.49f, 1f); // HUD muted yellow, same as the loadout slots
        [SerializeField] private Color _hudTrackColor = new(0.73f, 0.67f, 0.49f, 0.15f);
        [SerializeField] private Color _hudExhaustedColor = new(0.62f, 0.1f, 0.08f, 1f);
        [Tooltip("Alternates with the default color while adrenaline is active.")]
        [SerializeField] private Color _hudBoostedColor = new(0.36f, 0.6f, 0.38f, 1f);
        [SerializeField, Min(0.1f)] private float _hudBlinkHz = 4f;
        [Tooltip("Seconds at full stamina before the ring hides.")]
        [SerializeField, Min(0f)] private float _hudHideDelay = 1f;

        private StaminaIndicator _hud;

        public float Current { get; private set; }
        public float Normalized => Current / _maxStamina;
        public bool IsExhausted { get; private set; }

        /// <summary>Fired once when stamina reaches zero.</summary>
        public event Action OnExhausted;

        /// <summary>Fired once when stamina recovers past _recoveryThreshold after exhaustion.</summary>
        public event Action OnRecovered;

        private float _recoveryLock;
        private AdrenalinBoostState _adrenalinBoost;
        private HeldItemController _heldItems;
        private PlayerHatWearer _hatWearer;
        private PlayerOutfitSync _outfit;

        private void Awake()
        {
            Current = _maxStamina;
            PlayerComponentsContainer player = PlayerComponentsContainer.Of(this);
            _adrenalinBoost = player.AdrenalinBoost;
            _heldItems = player.HeldItems;
            _hatWearer = player.HatWearer;
            _outfit = player.Outfit;
        }

        /// <summary>Local owner only.</summary>
        public void CreateHud(Camera camera)
        {
            if (_hud != null || camera == null) return;
            _hud = StaminaIndicator.Create(camera, this, _adrenalinBoost, _hudAnchor, _hudOffset, _hudDiameter, _hudThickness,
                _hudColor, _hudTrackColor, _hudExhaustedColor, _hudBoostedColor, _hudBlinkHz, _hudHideDelay);
        }

        public void DestroyHud()
        {
            if (_hud != null) Destroy(_hud.gameObject);
            _hud = null;
        }

        /// <summary>Cheat (PlayerCheats.InfiniteStamina): sprinting costs no stamina. Local to each machine.</summary>
        [NoAutoStaticsCleanup]
        public static bool CheatInfinite { get; set; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics() => CheatInfinite = false;

        /// <summary>Call every frame while the player is sprinting.</summary>
        public void Drain(float deltaTime) => DrainUnits(_drainRate * deltaTime, false);

        /// <summary>Call once when a jump actually leaves the ground. Costs stamina and blocks recovery until landing + lock.</summary>
        public void DrainJump()
        {
            DrainUnits(_jumpCost, true);
            _recoveryLock = float.PositiveInfinity;
        }

        /// <summary>Call once when a jump lands: starts the post-landing recovery lock.</summary>
        public void NotifyJumpLanded() => _recoveryLock = _postJumpRecoveryLock;

        private void Update()
        {
            if (_recoveryLock > 0f && !float.IsPositiveInfinity(_recoveryLock)) _recoveryLock -= Time.deltaTime;
        }

        /// <param name="allowDebt">A jump may push stamina below zero (credit): the debt must be recovered before sprinting unlocks.</param>
        private void DrainUnits(float units, bool allowDebt)
        {
            if (IsExhausted || CheatInfinite) return;

            float drainMultiplier = _adrenalinBoost != null ? _adrenalinBoost.StaminaDrainMultiplier : 1f;
            HeldItemBase hand = _heldItems != null ? _heldItems.HandItem : null;
            if (hand != null)
                drainMultiplier *= ItemWeightRules.Instance.StaminaDrainMultiplier(hand, _outfit != null ? _outfit.Perks.HeavyCarryPenaltyScale : 1f);
            if (_hatWearer != null) drainMultiplier *= _hatWearer.Perks.SprintDrainMultiplier;
            if (_outfit != null) drainMultiplier *= _outfit.Perks.SprintDrainMultiplier;
            float next = Current - units * drainMultiplier;
            Current = allowDebt ? next : Mathf.Max(0f, next);
            if (Current > 0f) return;

            IsExhausted = true;
            OnExhausted?.Invoke();
        }

        /// <summary>Call every frame while the player is idle or crouching.</summary>
        public void RecoverAtRest(float deltaTime) => Recover(_recoveryRateAtRest, deltaTime);

        /// <summary>Call every frame while the player is walking.</summary>
        public void RecoverWhileMoving(float deltaTime) => Recover(_recoveryRateMoving, deltaTime);

        private void Recover(float rate, float deltaTime)
        {
            if (_recoveryLock > 0f) return;
            float recoveryMultiplier = _adrenalinBoost != null ? _adrenalinBoost.StaminaRecoveryMultiplier : 1f;
            if (IsExhausted) recoveryMultiplier *= _exhaustedRecoveryMultiplier;
            Current = Mathf.Min(_maxStamina, Current + rate * recoveryMultiplier * deltaTime);

            if (IsExhausted && Current >= _maxStamina * _recoveryThreshold)
            {
                IsExhausted = false;
                OnRecovered?.Invoke();
            }
        }
    }
}