namespace Avgurenok.Gameplay
{
    /// <summary>
    /// What an item is to the furnace. Data on every held item prefab (HeldItemBase), edited in the Fuel Catalog
    /// (IRON MAW -> Balance -> Fuel Catalog). Serialized by index: append only.
    /// </summary>
    public enum FuelCategory
    {
        /// <summary>Anything not meant as fuel: burns for kopecks.</summary>
        Trash = 0,
        Coal = 1,
        /// <summary>Branches and other wood picked up as fuel.</summary>
        Wood = 2,
        /// <summary>IMeatSource items: the value is per piece, a body pays pieces x value.</summary>
        Meat = 3,
        /// <summary>Sellable loot (Remnant): fuel now or money later.</summary>
        Remnant = 4,
        /// <summary>Keys and story objects: the furnace always refuses them, and a pouch holding one.</summary>
        NonCombustible = 5,
    }

    public static class FuelCategoryExtensions
    {
        /// <summary>Fuel the crew is meant to feed the boiler with, as opposed to junk and loot.</summary>
        public static bool IsRealFuel(this FuelCategory category) =>
            category is FuelCategory.Coal or FuelCategory.Wood or FuelCategory.Meat;
    }
}
