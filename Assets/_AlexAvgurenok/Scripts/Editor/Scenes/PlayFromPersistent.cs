using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Avgurenok.Editor
{
    /// <summary>
    /// Editor Play always starts from Persistent, the game's only entry point, via
    /// EditorSceneManager.playModeStartScene. Unity loads ONLY that scene (scenes open in the
    /// hierarchy are not loaded and their Awake never runs) and restores them after Stop.
    /// Toggle off in the menu, e.g. for an isolated test scene;
    /// PersistentSceneChecker and Bootstrapper remain the runtime fallback for that case.
    /// </summary>
    [InitializeOnLoad]
    public static class PlayFromPersistent
    {
        private const string PersistentPath = "Assets/_AlexAvgurenok/Scenes/Persistent.unity";
        private const string MenuPath = "IRON MAW/Dev/Always Play From Persistent";
        private const string PrefKey = "Avgurenok.PlayFromPersistent";

        private static bool Enabled
        {
            get => EditorPrefs.GetBool(PrefKey, true);
            set => EditorPrefs.SetBool(PrefKey, value);
        }

        static PlayFromPersistent()
        {
            EditorApplication.delayCall += Apply;
            // delayCall waits for an editor tick that may not happen before Play in the background;
            // ExitingEditMode fires before scenes load, so we catch it here too.
            EditorApplication.playModeStateChanged += state =>
            {
                if (state == PlayModeStateChange.ExitingEditMode) Apply();
            };
        }

        [MenuItem(MenuPath)]
        private static void Toggle()
        {
            Enabled = !Enabled;
            Apply();
        }

        [MenuItem(MenuPath, true)]
        private static bool ToggleValidate()
        {
            Menu.SetChecked(MenuPath, Enabled);
            return !EditorApplication.isPlayingOrWillChangePlaymode;
        }

        private static void Apply()
        {
            if (!Enabled)
            {
                EditorSceneManager.playModeStartScene = null;
                return;
            }

            var persistent = AssetDatabase.LoadAssetAtPath<SceneAsset>(PersistentPath);
            if (persistent == null)
            {
                Debug.LogWarning($"[{nameof(PlayFromPersistent)}] Persistent scene not found at '{PersistentPath}'.");
                return;
            }
            EditorSceneManager.playModeStartScene = persistent;
        }
    }
}
