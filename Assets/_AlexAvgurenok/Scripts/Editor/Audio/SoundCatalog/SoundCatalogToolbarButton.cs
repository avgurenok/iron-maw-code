using UnityEditor;
using UnityEditor.Toolbars;
using UnityEngine;

namespace Avgurenok.Editor
{
    /// <summary>Main toolbar button that opens the Sound Catalog. Shown by default; can be moved or hidden from the toolbar's context menu.</summary>
    public static class SoundCatalogToolbarButton
    {
        [MainToolbarElement("IRON MAW/Sound Catalog", defaultDockPosition = MainToolbarDockPosition.Middle)]
        public static MainToolbarElement Create()
        {
            var icon = EditorGUIUtility.IconContent("AudioSource Icon").image as Texture2D;
            var content = new MainToolbarContent("Sounds", icon, "Open Sound Catalog");
            return new MainToolbarButton(content, SoundCatalogWindow.Open);
        }
    }
}
