using System;
using System.Collections.Generic;

namespace Avgurenok.API
{
    public static class InitializeExtensions
    {
        public static void InitializeAll(this IEnumerable<IInitializable> initializables)
        {
            if (initializables == null) return;
            foreach (var initializable in initializables)
                TryInitialize(initializable);
        }

        public static void InitializeIfInitializable(this object obj)
        {
            if (obj is IInitializable initializable)
                TryInitialize(initializable);
        }

        public static void InitializeAllIfInitializable(this IEnumerable<object> objects)
        {
            if (objects == null) return;
            foreach (var obj in objects)
            {
                obj.InitializeIfInitializable();
            }
        }

        // One failing initializable must not block the rest; the full exception (with stack) goes to the log and Sentry.
        private static void TryInitialize(IInitializable initializable)
        {
            if (initializable == null) return;
            try
            {
                initializable.Initialize();
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogError($"[{nameof(InitializeExtensions)}] Failed to initialize {initializable.GetType().Name}: {e}");
            }
        }
    }
}
