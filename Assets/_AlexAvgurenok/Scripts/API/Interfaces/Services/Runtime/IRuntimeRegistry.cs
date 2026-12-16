using System;
using System.Collections.Generic;

namespace Avgurenok.API
{
    /// <summary>
    /// Live runtime objects by type. Prefer the reactive helpers in <see cref="RuntimeRegistryExtensions"/>
    /// (Slot, Set, Bind) over hand-written Subscribe + field bookkeeping.
    /// Registration contract: a NetworkBehaviour registers in OnNetworkSpawn and unregisters in OnNetworkDespawn,
    /// so "registered" means "spawned, NetworkVariables readable"; a plain MonoBehaviour uses OnEnable/OnDisable.
    /// </summary>
    public interface IRuntimeRegistry : IService
    {
        void Register<T>(T instance) where T : IRuntimable;
        void Unregister<T>(T instance) where T : IRuntimable;

        /// <summary>onAdd fires for every instance already registered (oldest first), then for each new one.</summary>
        IDisposable Subscribe<T>(Action<T> onAdd, Action<T> onRemove = null) where T : IRuntimable;

        IEnumerable<T> GetAll<T>() where T : IRuntimable;
        /// <summary>The oldest live instance.</summary>
        bool TryGetFirst<T>(out T instance) where T : IRuntimable;
        int Count<T>() where T : IRuntimable;
    }

    /// <summary>At most one live instance is expected; a second one is reported (stale husk, double spawn).</summary>
    [AttributeUsage(AttributeTargets.Class, Inherited = false)]
    public sealed class RuntimeSingleAttribute : Attribute { }
}
