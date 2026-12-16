using System.Collections.Generic;

namespace Avgurenok.API
{
    /// <summary>
    /// One meta shop (bought with Sovereigns in the main menu): outfits now, Carriers or anything else later.
    /// Item Ids are global across every shop (prefix them: "uniform.blue", "boots.camel", later "carrier.x"):
    /// the wallet keeps one owned-Id set for all shops. Implemented by MetaShopCatalogSO (Gameplay), handed to Core by
    /// the Bootstrapper.
    /// </summary>
    public interface IMetaShopCatalog
    {
        /// <summary>Stable shop name for logs and cheats ("outfits").</summary>
        string ShopId { get; }

        bool Contains(string itemId);

        /// <summary>Free for everyone, never bought (the starting outfit pieces).</summary>
        bool IsStarter(string itemId);

        /// <summary>Price in Sovereigns; 0 = not for sale (a starter, or a paid item without a price yet).</summary>
        int PriceOf(string itemId);

        IEnumerable<string> AllIds { get; }
    }

    /// <summary>The outfit shop: maps PlayerOutfit slot indices to item Ids.</summary>
    public interface IOutfitCatalog : IMetaShopCatalog
    {
        /// <summary>Id of the piece at a slot index; false for an empty slot or an index this build does not know.</summary>
        bool TryGetId(OutfitSlot slot, byte index, out string id);

        /// <summary>Slot and index of a piece by its Id.</summary>
        bool TryFind(string id, out OutfitSlot slot, out byte index);
    }
}
