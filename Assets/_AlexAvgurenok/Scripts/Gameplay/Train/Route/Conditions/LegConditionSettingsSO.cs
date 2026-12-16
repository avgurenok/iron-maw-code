using System;
using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Leg conditions (Settings/LegConditions/LegConditions.asset, referenced by LegRulesSO): the list (network index = list index),
    /// which legs always run Normal, the reroll price and sounds, and the numbers behind the board's static sheet.
    /// </summary>
    [CreateAssetMenu(fileName = "LegConditions", menuName = "IRON MAW/Route/Leg Condition Settings")]
    public class LegConditionSettingsSO : ScriptableObject
    {
        [Tooltip("Every condition. The first one is Normal (the fallback). Append only: the index is sent over the network.")]
        [SerializeField] private LegConditionSO[] _conditions = Array.Empty<LegConditionSO>();
        [Tooltip("Legs before this one always run Normal (0 = tutorial, 1 = the first real leg). Rerolls (paid) are separate: FirstRevisableLeg.")]
        [SerializeField, Min(0)] private int _firstRolledLeg = 2;
        [Tooltip("Paid revisions are taken from this leg on (0 = tutorial: shown, but the board refuses; 1 = the first real leg: Normal by default, a paid revision changes it).")]
        [SerializeField, Min(0)] private int _firstRevisableLeg = 1;

        [Header("Reroll (hold RMB on the condition sheet)")]
        [SerializeField, Min(0.2f)] private float _rerollHoldSeconds = 1.5f;
        [Tooltip("First reroll at a station, before the shop's price inflation.")]
        [SerializeField, Min(0)] private int _rerollBasePrice = 40;
        [Tooltip("Each reroll at the same station costs this many times the previous one.")]
        [SerializeField, Min(1f)] private float _rerollGrowth = 1.6f;
        [SerializeField, Min(1)] private int _rerollMaxPrice = 999;
        [Tooltip("Server reach check from the player to the board, m.")]
        [SerializeField, Min(1f)] private float _maxReach = 4.5f;
        [Tooltip("Under the crosshair when the wallet can't pay.")]
        [SerializeField] private string _insufficientNotice = "INSUFFICIENT FUNDS.";
        [SerializeField] private string _lockedNotice = "THE ADVISORY IS FINAL. THE CARRIER HAS DEPARTED.";
        [Tooltip("Under the crosshair when a revision is attempted on a leg before the first revisable one (the tutorial).")]
        [SerializeField] private string _notRevisableNotice = "LEG 1 CONDITIONS ARE NOT SUBJECT TO REVISION.";

        [Header("Static sheet (weather numbers, formerly the fax conditions sheet)")]
        [SerializeField] private int _baseTemperatureF = -14;
        [Tooltip("Degrees colder per +1.0 of route heat loss.")]
        [SerializeField, Min(0f)] private float _degreesFPerHeatLoss = 60f;
        [SerializeField, Min(0)] private int _temperatureJitterF = 2;
        [SerializeField] private int _coldestF = -58;
        [Tooltip("Threat word thresholds (ELEVATED, HIGH, SEVERE) of the owl x hunter pressure vs leg 1.")]
        [SerializeField] private Vector3 _threatThresholds = new(1.15f, 1.6f, 2.2f);

        public LegConditionSO[] Conditions => _conditions;
        public int Count => _conditions.Length;
        public int FirstRolledLeg => _firstRolledLeg;
        public int FirstRevisableLeg => _firstRevisableLeg;
        public string NotRevisableNotice => _notRevisableNotice;
        public float RerollHoldSeconds => _rerollHoldSeconds;
        public float MaxReach => _maxReach;
        public string InsufficientNotice => _insufficientNotice;
        public string LockedNotice => _lockedNotice;
        public int BaseTemperatureF => _baseTemperatureF;
        public float DegreesFPerHeatLoss => _degreesFPerHeatLoss;
        public int TemperatureJitterF => _temperatureJitterF;
        public int ColdestF => _coldestF;
        public Vector3 ThreatThresholds => _threatThresholds;

        /// <summary>The Normal condition (index 0); null only when the list is empty.</summary>
        public LegConditionSO Normal => _conditions.Length > 0 ? _conditions[0] : null;

        public LegConditionSO Get(int index) =>
            index >= 0 && index < _conditions.Length && _conditions[index] != null ? _conditions[index] : Normal;

        public int IndexOf(string key)
        {
            for (int i = 0; i < _conditions.Length; i++)
                if (_conditions[i] != null && string.Equals(_conditions[i].Key, key, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        /// <summary>Price of the reroll after <paramref name="rerolls"/> at this station, before inflation.</summary>
        public int RerollBasePriceAfter(int rerolls) =>
            LegConditionRules.RerollPrice(_rerollBasePrice, _rerollGrowth, rerolls, 1f, _rerollMaxPrice);

        public int RerollPrice(int rerolls, float inflation) =>
            LegConditionRules.RerollPrice(_rerollBasePrice, _rerollGrowth, rerolls, inflation, _rerollMaxPrice);

#if UNITY_EDITOR
        public void EditorSetConditions(LegConditionSO[] conditions) => _conditions = conditions;
#endif
    }
}
