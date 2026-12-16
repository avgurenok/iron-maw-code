using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Project-wide settings SO reachable from static code without Resources: the asset sits in Settings/ and in
    /// Player Settings -> Preloaded Assets, so the player loads it at startup and OnEnable registers it.
    /// The editor finds it through the AssetDatabase. Missing asset = LogError + the class defaults.
    /// </summary>
    public abstract class PreloadedSettings<T> : ScriptableObject where T : PreloadedSettings<T>
    {
        // Points at a project asset that outlives Play sessions; OnEnable/lookup refresh it.
        [NoAutoStaticsCleanup] private static T _instance;

        public static T Instance
        {
            get
            {
                if (_instance != null) return _instance;
#if UNITY_EDITOR
                string[] guids = UnityEditor.AssetDatabase.FindAssets($"t:{typeof(T).Name}");
                if (guids.Length > 0)
                    _instance = UnityEditor.AssetDatabase.LoadAssetAtPath<T>(UnityEditor.AssetDatabase.GUIDToAssetPath(guids[0]));
                if (_instance != null) return _instance;
#endif
                Debug.LogError($"[{typeof(T).Name}] Asset not loaded: add it to Player Settings -> Preloaded Assets. Using defaults.");
                _instance = CreateInstance<T>();
                _instance._isRuntimeDefault = true;
                return _instance;
            }
        }

        [System.NonSerialized] private bool _isRuntimeDefault;

        protected virtual void OnEnable()
        {
            // A loaded asset replaces a runtime default; CreateInstance runs OnEnable before the flag is set.
            if (_instance == null || _instance._isRuntimeDefault) _instance = (T)this;
        }
    }
}
