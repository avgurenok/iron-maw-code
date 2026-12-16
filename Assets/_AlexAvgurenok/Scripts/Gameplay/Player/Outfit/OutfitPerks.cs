using System;
using System.Collections.Generic;
using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// The permanent bonus a paid outfit piece gives while worn (meta shop). Data on the OutfitPieceSO; the receipt
    /// text (MetaShopItemSO _pros/_cons) must say the same. Same pattern as HatPerks: each player system reads its own
    /// field through PlayerOutfitSync.Perks on the machine that simulates it: max health and cigarette heal on the
    /// server (max health also on the owner's HUD), sprint stamina on the owner, start items on the server;
    /// phase 4: damage taken and monster attention on the server, carry penalty on the owner, coat fog pierce on every client.
    /// Neutral values (0 / 1 / none) = no effect; the starters keep them.
    /// </summary>
    [Serializable]
    public class OutfitPerks
    {
        [Tooltip("Added to PlayerHealth max health (100 base). Every machine computes it from the synced outfit.")]
        [SerializeField, Range(0, 100)] private int _maxHealthBonus;
        [Tooltip("Sprint stamina drain x this (0.85 = 15 % slower). Multiplies with the hat and the held item weight.")]
        [SerializeField, Range(0.3f, 1f)] private float _sprintDrainMultiplier = 1f;
        [Tooltip("Cigarette heal x this (1.4 = 30 -> 42 HP).")]
        [SerializeField, Range(1f, 3f)] private float _cigaretteHealMultiplier = 1f;
        [Tooltip("Issued into a pocket once per run, right after the intro manual and the contributor card. Empty = nothing.")]
        [SerializeField] private HeldItemBase _startItem;

        [Header("Hard bonuses (phase 4)")]
        [Tooltip("The coat is drawn through fog for every machine (ForgottenAppearance swaps the coat renderers to its Coat Pierce material).")]
        [SerializeField] private bool _coatPiercesFog;
        [Tooltip("Server: damage taken x this (1.25 = +25 %), frost ticks included; instant kills (devour, void) and debug damage are not scaled.")]
        [SerializeField, Range(0.5f, 2f)] private float _damageTakenMultiplier = 1f;
        [Tooltip("Owner: the held item weight penalty (walk speed and stamina drain, not pickup hold) x this (0.4 = 60 % less).")]
        [SerializeField, Range(0f, 1f)] private float _heavyCarryPenaltyScale = 1f;
        [Tooltip("Server: monster attention (ThreatAttention): notice ranges and target weight x this, spawn/notice delays and attack pauses / this. Persecutor ignores it.")]
        [SerializeField, Range(1f, 2f)] private float _monsterAttention = 1f;

        [Header("Belt slot (phase 5)")]
        [Tooltip("Owner: extra belt pocket for one Small item (behind, below the Back slot). Taking the piece off re-homes the belt item: free pocket, else hand, else floor.")]
        [SerializeField, Range(0, 1)] private int _extraBeltSlots;

        public int MaxHealthBonus => _maxHealthBonus;
        public float SprintDrainMultiplier => _sprintDrainMultiplier;
        public float CigaretteHealMultiplier => _cigaretteHealMultiplier;
        public HeldItemBase StartItem => _startItem;
        public bool CoatPiercesFog => _coatPiercesFog;
        public float DamageTakenMultiplier => _damageTakenMultiplier;
        public float HeavyCarryPenaltyScale => _heavyCarryPenaltyScale;
        public float MonsterAttention => _monsterAttention;
        public int ExtraBeltSlots => _extraBeltSlots;

        /// <summary>Phase-3 values neutral (no perk set yet): the Setup Outfits builder may fill its defaults.</summary>
        public bool IsNeutral => _maxHealthBonus == 0 && Mathf.Approximately(_sprintDrainMultiplier, 1f)
            && Mathf.Approximately(_cigaretteHealMultiplier, 1f) && _startItem == null;

        /// <summary>Phase-4 (hard) values neutral: filled separately, so tuned phase-3 values are never wiped.</summary>
        public bool IsHardNeutral => !_coatPiercesFog && Mathf.Approximately(_damageTakenMultiplier, 1f)
            && Mathf.Approximately(_heavyCarryPenaltyScale, 1f) && Mathf.Approximately(_monsterAttention, 1f);

#if UNITY_EDITOR
        public void EditorSet(int maxHealthBonus, float sprintDrain, float cigaretteHeal, HeldItemBase startItem)
        {
            _maxHealthBonus = maxHealthBonus;
            _sprintDrainMultiplier = sprintDrain;
            _cigaretteHealMultiplier = cigaretteHeal;
            _startItem = startItem;
        }

        public void EditorSetHard(bool coatPiercesFog, float damageTaken, float heavyCarryPenalty, float monsterAttention)
        {
            _coatPiercesFog = coatPiercesFog;
            _damageTakenMultiplier = damageTaken;
            _heavyCarryPenaltyScale = heavyCarryPenalty;
            _monsterAttention = monsterAttention;
        }

        public void EditorSetBelt(int extraBeltSlots) => _extraBeltSlots = extraBeltSlots;
#endif
    }

    /// <summary>All worn pieces' perks folded together: bonuses add, multipliers multiply, start items in slot order.</summary>
    public readonly struct OutfitPerkSet
    {
        [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
        public static readonly OutfitPerkSet None = new(0, 1f, 1f, Array.Empty<HeldItemBase>(), false, 1f, 1f, 1f, 0);

        public readonly int MaxHealthBonus;
        public readonly float SprintDrainMultiplier;
        public readonly float CigaretteHealMultiplier;
        public readonly IReadOnlyList<HeldItemBase> StartItems;
        public readonly bool CoatPiercesFog;
        public readonly float DamageTakenMultiplier;
        public readonly float HeavyCarryPenaltyScale;
        public readonly float MonsterAttention;
        public readonly int ExtraBeltSlots;

        private OutfitPerkSet(int maxHealthBonus, float sprintDrain, float cigaretteHeal, IReadOnlyList<HeldItemBase> startItems,
            bool coatPiercesFog, float damageTaken, float heavyCarryPenalty, float monsterAttention, int extraBeltSlots)
        {
            MaxHealthBonus = maxHealthBonus;
            SprintDrainMultiplier = sprintDrain;
            CigaretteHealMultiplier = cigaretteHeal;
            StartItems = startItems;
            CoatPiercesFog = coatPiercesFog;
            DamageTakenMultiplier = damageTaken;
            HeavyCarryPenaltyScale = heavyCarryPenalty;
            MonsterAttention = monsterAttention;
            ExtraBeltSlots = extraBeltSlots;
        }

        /// <summary>Folds the pieces <paramref name="outfit"/> picks from <paramref name="catalog"/> (null catalog = None).</summary>
        public static OutfitPerkSet Resolve(OutfitCatalogSO catalog, PlayerOutfit outfit)
        {
            if (catalog == null) return None;
            int health = 0, belt = 0;
            float drain = 1f, heal = 1f, damage = 1f, carry = 1f, attention = 1f;
            bool pierce = false;
            List<HeldItemBase> items = null;
            foreach (OutfitSlot slot in Slots)
            {
                OutfitPieceSO piece = catalog.Get(slot, outfit[slot]);
                OutfitPerks perks = piece != null ? piece.Perks : null;
                if (perks == null) continue;
                health += perks.MaxHealthBonus;
                drain *= perks.SprintDrainMultiplier;
                heal *= perks.CigaretteHealMultiplier;
                if (perks.StartItem != null) (items ??= new List<HeldItemBase>()).Add(perks.StartItem);
                pierce |= perks.CoatPiercesFog;
                damage *= perks.DamageTakenMultiplier;
                carry *= perks.HeavyCarryPenaltyScale;
                attention *= perks.MonsterAttention;
                belt += perks.ExtraBeltSlots;
            }
            return new OutfitPerkSet(health, drain, heal, items != null ? items : Array.Empty<HeldItemBase>(),
                pierce, damage, carry, attention, belt);
        }

        [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
        private static readonly OutfitSlot[] Slots = { OutfitSlot.Uniform, OutfitSlot.Boots, OutfitSlot.Face };

        public override string ToString()
        {
            var names = new System.Text.StringBuilder();
            foreach (HeldItemBase item in StartItems) names.Append(names.Length > 0 ? "," : string.Empty).Append(item != null ? item.name : "-");
            return $"hp+{MaxHealthBonus} drain x{SprintDrainMultiplier:0.00} cig x{CigaretteHealMultiplier:0.00} items=[{(names.Length > 0 ? names : "-")}] " +
                $"pierce={(CoatPiercesFog ? 1 : 0)} dmg x{DamageTakenMultiplier:0.00} carry x{HeavyCarryPenaltyScale:0.00} attn x{MonsterAttention:0.00} belt={ExtraBeltSlots}";
        }
    }
}
