using System;
using System.Collections.Generic;
using Cysharp.Threading.Tasks;
using UnityEngine;

namespace Avgurenok.API
{
    /// <summary>
    /// The current instance of <typeparamref name="T"/> in the registry (the oldest live one that passes the
    /// filter). When it leaves, the slot falls back to the next live instance, so a husk unregistering after its
    /// replacement registered never leaves the slot empty. Replaces the hand-written
    /// "onAdd: x => _x = x, onRemove: if (_x == x) _x = null" pattern.
    /// </summary>
    public sealed class RuntimeSlot<T> : IDisposable where T : class, IRuntimable
    {
        private readonly List<T> _live = new();
        private readonly Func<T, bool> _filter;
        private readonly List<Scope> _scopes = new();
        private IDisposable _subscription;

        private sealed class Scope
        {
            public Func<T, Action> OnBound;
            public Action Cleanup;
        }

        public T Value { get; private set; }
        public bool HasValue => Value != null;

        /// <summary>Fires after <see cref="Value"/> changed: (previous, current); either may be null.</summary>
        public event Action<T, T> Changed;

        internal RuntimeSlot(IRuntimeRegistry registry, Func<T, bool> filter)
        {
            _filter = filter;
            _subscription = registry.Subscribe<T>(Add, Remove);
        }

        public bool TryGet(out T value)
        {
            value = Value;
            return value != null;
        }

        /// <summary>
        /// Runs <paramref name="onBound"/> for the current value (now, if any) and for every later one; the returned
        /// Action (may be null) runs when that value leaves the slot or the slot is disposed. Setup/teardown pairs
        /// written here can't leak or double-apply.
        /// </summary>
        public RuntimeSlot<T> Bind(Func<T, Action> onBound)
        {
            if (onBound == null) throw new ArgumentNullException(nameof(onBound));
            var scope = new Scope { OnBound = onBound };
            _scopes.Add(scope);
            if (Value != null) Enter(scope, Value);
            return this;
        }

        /// <summary>Bind without teardown.</summary>
        public RuntimeSlot<T> Bind(Action<T> onBound) => Bind(v => { onBound(v); return null; });

        public void Dispose()
        {
            _subscription?.Dispose();
            _subscription = null;
            foreach (Scope s in _scopes) Exit(s);
            _scopes.Clear();
            _live.Clear();
            Value = null;
            Changed = null;
        }

        private void Add(T item)
        {
            if (item == null || (_filter != null && !_filter(item))) return;
            _live.Add(item);
            if (Value == null) Set(item);
        }

        private void Remove(T item)
        {
            if (!_live.Remove(item) || item != Value) return;
            Set(_live.Count > 0 ? _live[0] : null);
        }

        private void Set(T next)
        {
            T previous = Value;
            if (ReferenceEquals(previous, next)) return;
            foreach (Scope s in _scopes) Exit(s);
            Value = next;
            if (next != null) foreach (Scope s in _scopes.ToArray()) Enter(s, next);
            Changed?.Invoke(previous, next);
        }

        private static void Enter(Scope scope, T value)
        {
            try { scope.Cleanup = scope.OnBound(value); }
            catch (Exception ex) { Debug.LogError($"[RuntimeSlot<{typeof(T).Name}>] Bind callback threw: {ex}"); }
        }

        private static void Exit(Scope scope)
        {
            Action cleanup = scope.Cleanup;
            scope.Cleanup = null;
            if (cleanup == null) return;
            try { cleanup(); }
            catch (Exception ex) { Debug.LogError($"[RuntimeSlot<{typeof(T).Name}>] Unbind callback threw: {ex}"); }
        }
    }

    /// <summary>Every live instance of <typeparamref name="T"/>, kept in registration order.</summary>
    public sealed class RuntimeSet<T> : IDisposable where T : class, IRuntimable
    {
        private readonly List<T> _items = new();
        private IDisposable _subscription;

        public IReadOnlyList<T> Items => _items;
        public int Count => _items.Count;
        public event Action<T> Added;
        public event Action<T> Removed;

        internal RuntimeSet(IRuntimeRegistry registry, Func<T, bool> filter)
        {
            _subscription = registry.Subscribe<T>(
                item => { if (filter == null || filter(item)) { _items.Add(item); Added?.Invoke(item); } },
                item => { if (_items.Remove(item)) Removed?.Invoke(item); });
        }

        public void Dispose()
        {
            _subscription?.Dispose();
            _subscription = null;
            _items.Clear();
            Added = null;
            Removed = null;
        }
    }

    public static class RuntimeRegistryExtensions
    {
        /// <summary>Tracks the current <typeparamref name="T"/>. Dispose it (or <c>.AddTo(this)</c>) with its owner.</summary>
        public static RuntimeSlot<T> Slot<T>(this IRuntimeRegistry registry, Func<T, bool> filter = null)
            where T : class, IRuntimable => new(registry, filter);

        public static RuntimeSet<T> Set<T>(this IRuntimeRegistry registry, Func<T, bool> filter = null)
            where T : class, IRuntimable => new(registry, filter);

        /// <summary>
        /// Runs <paramref name="onBoth"/> whenever both slots hold a value; its returned Action (may be null) runs when
        /// either value leaves. For "system A needs B and C, which spawn in any order on clients".
        /// </summary>
        public static IDisposable Bind<TA, TB>(RuntimeSlot<TA> a, RuntimeSlot<TB> b, Func<TA, TB, Action> onBoth)
            where TA : class, IRuntimable where TB : class, IRuntimable
        {
            Action cleanup = null;
            bool disposed = false;

            void Refresh(object _, object __)
            {
                Action old = cleanup;
                cleanup = null;
                Run(old);
                if (disposed || !a.HasValue || !b.HasValue) return;
                try { cleanup = onBoth(a.Value, b.Value); }
                catch (Exception ex) { Debug.LogError($"[RuntimeSlot] Bind<{typeof(TA).Name}, {typeof(TB).Name}> threw: {ex}"); }
            }

            Action<TA, TA> onA = (p, c) => Refresh(p, c);
            Action<TB, TB> onB = (p, c) => Refresh(p, c);
            a.Changed += onA;
            b.Changed += onB;
            Refresh(null, null);

            return new DisposableAction(() =>
            {
                disposed = true;
                a.Changed -= onA;
                b.Changed -= onB;
                Action old = cleanup;
                cleanup = null;
                Run(old);
            });
        }

        /// <summary>Disposes <paramref name="disposable"/> when <paramref name="owner"/> is destroyed.</summary>
        public static TD AddTo<TD>(this TD disposable, Component owner) where TD : IDisposable
        {
            if (owner == null)
            {
                disposable.Dispose();
                return disposable;
            }
            owner.GetCancellationTokenOnDestroy().Register(disposable.Dispose);
            return disposable;
        }

        public static TD AddTo<TD>(this TD disposable, CompositeDisposable composite) where TD : IDisposable
        {
            composite.Add(disposable);
            return disposable;
        }

        private static void Run(Action cleanup)
        {
            if (cleanup == null) return;
            try { cleanup(); }
            catch (Exception ex) { Debug.LogError($"[RuntimeSlot] Unbind threw: {ex}"); }
        }
    }
}
