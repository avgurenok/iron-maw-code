using System;
using System.Collections.Generic;

namespace Avgurenok.API
{
    public static class DisposableExtensions
    {
        public static void AddSubscriptions(
            this CompositeDisposable disposables,
            params (Action add, Action remove)[] subs)
        {
            if (disposables == null)
                throw new ArgumentNullException(nameof(disposables));

            foreach (var (add, remove) in subs)
            {
                add?.Invoke();
                disposables?.Add(new DisposableAction(remove));
            }
        }

        // Changed from an extension 'ref' method (not allowed for class types)
        // to a regular static method that accepts a ref parameter.
        public static void SafeDispose(ref CompositeDisposable disposables)
        {
            if (disposables == null) return;
            disposables.Dispose();
            disposables = null;
        }
        public static void SafeDispose(ref CompositeDisposable disposables0, ref CompositeDisposable disposables1)
        {
            SafeDispose(ref disposables0); SafeDispose(ref disposables1); 
        }
        public static void SafeDispose(ref CompositeDisposable disposables0, ref CompositeDisposable disposables1, ref CompositeDisposable disposables2)
        {
            SafeDispose(ref disposables0); SafeDispose(ref disposables1); SafeDispose(ref disposables2);
        }
        public static void SafeDispose(ref CompositeDisposable disposables0, ref CompositeDisposable disposables1, ref CompositeDisposable disposables2, ref CompositeDisposable disposables3)
        {
            SafeDispose(ref disposables0); SafeDispose(ref disposables1); SafeDispose(ref disposables2); SafeDispose(ref disposables3);
        }
        public static void SafeDispose(ref CompositeDisposable disposables0, ref CompositeDisposable disposables1, ref CompositeDisposable disposables2, ref CompositeDisposable disposables3, ref CompositeDisposable disposables4)
        {
            SafeDispose(ref disposables0); SafeDispose(ref disposables1); SafeDispose(ref disposables2); SafeDispose(ref disposables3); SafeDispose(ref disposables4);
        }
        public static void SafeDispose(ref CompositeDisposable disposables0, ref CompositeDisposable disposables1, ref CompositeDisposable disposables2, ref CompositeDisposable disposables3, ref CompositeDisposable disposables4, ref CompositeDisposable disposables5)
        {
            SafeDispose(ref disposables0); SafeDispose(ref disposables1); SafeDispose(ref disposables2); SafeDispose(ref disposables3); SafeDispose(ref disposables4); SafeDispose(ref disposables5);
        }
        public static void SafeDispose(ref CompositeDisposable disposables0, ref CompositeDisposable disposables1, ref CompositeDisposable disposables2, ref CompositeDisposable disposables3, ref CompositeDisposable disposables4, ref CompositeDisposable disposables5, ref CompositeDisposable disposables6)
        {
            SafeDispose(ref disposables0); SafeDispose(ref disposables1); SafeDispose(ref disposables2); SafeDispose(ref disposables3); SafeDispose(ref disposables4); SafeDispose(ref disposables5); SafeDispose(ref disposables6);
        }

        public static void Add(
            this CompositeDisposable disposables,
            IEnumerable<object> objects)
        {
            if (disposables == null)
                throw new ArgumentNullException(nameof(disposables));

            if (objects == null)
                throw new ArgumentNullException(nameof(objects));

            foreach (var obj in objects)
            {
                if (obj is IDisposable disposable)
                    disposables.Add(disposable);
            }
        }
    }
}