using System.Collections.Generic;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// A pedestal with a finite stock: one display copy per stocked spot (ShopStock), each with its own ShopSpot to aim at
    /// and hold E on. A sold spot is emptied for this station; the sign shows the unit price, or dashes when nothing is left.
    /// </summary>
    public class ShopStand : ShopCounter
    {
        private const string SpotLayer = "WorldItem";
        private const float SpotPadding = 0.03f;

        private readonly List<ShopSpot> _shown = new();
        private ShopGoods _goods;

        /// <summary>This station's price (route inflation applied); the base price when no shop is resolved yet.</summary>
        private int Price => Shop != null ? Shop.PedestalPrice(StationIndex, _goods) : _goods.Price;

        protected override void BuildDisplays()
        {
            _goods = Settings.GetPedestal(Category);
            ShopStock stock = Shop.StockFor(Site);
            if (_goods == null || stock == null) return;

            IReadOnlyList<int> items = stock.Get(Category);
            if (items.Count > Spots.Length)
                Debug.LogWarning($"[{nameof(ShopStand)}] {Category}: {items.Count} stocked, the pedestal has {Spots.Length} spots; the rest is not on sale.", this);

            int layer = LayerMask.NameToLayer(SpotLayer);
            for (int i = 0; i < items.Count && i < Spots.Length; i++)
            {
                if (!stock.TryGetPrefab(Settings, Category, i, out HeldItemBase prefab))
                {
                    // Seen on an MPPM clone: the settings asset outlived a reload of the item prefabs (dead references).
                    Debug.LogError($"[{nameof(ShopStand)}] {Category} spot {i}: no prefab in {Settings.name} (null or destroyed reference); the spot stays empty.", this);
                    continue;
                }
                GameObject display = ShopDisplayModel.Build(prefab, Spots[i], _goods.DisplayEuler, _goods.DisplaySink,
                    out Bounds bounds, out Renderer[] renderers, _goods.DisplayScale);
                if (display == null) continue;
                if (prefab.TryGetComponent(out IShopVariant variant)) variant.ApplyToDisplay(renderers, Site.Plan.ShopSeed, Category, i);

                // The aim target: a solid box around the display on the item layer (players walk through it, items don't).
                var target = new GameObject($"Spot{i + 1}_Target");
                target.layer = layer >= 0 ? layer : 0;
                target.transform.SetParent(Spots[i], false);
                BoxCollider box = target.AddComponent<BoxCollider>();
                box.center = bounds.center;
                box.size = bounds.size + Vector3.one * SpotPadding * 2f;

                ShopSpot spot = target.AddComponent<ShopSpot>();
                spot.Setup(this, i, display, renderers, Describe(prefab));
                _shown.Add(spot);
            }
        }

        protected override void Refresh()
        {
            if (_goods == null) return;
            bool any = false;
            foreach (ShopSpot spot in _shown)
            {
                bool sold = Shop != null && Shop.IsSold(StationIndex, Category, spot.Index);
                spot.SetAvailable(!sold);
                any |= !sold;
            }
            ShowPrice(Price, any);
        }

        public override bool TryGetGoodsPosition(int spot, out Vector3 position)
        {
            position = default;
            if (spot < 0 || spot >= Spots.Length || Spots[spot] == null) return false;
            position = Spots[spot].position;
            return true;
        }

        public bool IsAvailable(int spot) =>
            _goods != null && Shop != null && !Shop.IsSold(StationIndex, Category, spot);

        public string CaptionFor(ShopSpot spot) => Caption(spot.Title, Price, spot.Description);

        public float HoldSecondsFor(ShopSpot spot) => HoldSecondsFor(Price);

        public void OrderFrom(ShopSpot spot) => Order(spot.Index, Price, spot.transform.position);

        private (string Title, string Description) Describe(HeldItemBase prefab) =>
            prefab is IShopDescribed described
                ? (described.ShopTitle, described.ShopDescription)
                : (_goods.Title, _goods.Description);
    }
}
