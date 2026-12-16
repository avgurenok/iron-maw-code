using System;
using Unity.Scripting.LifecycleManagement;
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace Avgurenok.API
{
    /// <summary>
    /// ETERNAL services only: created by Boot/Bootstrapper and living in the Persistent scene (or DontDestroyOnLoad)
    /// for the whole app. Anything that spawns, despawns or dies with a scene goes to IRuntimeRegistry instead.
    /// </summary>
    public static partial class ServiceLocator
    {
        [AutoStaticsCleanup]
        private static readonly ConcurrentDictionary<Type, object> _services = new();

        /// <summary>Registers the service, overwriting any existing one of the same type.</summary>
        public static void RegisterWithReWrite<T>(T service) where T : IService
        {
            if (service == null) throw new ArgumentNullException(nameof(service));
            if (!IsEternal(service, typeof(T))) return;
            _services[typeof(T)] = service;
        }

        public static void RegisterNewOnly<T>(T service) where T : IService
        {
            if (service == null) throw new ArgumentNullException(nameof(service));
            if (!IsEternal(service, typeof(T))) return;
            _services.TryAdd(typeof(T), service);
        }

        // A scene component outside Persistent/DDOL would leave a dead reference here after its scene unloads.
        private static bool IsEternal(object service, Type key)
        {
            if (service is not UnityEngine.Component component) return true;
            string scene = component.gameObject.scene.name;
            if (scene == ScenesKeys.Persistent || scene == "DontDestroyOnLoad") return true;
            UnityEngine.Debug.LogError($"[{nameof(ServiceLocator)}] Refused {key.Name} from '{component.name}' in scene '{scene}': " +
                                       "ServiceLocator is for eternal Persistent services; register scene/network objects in IRuntimeRegistry.", component);
            return false;
        }

        public static bool TryResolve<T>(out T service) where T : IService
        {
            if (_services.TryGetValue(typeof(T), out var obj) && obj is T t)
            {
                service = t;
                return true;
            }
            service = default;
            return false;
        }

        /// <summary>Resolves the service or throws if it is not registered.</summary>
        public static T Resolve<T>() where T : IService
        {
            if (TryResolve<T>(out var s)) return s;
            throw new InvalidOperationException($"Service of type {typeof(T).FullName} not registered.");
        }

        /// <summary>
        /// Clears the slot unconditionally, whoever holds it. Unsafe when Setup()/Cleanup() of several owners
        /// of the same type can interleave; prefer Unregister(T instance) there.
        /// </summary>
        public static bool Unregister<T>() where T : IService
        {
            return _services.TryRemove(typeof(T), out var _);
        }

        /// <summary>
        /// Identity-safe unregister: clears the slot only if it still holds this exact instance, so a late
        /// Cleanup() of instance A cannot remove instance B that already overwrote the slot.
        /// </summary>
        public static bool Unregister<T>(T instance) where T : IService
        {
            if (instance == null) return false;

            var key = typeof(T);

            // Remove atomically, then put it back if it is not ours: avoids the TOCTOU window of TryGetValue + TryRemove.
            if (!_services.TryRemove(key, out var removed)) return false;

            if (ReferenceEquals(removed, instance)) return true;

            _services.TryAdd(key, removed);
            return false;
        }

        public static bool IsRegistered<T>() where T : IService => _services.ContainsKey(typeof(T));

        /// <summary>Clears all services (tests / scene changes).</summary>
        public static void Clear()
        {
            _services.Clear();
        }

        /// <summary>All registered types, for debugging.</summary>
        public static IEnumerable<Type> RegisteredTypes() => _services.Keys;
    }
}