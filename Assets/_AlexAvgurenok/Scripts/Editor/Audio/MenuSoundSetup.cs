using Avgurenok.API;
using Avgurenok.UI;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Avgurenok.Editor
{
    /// <summary>
    /// Idempotent wiring of the menu sound service: Settings/Audio/MenuSounds.asset, a MenuSoundService object in
    /// Persistent registered with the Bootstrapper.
    /// </summary>
    public static class MenuSoundSetup
    {
        private const string AssetPath = "Assets/_AlexAvgurenok/Settings/Audio/MenuSounds.asset";
        private const string PersistentPath = "Assets/_AlexAvgurenok/Scenes/Persistent.unity";
        private const string ObjectName = "MenuSoundService";

        [MenuItem("IRON MAW/Audio/Setup Menu Sounds")]
        public static void Run()
        {
            var sounds = AssetDatabase.LoadAssetAtPath<MenuSoundsSO>(AssetPath);
            if (sounds == null)
            {
                sounds = ScriptableObject.CreateInstance<MenuSoundsSO>();
                sounds.ApplyDefaults();
                AssetDatabase.CreateAsset(sounds, AssetPath);
            }
            else if (sounds.AddMissingDefaults())
                EditorUtility.SetDirty(sounds);

            WirePersistent(sounds);
            AssetDatabase.SaveAssets();
        }

        private static void WirePersistent(MenuSoundsSO sounds)
        {
            Scene scene = EditorSceneManager.OpenScene(PersistentPath, OpenSceneMode.Additive);
            try
            {
                MenuSoundService service = scene.GetRootGameObjects()
                    .SelectMany(g => g.GetComponentsInChildren<MenuSoundService>(true)).FirstOrDefault();
                if (service == null)
                {
                    var go = new GameObject(ObjectName);
                    SceneManager.MoveGameObjectToScene(go, scene);
                    service = go.AddComponent<MenuSoundService>();
                }

                var serviceObject = new SerializedObject(service);
                serviceObject.FindProperty("_sounds").objectReferenceValue = sounds;
                serviceObject.ApplyModifiedPropertiesWithoutUndo();

                MonoBehaviour bootstrapper = scene.GetRootGameObjects()
                    .SelectMany(g => g.GetComponentsInChildren<MonoBehaviour>(true))
                    .FirstOrDefault(m => m != null && m.GetType().Name == "Bootstrapper");
                if (bootstrapper == null)
                {
                    Debug.LogError("[MenuSoundSetup] No Bootstrapper in Persistent; service not registered.");
                    return;
                }

                var bootObject = new SerializedObject(bootstrapper);
                SerializedProperty list = bootObject.FindProperty("_monoBehaviourServices");
                bool registered = false;
                for (int i = 0; i < list.arraySize; i++)
                    registered |= list.GetArrayElementAtIndex(i).FindPropertyRelative("underlyingValue").objectReferenceValue == service;
                if (!registered)
                {
                    list.arraySize++;
                    list.GetArrayElementAtIndex(list.arraySize - 1).FindPropertyRelative("underlyingValue").objectReferenceValue = service;
                    bootObject.ApplyModifiedPropertiesWithoutUndo();
                }

                EditorSceneManager.MarkSceneDirty(scene);
                EditorSceneManager.SaveScene(scene);
            }
            finally
            {
                EditorSceneManager.CloseScene(scene, true);
            }
        }

    }
}
