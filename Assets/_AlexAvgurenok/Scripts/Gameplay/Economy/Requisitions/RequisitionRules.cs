using System;
using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>What a requisition asks for. Sent as a byte: append only.</summary>
    public enum RequisitionType : byte
    {
        None,
        /// <summary>N identical Remnants of one prefab.</summary>
        Remnants,
        Meat,
        /// <summary>Any items spawned in the center of a frost field of the leg.</summary>
        FrostCenter,
        /// <summary>Trash trail note sheets of the leg.</summary>
        TrailNotes,
    }

    /// <summary>One requisition: printed at <c>Station - 1</c>, filled in the well of <see cref="Station"/>.</summary>
    public struct Requisition
    {
        public RequisitionType Type;
        public int Count;
        /// <summary>Remnants: NetworkObject.PrefabIdHash of the asked prefab.</summary>
        public uint PrefabHash;
        /// <summary>Remnants: English name for the sheet.</summary>
        public string Label;
        public int Money;
        public int RatePercent;
        public int Preset;
        /// <summary>Station whose well takes the items; leg loot must come from leg Station - 1.</summary>
        public int Station;

        public bool IsValid => Type != RequisitionType.None && Count > 0;
        public int Leg => Station - 1;

        public override string ToString() =>
            $"{Type} x{Count}{(Label != null ? $" ({Label})" : "")} at station {Station}: ${Money}, +{RatePercent}% for good";
    }

    /// <summary>
    /// Pure pick of a requisition, deterministic from the world seed and the station: half of them ask for identical
    /// Remnants (may repeat), the other half for meat, frost field center items or trail notes (never the same of
    /// those twice in a row). <paramref name="available"/> says how many items of a kind the leg really holds;
    /// a kind the leg cannot satisfy shrinks to what exists or yields to another kind.
    /// </summary>
    public static class RequisitionRules
    {
        [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
        private static readonly RequisitionType[] Rare = { RequisitionType.Meat, RequisitionType.FrostCenter, RequisitionType.TrailNotes };

        public static Requisition Pick(RequisitionSettingsSO settings, ulong seed, int fromStation, RequisitionType previous,
            Func<RequisitionType, int> available)
        {
            var rng = new DeterministicRNG(DeterministicRNG.Derive(seed, $"Requisition.{fromStation}"));
            int preset = rng.Range(0, Mathf.Max(1, settings.Presets));
            bool remnant = rng.NextFloat() < settings.RemnantShare;
            RequisitionType first = remnant ? RequisitionType.Remnants : PickRare(settings, rng, previous);

            var result = new Requisition { Preset = preset, Station = fromStation + 1 };
            if (first != RequisitionType.Remnants && first != RequisitionType.None)
            {
                // The picked kind, then the other allowed rare kinds, then Remnants.
                if (TryFill(settings, rng, first, available, ref result)) return result;
                foreach (RequisitionType other in Rare)
                    if (other != first && other != previous && TryFill(settings, rng, other, available, ref result)) return result;
            }
            FillRemnants(settings, rng, ref result);
            return result;
        }

        private static RequisitionType PickRare(RequisitionSettingsSO settings, DeterministicRNG rng, RequisitionType previous)
        {
            float total = 0f;
            foreach (RequisitionType t in Rare) if (t != previous) total += settings.Weight(t);
            if (total <= 0f) return RequisitionType.Remnants;
            float pick = rng.NextFloat() * total;
            foreach (RequisitionType t in Rare)
            {
                if (t == previous) continue;
                pick -= settings.Weight(t);
                if (pick < 0f) return t;
            }
            return RequisitionType.Remnants;
        }

        private static bool TryFill(RequisitionSettingsSO settings, DeterministicRNG rng, RequisitionType type,
            Func<RequisitionType, int> available, ref Requisition result)
        {
            if (settings.Weight(type) <= 0f) return false;
            Vector2Int range = settings.Count(type);
            int count = rng.Range(range.x, range.y + 1);
            int exists = available != null ? available(type) : int.MaxValue;
            // Never ask for more than the leg holds; below the minimum the kind is not worth printing.
            if (exists < range.x) return false;
            count = Mathf.Min(count, exists);
            settings.Reward(type, count, 0, out int money, out int rate);
            result.Type = type;
            result.Count = count;
            result.Money = money;
            result.RatePercent = rate;
            return true;
        }

        private static void FillRemnants(RequisitionSettingsSO settings, DeterministicRNG rng, ref Requisition result)
        {
            RequisitionSettingsSO.RemnantEntry[] entries = settings.Remnants;
            float total = 0f;
            foreach (var e in entries) total += e.Prefab != null ? e.Weight : 0f;
            float pick = rng.NextFloat() * total;
            RequisitionSettingsSO.RemnantEntry chosen = default;
            foreach (var e in entries)
            {
                if (e.Prefab == null) continue;
                chosen = e;
                pick -= e.Weight;
                if (pick < 0f) break;
            }
            if (chosen.Prefab == null)
            {
                Debug.LogError($"[{nameof(RequisitionRules)}] {settings.name} has no Remnant entries; no requisition.", settings);
                result.Type = RequisitionType.None;
                return;
            }
            int baseValue = chosen.Prefab.Money; // prefab: the unrolled base value
            settings.Reward(RequisitionType.Remnants, settings.RemnantCount, baseValue, out int money, out int rate);
            result.Type = RequisitionType.Remnants;
            result.Count = settings.RemnantCount;
            result.PrefabHash = chosen.Prefab.TryGetComponent(out Unity.Netcode.NetworkObject net) ? net.PrefabIdHash : 0;
            result.Label = chosen.Label;
            result.Money = money;
            result.RatePercent = rate;
        }
    }
}
