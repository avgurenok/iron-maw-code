using Sirenix.OdinInspector.Editor;
using Unity.Netcode;

using UnityEditor;
using UnityEngine;

namespace Avgurenok.Editor
{
    /// <summary>
    /// NGO registers NetworkBehaviourEditor with editorForChildClasses: true, which wins over
    /// Odin's own OdinEditor for every NetworkBehaviour subclass — so Button/ShowInInspector/etc
    /// silently stop rendering on any NetworkBehaviour. This editor replaces NGO's own field
    /// drawing entirely with an Odin PropertyTree (base.OnInspectorGUI() would double-draw every
    /// field — Odin-styled once via the tree, plain-Unity once via NGO's own base call).
    /// The only NGO inspector feature reproduced here is the "missing NetworkObject" warning;
    /// NGO's live NetworkVariable rows are internal-only and not worth reflecting into.
    /// </summary>
    [CustomEditor(typeof(NetworkBehaviour), true)]
    [CanEditMultipleObjects]
    public class OdinNetworkBehaviourEditor : Unity.Netcode.GameObjects.Editor.NetworkBehaviourEditor
    {
        private PropertyTree _propertyTree;

        private void OnEnable() => _propertyTree = PropertyTree.Create(serializedObject);

        private void OnDisable() => _propertyTree?.Dispose();

        public override void OnInspectorGUI()
        {
            WarnIfMissingNetworkObject();

            if (_propertyTree == null) return;
            _propertyTree.Draw(applyUndo: true);
        }

        // 🧩 Reproduces NGO's own check without touching its private RenderNetworkVariable internals.
        private void WarnIfMissingNetworkObject()
        {
            var behaviour = (NetworkBehaviour)target;
            if (behaviour.GetComponentInParent<NetworkObject>(true) != null) return;

            EditorGUILayout.HelpBox(
                "NetworkBehaviours require a NetworkObject on the same GameObject or a parent.",
                MessageType.Warning);
        }
    }
}