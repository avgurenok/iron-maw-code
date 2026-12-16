using System;
using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Avgurenok.API
{
    /// <summary>
    /// Index of live runtime objects by concrete class and IRuntimable-derived interfaces (NOT base classes: many
    /// captions derive from ContributorNotice, and TryGetFirst&lt;ContributorNotice&gt; must keep meaning the line).
    /// Contracts:
    ///   - Order is registration order: TryGetFirst returns the oldest live instance.
    ///   - A subscriber callback that throws is logged and skipped; it never breaks the registering object or
    ///     other subscribers.
    ///   - A destroyed Unity object that was never unregistered is dropped on the next query and reported.
    ///   - Types marked [RuntimeSingle] report a second live instance.
    /// </summary>
    internal sealed class RuntimeRegistry : IRuntimeRegistry
    {
        private sealed class Bucket
        {
            public readonly List<object> Items = new();
            public readonly List<Handler> Handlers = new();
        }

        private sealed class Handler
        {
            public Action<object> OnAdd;
            public Action<object> OnRemove;
            public bool Disposed;
        }

        [NoAutoStaticsCleanup] private static readonly Dictionary<Type, Type[]> KeyCache = new();

        private readonly Dictionary<Type, Bucket> _buckets = new();
        private readonly Dictionary<object, Type[]> _keysByInstance = new();

        public void Register<T>(T instance) where T : IRuntimable
        {
            if (instance == null) throw new ArgumentNullException(nameof(instance));
            if (_keysByInstance.ContainsKey(instance)) return; // idempotent: Register in OnEnable and OnNetworkSpawn is harmless

            Type[] keys = KeysOf(instance.GetType());
            _keysByInstance[instance] = keys;

            foreach (Type key in keys)
            {
                Bucket bucket = BucketOf(key);
                if (bucket.Items.Count > 0 && Attribute.IsDefined(key, typeof(RuntimeSingleAttribute)))
                    ReportSecondSingle(key, bucket, instance);
                bucket.Items.Add(instance);
            }
            foreach (Type key in keys) Notify(BucketOf(key), instance, add: true);
        }

        public void Unregister<T>(T instance) where T : IRuntimable
        {
            if (instance == null || !_keysByInstance.Remove(instance, out Type[] keys)) return;
            foreach (Type key in keys)
                if (_buckets.TryGetValue(key, out Bucket bucket)) bucket.Items.Remove(instance);
            foreach (Type key in keys)
                if (_buckets.TryGetValue(key, out Bucket bucket)) Notify(bucket, instance, add: false);
        }

        public IDisposable Subscribe<T>(Action<T> onAdd, Action<T> onRemove = null) where T : IRuntimable
        {
            if (onAdd == null) throw new ArgumentNullException(nameof(onAdd));

            var handler = new Handler
            {
                OnAdd = o => onAdd((T)o),
                OnRemove = onRemove != null ? o => onRemove((T)o) : null,
            };
            Bucket bucket = BucketOf(typeof(T));
            bucket.Handlers.Add(handler);

            // Replay what is already registered, oldest first.
            foreach (object item in Snapshot(bucket))
            {
                if (handler.Disposed) break;
                Invoke(handler.OnAdd, item, typeof(T));
            }

            return new DisposableAction(() =>
            {
                handler.Disposed = true;
                bucket.Handlers.Remove(handler);
            });
        }

        public IEnumerable<T> GetAll<T>() where T : IRuntimable
        {
            if (!_buckets.TryGetValue(typeof(T), out Bucket bucket)) yield break;
            Purge(bucket, typeof(T));
            // Snapshot: callers often despawn/unregister while iterating.
            foreach (object item in bucket.Items.ToArray()) yield return (T)item;
        }

        public bool TryGetFirst<T>(out T instance) where T : IRuntimable
        {
            if (_buckets.TryGetValue(typeof(T), out Bucket bucket))
            {
                Purge(bucket, typeof(T));
                if (bucket.Items.Count > 0)
                {
                    instance = (T)bucket.Items[0];
                    return true;
                }
            }
            instance = default;
            return false;
        }

        public int Count<T>() where T : IRuntimable
        {
            if (!_buckets.TryGetValue(typeof(T), out Bucket bucket)) return 0;
            Purge(bucket, typeof(T));
            return bucket.Items.Count;
        }

        private Bucket BucketOf(Type key)
        {
            if (!_buckets.TryGetValue(key, out Bucket bucket)) _buckets[key] = bucket = new Bucket();
            return bucket;
        }

        private static void Notify(Bucket bucket, object instance, bool add)
        {
            if (bucket.Handlers.Count == 0) return;
            // Handlers may subscribe/unsubscribe or (un)register from inside a callback.
            foreach (Handler h in bucket.Handlers.ToArray())
            {
                if (h.Disposed) continue;
                Action<object> callback = add ? h.OnAdd : h.OnRemove;
                if (callback != null) Invoke(callback, instance, instance.GetType());
            }
        }

        private static void Invoke(Action<object> callback, object instance, Type key)
        {
            try { callback(instance); }
            catch (Exception ex)
            {
                Debug.LogError($"[{nameof(RuntimeRegistry)}] Subscriber of {key.Name} threw for {Describe(instance)}: {ex}");
            }
        }

        private static List<object> Snapshot(Bucket bucket) => new(bucket.Items);

        // A Unity object destroyed without Unregister: drop it so nobody gets a fake-null instance.
        private void Purge(Bucket bucket, Type key)
        {
            for (int i = bucket.Items.Count - 1; i >= 0; i--)
            {
                if (bucket.Items[i] is UnityEngine.Object unityObject && unityObject == null)
                {
                    object dead = bucket.Items[i];
                    Debug.LogError($"[{nameof(RuntimeRegistry)}] A destroyed {key.Name} was never unregistered; dropped. Unregister it in OnDisable/OnDestroy/OnNetworkDespawn.");
                    Unregister((IRuntimable)dead);
                }
            }
        }

        private static void ReportSecondSingle(Type key, Bucket bucket, object instance)
        {
            Debug.LogWarning($"[{nameof(RuntimeRegistry)}] [RuntimeSingle] {key.Name}: {Describe(instance)} registered while " +
                             $"{Describe(bucket.Items[0])} is still live. TryGetFirst keeps returning the older one.");
        }

        private static string Describe(object o) => o is UnityEngine.Object u && u != null ? $"'{u.name}' ({o.GetType().Name})" : o.GetType().Name;

        // Concrete class plus every IRuntimable-derived interface, so Register(this) is visible to Subscribe<IInterface>().
        private static Type[] KeysOf(Type concrete)
        {
            if (KeyCache.TryGetValue(concrete, out Type[] keys)) return keys;
            Type runtimable = typeof(IRuntimable);
            var list = new List<Type> { concrete };
            foreach (Type iface in concrete.GetInterfaces())
                if (iface != runtimable && runtimable.IsAssignableFrom(iface)) list.Add(iface);
            return KeyCache[concrete] = list.ToArray();
        }
    }
}
