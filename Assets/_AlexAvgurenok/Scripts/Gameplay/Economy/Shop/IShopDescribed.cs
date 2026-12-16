namespace Avgurenok.Gameplay
{
    /// <summary>An item that names and describes itself on a shop display, over its pedestal's generic text (hats).</summary>
    public interface IShopDescribed
    {
        string ShopTitle { get; }
        string ShopDescription { get; }
    }
}
