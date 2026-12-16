using System;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// The small bonus a worn hat gives (the look is the main point). Data on the Hat prefab; each player system reads
    /// its own field through PlayerHatWearer.Perks, on the machine that simulates it: heat loss on the server, sprint
    /// stamina and walk speed on the owner, the Owl's blow on the server. 1 / 0 = no effect.
    /// </summary>
    [Serializable]
    public class HatPerks
    {
        [NoAutoStaticsCleanup]
        public static readonly HatPerks None = new();

        [Tooltip("Heat loss away from warmth x this (0.8 = 20 % slower).")]
        [SerializeField, Range(0.3f, 1f)] private float _heatLossMultiplier = 1f;
        [Tooltip("Sprint stamina drain x this (0.8 = 20 % slower).")]
        [SerializeField, Range(0.3f, 1f)] private float _sprintDrainMultiplier = 1f;
        [Tooltip("Walking speed x this (1.06 = 6 % faster). Running and crouching are unchanged.")]
        [SerializeField, Range(1f, 1.3f)] private float _walkSpeedMultiplier = 1f;
        [Tooltip("Chance that a lethal Owl strike on an unhurt wearer only wounds (OwlSurvivedDamage) and stuns instead.")]
        [SerializeField, Range(0f, 1f)] private float _owlSurviveChance;

        public float HeatLossMultiplier => _heatLossMultiplier;
        public float SprintDrainMultiplier => _sprintDrainMultiplier;
        public float WalkSpeedMultiplier => _walkSpeedMultiplier;
        public float OwlSurviveChance => _owlSurviveChance;
    }
}
