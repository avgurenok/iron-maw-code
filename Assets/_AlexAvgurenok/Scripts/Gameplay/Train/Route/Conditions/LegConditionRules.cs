using System.Collections.Generic;
using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Pure rules of leg conditions (unit-testable without a scene): the weighted first roll of a station, the no-repeat
    /// shuffle bag of rerolls and the reroll price.
    /// </summary>
    public static class LegConditionRules
    {
        public const string StreamPrefix = "LegCondition.";

        /// <summary>Index of the first sheet at a station: Normal before the first rolled leg, else by weight.</summary>
        public static int RollFirst(LegConditionSettingsSO settings, int leg, DeterministicRNG rng)
        {
            float pick = rng.NextFloat();
            if (settings == null || settings.Count == 0 || leg < settings.FirstRolledLeg) return 0;
            float total = 0f;
            for (int i = 0; i < settings.Count; i++) total += WeightOf(settings, i);
            if (total <= 0f) return 0;
            pick *= total;
            for (int i = 0; i < settings.Count; i++)
            {
                pick -= WeightOf(settings, i);
                if (pick < 0f) return i;
            }
            return 0;
        }

        private static float WeightOf(LegConditionSettingsSO settings, int index)
        {
            LegConditionSO condition = settings.Conditions[index];
            return condition != null ? Mathf.Max(0f, condition.Weight) : 0f;
        }

        /// <summary>Every condition but <paramref name="current"/> (Normal included).</summary>
        public static void Refill(List<int> bag, int count, int current)
        {
            bag.Clear();
            for (int i = 0; i < count; i++)
                if (i != current) bag.Add(i);
        }

        /// <summary>
        /// Next reroll: a random pick out of the bag (removed from it); an empty bag is refilled first with everything
        /// but the current condition, so a reroll never shows the same sheet again. -1 when there is nothing else.
        /// </summary>
        public static int DrawFromBag(List<int> bag, int count, int current, DeterministicRNG rng)
        {
            bag.Remove(current);
            if (bag.Count == 0) Refill(bag, count, current);
            if (bag.Count == 0) return -1;
            int slot = rng.Range(0, bag.Count);
            int pick = bag[slot];
            bag.RemoveAt(slot);
            return pick;
        }

        /// <summary>base x growth^rerolls x inflation, rounded, clamped to [1, max].</summary>
        public static int RerollPrice(int basePrice, float growth, int rerolls, float inflation, int max) =>
            Mathf.Clamp(Mathf.RoundToInt(basePrice * Mathf.Pow(Mathf.Max(1f, growth), Mathf.Max(0, rerolls)) * Mathf.Max(0f, inflation)),
                1, Mathf.Max(1, max));
    }
}
