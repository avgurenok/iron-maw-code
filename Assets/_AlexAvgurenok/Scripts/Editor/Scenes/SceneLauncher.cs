using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Avgurenok.Editor
{
    [NoAutoStaticsCleanup]
    public class SceneLauncher : EditorWindow
    {
        // Scenes that get a "Start" (enter Play Mode) button.
        private static readonly (string label, string path)[] Scenes =
        {
            ("Persistent", "Assets/_AlexAvgurenok/Scenes/Persistent.unity"),
        };

        // "Open" buttons, top to bottom.
        private static readonly (string label, string path)[] OpenScenes =
        {
            ("Game",        "Assets/_AlexAvgurenok/Scenes/Game.unity"),
            ("Persistent",  "Assets/_AlexAvgurenok/Scenes/Persistent.unity"),
            ("MainMenu",    "Assets/_AlexAvgurenok/Scenes/MainMenu.unity")
        };

        private const double PersistentStartDelaySeconds = 0.3;

        [MenuItem("IRON MAW/Dev/Scene Launcher")]
        public static void Open() =>
            GetWindow<SceneLauncher>("Scene Launcher");

        private void OnGUI()
        {
            foreach (var (label, path) in Scenes)
                DrawStartPersistentButton(label, path);

            foreach (var (label, path) in OpenScenes)
                DrawOpenSceneButton(label, path);

            EditorGUILayout.Space(12);
            EditorGUILayout.HelpBox(
                "Unsaved changes will be discarded before launch/open.",
                MessageType.Info);
        }

        private static void DrawStartPersistentButton(string label, string scenePath)
        {
            bool isActive = EditorSceneManager.GetActiveScene().path == scenePath;

            if (GUILayout.Button(isActive ? $"▶  Start {label}  (current)" : $"▶  Start {label}",
                    GUILayout.Height(32)))
                LaunchScene(scenePath);
        }

        private static void DrawOpenSceneButton(string label, string scenePath)
        {
            bool isActive = EditorSceneManager.GetActiveScene().path == scenePath;

            if (GUILayout.Button(isActive ? $"Open {label}  (current)" : $"Open {label}",
                    GUILayout.Height(20)))
                OpenSceneOnly(scenePath);
        }

        private static void OpenSceneOnly(string scenePath)
        {
            if (EditorApplication.isPlaying)
                return;

            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                return;

            EditorSceneManager.OpenScene(scenePath);
        }

        private static void LaunchScene(string scenePath)
        {
            if (EditorApplication.isPlaying)
            {
                EditorApplication.isPlaying = false;
                return;
            }

            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                return;

            EditorSceneManager.OpenScene(scenePath);

            // Let the editor settle the scene switch first; otherwise Multiplayer Play Mode clients start before the host scene is ready.
            double startTime = EditorApplication.timeSinceStartup;
            EditorApplication.CallbackFunction tick = null;
            tick = () =>
            {
                if (EditorApplication.timeSinceStartup - startTime < PersistentStartDelaySeconds)
                    return;

                EditorApplication.update -= tick;
                EditorApplication.isPlaying = true;
            };
            EditorApplication.update += tick;
        }
    }
}
