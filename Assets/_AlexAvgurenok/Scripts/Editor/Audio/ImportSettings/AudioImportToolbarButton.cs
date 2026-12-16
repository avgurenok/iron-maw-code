using UnityEditor;
using UnityEditor.Toolbars;
using UnityEngine;

namespace Avgurenok.Editor
{
    /// <summary>Main toolbar button that opens Audio Import. Can be moved or hidden from the toolbar's context menu.</summary>
    public static class AudioImportToolbarButton
    {
        [MainToolbarElement("IRON MAW/Audio Import", defaultDockPosition = MainToolbarDockPosition.Middle)]
        public static MainToolbarElement Create()
        {
            var icon = EditorGUIUtility.IconContent("AudioImporter Icon").image as Texture2D;
            var content = new MainToolbarContent("Audio Import", icon, "Bulk audio import settings and audit");
            return new MainToolbarButton(content, AudioImportWindow.Open);
        }
    }
}
