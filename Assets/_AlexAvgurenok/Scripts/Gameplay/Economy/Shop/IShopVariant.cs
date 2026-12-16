using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// A pedestal good whose look varies per display spot (Carrier beacon color). The variant is derived from
    /// (station shop seed, category, spot) on every client, so the display shows exactly what the server hands over.
    /// </summary>
    public interface IShopVariant
    {
        /// <summary>Called on the PREFAB's component: tint the display copy (never touch the prefab itself).</summary>
        void ApplyToDisplay(Renderer[] renderers, ulong shopSeed, ShopCategory category, int spot);

        /// <summary>Server, on the fresh instance before Spawn.</summary>
        void Server_SetShopVariant(ulong shopSeed, ShopCategory category, int spot);
    }
}
