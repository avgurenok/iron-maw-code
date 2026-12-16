namespace Avgurenok.Gameplay
{
    /// <summary>
    /// One kind of goods in a station shop. Pedestal categories sell a finite stock (one item per display spot);
    /// dispenser categories are infinite, each next one dearer. Serialized and sent over the network: append only.
    /// </summary>
    public enum ShopCategory : byte
    {
        Harpoon,
        Hats,
        Flashlights,
        Knives,
        Pouches,
        CoalDispenser,
        AdrenalinDispenser,
        GrappleHooks,
        Cigarettes,
        Coffins,
        Beacons,
        Safes,
        Loudspeakers,
    }

    public static class ShopCategoryExtensions
    {
        public static bool IsDispenser(this ShopCategory category) =>
            category is ShopCategory.CoalDispenser or ShopCategory.AdrenalinDispenser;
    }
}
