using System.Collections.Generic;
using Avgurenok.API;
using Unity.Scripting.LifecycleManagement;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// What the live anomalous Remnants do to other systems, as cheap multipliers (1 = no effect). Server-side readers:
    /// TrainPressureSystem (Drain), PersecutorMonster (Beacon), PlayerWarmth (Cold), OwlMonster (Lure mark).
    /// Same-type curses never stack. Allocation-free: one live set over the registry.
    /// </summary>
    public static partial class AnomalyEffects
    {
        // "= null" is required: the cleanup codegen disposes an IDisposable field and then re-assigns its initializer;
        // without one the generator throws (CS8785) and NO [AutoStaticsCleanup] in the whole assembly gets reset.
        [AutoStaticsCleanup] private static RuntimeSet<AnomalousRemnant> _set = null;
        [AutoStaticsCleanup] private static IRuntimeRegistry _setRegistry;

        /// <summary>Every live anomalous Remnant on this machine.</summary>
        public static IReadOnlyList<AnomalousRemnant> All(IRuntimeRegistry registry)
        {
            if (_set == null || !ReferenceEquals(_setRegistry, registry))
            {
                _set?.Dispose();
                _set = registry.Set<AnomalousRemnant>();
                _setRegistry = registry;
            }
            return _set.Items;
        }

        /// <summary>Boiler drain x this while a Drain curse is active (aboard).</summary>
        public static float FuelDrainMultiplier(IRuntimeRegistry registry) => Aboard(registry, AnomalyType.Drain, s => s.FuelDrainMultiplier);

        /// <summary>Persecutor speed x this while a Beacon curse is active (aboard).</summary>
        public static float PersecutorSpeedMultiplier(IRuntimeRegistry registry) => Aboard(registry, AnomalyType.Beacon, s => s.PersecutorSpeedMultiplier);

        /// <summary>Server: heat loss x this while <paramref name="player"/> carries a Cold Remnant.</summary>
        public static float HeatLossMultiplier(IRuntimeRegistry registry, PlayerComponentsContainer player)
        {
            if (player == null) return 1f;
            IReadOnlyList<AnomalousRemnant> all = All(registry);
            for (int i = 0; i < all.Count; i++)
            {
                AnomalousRemnant a = all[i];
                if (a == null || a.Type != AnomalyType.Cold || !a.Server_IsCarriedBy(player.OwnerClientId)) continue;
                return a.Settings != null ? a.Settings.HeatLossMultiplier : 1f;
            }
            return 1f;
        }

        /// <summary>Server: true while any Lure mark is live (owls then hunt only marked players, at full anger).</summary>
        public static bool Server_AnyOwlMark(IRuntimeRegistry registry)
        {
            IReadOnlyList<AnomalousRemnant> all = All(registry);
            for (int i = 0; i < all.Count; i++)
                if (all[i] != null && all[i].Server_MarkedPlayerId != AnomalousRemnant.NoMark) return true;
            return false;
        }

        /// <summary>Server: is this player (NetworkObjectId) marked for the owl by a Lure Remnant?</summary>
        public static bool Server_IsOwlMarked(IRuntimeRegistry registry, ulong playerObjectId)
        {
            IReadOnlyList<AnomalousRemnant> all = All(registry);
            for (int i = 0; i < all.Count; i++)
                if (all[i] != null && all[i].Server_MarkedPlayerId == playerObjectId) return true;
            return false;
        }

        private static float Aboard(IRuntimeRegistry registry, AnomalyType type, System.Func<AnomalySettingsSO, float> value)
        {
            IReadOnlyList<AnomalousRemnant> all = All(registry);
            for (int i = 0; i < all.Count; i++)
            {
                AnomalousRemnant a = all[i];
                if (a == null || a.Type != type || !a.IsCurseActive || a.Settings == null) continue;
                return value(a.Settings);
            }
            return 1f;
        }
    }
}
