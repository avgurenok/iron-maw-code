using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Avgurenok.API
{
    /// <summary>
    /// True once the app is shutting down (Play Mode stop, tab close, power loss path that reaches Unity).
    /// Teardown code checks it to skip "service missing" warnings: everything is being destroyed anyway.
    /// </summary>
    [NoAutoStaticsCleanup] // Reset manually in Init (SubsystemRegistration).
    public static class AppQuitState
    {
        public static bool IsQuitting { get; private set; }

        // Domain reload may be off, so reset on every Play start.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Init()
        {
            IsQuitting = false;
            Application.quitting -= OnQuitting;
            Application.quitting += OnQuitting;
        }

        private static void OnQuitting() => IsQuitting = true;
    }
}
