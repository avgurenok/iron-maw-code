using UnityEditor;
using UnityEditor.Toolbars;
using UnityEngine;

namespace Avgurenok.Editor
{
    /// <summary>Main toolbar button that opens the Fuel Catalog. Can be moved or hidden from the toolbar's context menu.</summary>
    public static class FuelCatalogToolbarButton
    {
        [MainToolbarElement("IRON MAW/Fuel Catalog", defaultDockPosition = MainToolbarDockPosition.Middle)]
        public static MainToolbarElement Create()
        {
            var icon = EditorGUIUtility.IconContent("d_PreMatLight1").image as Texture2D;
            var content = new MainToolbarContent("Fuel", icon, "Open Fuel Catalog");
            return new MainToolbarButton(content, FuelCatalogWindow.Open);
        }
    }
}
