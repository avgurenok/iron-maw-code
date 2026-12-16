using Avgurenok.API;
using Unity.Scripting.LifecycleManagement;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// What the leg condition in force does to other systems, as cheap reads (neutral when there is no director or
    /// the crew is still at a station). One live slot over the registry, allocation-free per call.
    /// </summary>
    public static partial class LegConditions
    {
        // "= null" required: IDisposable Auto fields need an initializer, else the cleanup codegen fails for the whole assembly (CS8785).
        [AutoStaticsCleanup] private static RuntimeSlot<LegConditionDirector> _slot = null;
        [AutoStaticsCleanup] private static IRuntimeRegistry _slotRegistry;

        public static LegConditionDirector Director(IRuntimeRegistry registry)
        {
            if (registry == null) return null;
            if (_slot == null || !ReferenceEquals(_slotRegistry, registry))
            {
                _slot?.Dispose();
                _slot = registry.Slot<LegConditionDirector>();
                _slotRegistry = registry;
            }
            return _slot.Value;
        }

        /// <summary>The condition of the leg being driven (or just driven, while arriving); null at a station or without a director.</summary>
        public static LegConditionSO InForce(IRuntimeRegistry registry)
        {
            LegConditionDirector director = Director(registry);
            return director != null ? director.Driving : null;
        }

        /// <summary>Persecutor movement speed x this.</summary>
        public static float PersecutorSpeed(IRuntimeRegistry registry)
        {
            LegConditionSO c = InForce(registry);
            return c != null ? c.Effects.PersecutorSpeed : 1f;
        }

        /// <summary>MeatDog effects of the condition in force; null at a station or without a director (use defaults).</summary>
        public static LegConditionEffects Effects(IRuntimeRegistry registry) => InForce(registry)?.Effects;
    }
}
