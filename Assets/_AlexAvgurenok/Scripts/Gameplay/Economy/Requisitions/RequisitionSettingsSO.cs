using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Numbers of the Institute requisitions (one task per leg, printed after the conditions sheet): how often each
    /// kind is picked, how many items it asks for and what it pays. Formulas live in RequisitionRules.
    /// </summary>
    [CreateAssetMenu(fileName = "RequisitionSettings", menuName = "IRON MAW/Economy/Requisition Settings")]
    public class RequisitionSettingsSO : ScriptableObject
    {
        [Serializable]
        public struct RemnantEntry
        {
            public Remnant Prefab;
            [Tooltip("English name printed on the sheet (translated through ru.txt). Max 16 characters.")]
            public string Label;
            [Min(0f)] public float Weight;
        }

        [Header("Pick")]
        [Tooltip("Share of requisitions asking for a set of identical Remnants; the rest is split among meat, frost and notes.")]
        [SerializeField, Range(0f, 1f)] private float _remnantShare = 0.5f;
        [SerializeField, Min(0f)] private float _meatWeight = 0.4f;
        [SerializeField, Min(0f)] private float _frostWeight = 0.3f;
        [SerializeField, Min(0f)] private float _notesWeight = 0.3f;
        [Tooltip("Text variants per kind (PaperSheetArt has this many).")]
        [SerializeField, Min(1)] private int _presets = 3;

        [Header("Identical Remnants")]
        [SerializeField, Min(1)] private int _remnantCount = 3;
        [SerializeField] private RemnantEntry[] _remnants = Array.Empty<RemnantEntry>();
        [Tooltip("Money = flat + this x the base value of all asked items.")]
        [SerializeField, Min(0)] private int _remnantFlatMoney = 45;
        [SerializeField, Min(0f)] private float _remnantMoneyPerBase = 0.75f;
        [Tooltip("Rate % = flat + this x the base value of one item (rarer, pricier Remnants pay more).")]
        [SerializeField, Min(0f)] private float _remnantFlatRate = 2f;
        [SerializeField, Min(0f)] private float _remnantRatePerBase = 0.035f;
        [Tooltip("The leg gives in a little: chance that a waiting landmark Remnant of the ordered leg becomes the asked kind (hashed per spot).")]
        [SerializeField, Range(0f, 1f)] private float _favorLandmarkChance = 0.12f;
        [Tooltip("Same for field (forest) Remnants of the ordered leg; there are far more of them, so keep it small.")]
        [SerializeField, Range(0f, 1f)] private float _favorFieldChance = 0.05f;
        [Tooltip("Same for frost field center Remnants of the ordered leg: few, guarded by ice, so a bigger share.")]
        [SerializeField, Range(0f, 1f)] private float _favorFrostChance = 0.25f;

        [Header("Meat")]
        [SerializeField] private Vector2Int _meatCount = new(7, 9);
        [SerializeField, Min(0)] private int _meatMoneyPerItem = 20;
        [SerializeField, Min(0f)] private float _meatRatePerItem = 0.6f;

        [Header("Frost field center items")]
        [SerializeField] private Vector2Int _frostCount = new(2, 4);
        [SerializeField, Min(0)] private int _frostFlatMoney = 15;
        [SerializeField, Min(0)] private int _frostMoneyPerItem = 55;
        [SerializeField, Min(0f)] private float _frostFlatRate = 1f;
        [SerializeField, Min(0f)] private float _frostRatePerItem = 2.5f;

        [Header("Trash trail notes")]
        [SerializeField] private Vector2Int _notesCount = new(10, 13);
        [SerializeField, Min(0)] private int _notesMoneyPerItem = 12;
        [SerializeField, Min(0f)] private float _notesRatePerItem = 0.5f;

        public float RemnantShare => _remnantShare;
        public int Presets => _presets;
        public int RemnantCount => _remnantCount;
        public RemnantEntry[] Remnants => _remnants;
        public float FavorLandmarkChance => _favorLandmarkChance;
        public float FavorFieldChance => _favorFieldChance;
        public float FavorFrostChance => _favorFrostChance;

        public float Weight(RequisitionType type) => type switch
        {
            RequisitionType.Meat => _meatWeight,
            RequisitionType.FrostCenter => _frostWeight,
            RequisitionType.TrailNotes => _notesWeight,
            _ => 0f,
        };

        public Vector2Int Count(RequisitionType type) => type switch
        {
            RequisitionType.Meat => _meatCount,
            RequisitionType.FrostCenter => _frostCount,
            RequisitionType.TrailNotes => _notesCount,
            _ => new Vector2Int(_remnantCount, _remnantCount),
        };

        /// <summary>Bonus money and permanent rate % for <paramref name="count"/> items (baseValue: one Remnant's base money).</summary>
        public void Reward(RequisitionType type, int count, int baseValue, out int money, out int ratePercent)
        {
            float rate;
            switch (type)
            {
                case RequisitionType.Meat:
                    money = _meatMoneyPerItem * count;
                    rate = _meatRatePerItem * count;
                    break;
                case RequisitionType.FrostCenter:
                    money = _frostFlatMoney + _frostMoneyPerItem * count;
                    rate = _frostFlatRate + _frostRatePerItem * count;
                    break;
                case RequisitionType.TrailNotes:
                    money = _notesMoneyPerItem * count;
                    rate = _notesRatePerItem * count;
                    break;
                default:
                    money = _remnantFlatMoney + Mathf.RoundToInt(_remnantMoneyPerBase * baseValue * count);
                    rate = _remnantFlatRate + _remnantRatePerBase * baseValue;
                    break;
            }
            ratePercent = Mathf.Max(1, Mathf.RoundToInt(rate));
        }

#if UNITY_EDITOR
        public void EditorSetRemnants(RemnantEntry[] entries) => _remnants = entries;
#endif
    }
}
