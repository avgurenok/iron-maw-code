using UnityEditor;
using UnityEngine;

namespace Avgurenok.Editor
{
    /// <summary>
    /// Removes missing-script components from the objects selected in the Project or Hierarchy window.
    /// </summary>
    public class MissingScriptsCleaner
    {
        [MenuItem("IRON MAW/Dev/Remove Missing Scripts From Selected")]
        private static void RemoveMissing()
        {
            GameObject[] selections = Selection.gameObjects;
            int count = 0;

            foreach (GameObject go in selections)
            {
                int removed = GameObjectUtility.RemoveMonoBehavioursWithMissingScript(go);
                if (removed > 0)
                {
                    count += removed;
                    EditorUtility.SetDirty(go);
                }
            }
            Debug.Log($"Removed {count} missing scripts.");
        }
    }
}
