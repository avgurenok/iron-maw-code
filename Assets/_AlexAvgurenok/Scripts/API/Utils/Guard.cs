using System;
using UnityEngine;

namespace Avgurenok.API
{
    public static class Guard
    {
        public static T NotNullAssign<T>(T value)
        {
            if (value == null ||
                (value is string str && string.IsNullOrEmpty(str)))
                throw new ArgumentNullException(typeof(T).FullName);
            return value;
        }

        public static bool NotNullInspectorCheck(UnityEngine.Object calling, bool needThrowException, params object[] verifiables)
        {
            foreach (var verifiable in verifiables)
            {
                bool notNull = NotNullInspectorCheck(calling, needThrowException, verifiable);
                if (!notNull) return false;
            }
            return true;
        }

        public static bool NotNullInspectorCheck(UnityEngine.Object calling, bool needThrowException, object verifiable)
        {
            if (verifiable == null || (verifiable is string str && string.IsNullOrEmpty(str)))
            {
                Debug.LogError("Some of the required fields are not assigned in the inspector.", calling);
                if (needThrowException)
                    throw new NullReferenceException("Some of the required fields are not assigned in the inspector.");
                else
                    return false;
            }
            return true;
        }

        public static void SafeFieldAssigning<T>(ref T field, T newValue) where T : class
        {
            NotNullAssign(newValue);
            if (ReferenceEquals(field, newValue)) return;
            if (field != null && field is IDisposable old) old.Dispose();
            field = newValue;

            if (!ReflectionHelper.ImplementsGenericInterface(
                field,
                typeof(IInitializableByObject<>)))
            {
                if (field is IInitializable init &&
                    !init.IsInitialized)
                    init.Initialize();
            }
        }
    }
}