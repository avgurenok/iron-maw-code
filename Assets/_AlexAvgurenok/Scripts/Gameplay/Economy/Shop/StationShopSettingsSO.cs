using Avgurenok.API;
using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>One pedestal's goods: what may lie on it, how many, at what price.</summary>
    [Serializable]
    public class ShopGoods
    {
        public ShopCategory Category;
        [Tooltip("Caption title under the crosshair. Items that describe themselves (hats) override it.")]
        public string Title = "ITEM";
        [Tooltip("What it does, one short line in the machine's voice. Items that describe themselves override it.")]
        public string Description = string.Empty;
        [Tooltip("Pool of prefabs (registered network prefabs). Each display spot shows one of them.")]
        public HeldItemBase[] Prefabs = Array.Empty<HeldItemBase>();
        [Min(0)] public int Price = 100;
        [Tooltip("Items on display per station, inclusive. Capped by the pedestal's spots.")]
        [Min(0)] public int MinCount = 1;
        [Min(0)] public int MaxCount = 1;
        [Tooltip("No prefab twice on one pedestal (hats).")]
        public bool DistinctPrefabs;
        [Tooltip("Rotation of the display copy on its spot (spot space, Y up).")]
        public Vector3 DisplayEuler;
        [Tooltip("Share of the display's height sunk below the spot (a hat on a head form).")]
        [Range(0f, 0.9f)] public float DisplaySink;
        [Tooltip("Scale of the display copy only (small goods read from the aisle); what the crew gets keeps its size.")]
        [Min(0.1f)] public float DisplayScale = 1f;
    }

    /// <summary>An infinite dispenser: one product, the price rises with every purchase at the same station.</summary>
    [Serializable]
    public class ShopDispenserGoods
    {
        public ShopCategory Category;
        public string Title = "ITEM";
        public string Description = string.Empty;
        public HeldItemBase Prefab;
        [Tooltip("Price of the first purchase at a station.")]
        [Min(0)] public int BasePrice = 50;
        [Tooltip("Arithmetic part: each purchase adds this much.")]
        [Min(0)] public int PriceStep = 10;
        [Tooltip("Geometric part: each purchase multiplies by this (keep it weak, 1.03-1.1).")]
        [Range(1f, 2f)] public float PriceGrowth = 1.05f;
        public Vector3 DisplayEuler;
    }

    /// <summary>
    /// Station shop data: the goods on every pedestal and dispenser, prices, the free coal and the purchase interaction.
    /// No logic beyond lookups and the price formula; StationShop sells, ShopStand / ShopDispenser show.
    /// Prices: the crew starts with 3 grapple hooks + 1 flashlight + 5 spare (EconomySettings.StartingBalance).
    /// </summary>
    [CreateAssetMenu(fileName = "StationShopSettings", menuName = "IRON MAW/Economy/Station Shop Settings")]
    public class StationShopSettingsSO : ScriptableObject
    {
        /// <summary>The CRT price sign shows 4 digits.</summary>
        public const int MaxPrice = 9999;

        [Header("Goods")]
        [SerializeField] private ShopGoods[] _pedestals = Array.Empty<ShopGoods>();
        [SerializeField] private ShopDispenserGoods[] _dispensers = Array.Empty<ShopDispenserGoods>();

        [Header("Free coal box (every station)")]
        [SerializeField] private HeldItemBase _coalSmall;
        [SerializeField] private HeldItemBase _coalBig;
        [Tooltip("Station 0: always this many. Together they must pass ThrottleLever._firstDeparturePressure (30) with spare: " +
                 "CoalSmall 8, CoalBig 20 pressure. Mostly big lumps, so there are few pieces to carry.")]
        [SerializeField, Min(0)] private int _startCoalSmall = 4;
        [SerializeField, Min(0)] private int _startCoalBig = 5;
        [Tooltip("Later stations: base CoalSmall count, inclusive (station 1 gets exactly this).")]
        [SerializeField] private Vector2Int _stationCoalSmall = new(1, 4);
        [Tooltip("Later stations: +1 CoalSmall every this many stations past station 1 (fuel demand grows with the legs).")]
        [SerializeField, Min(1)] private int _stationCoalBonusEvery = 2;
        [Tooltip("Cap of that bonus, pieces.")]
        [SerializeField, Min(0)] private int _stationCoalBonusMax = 5;
        [Tooltip("Rare extra in the free box: one cigarette pack lies among the coal.")]
        [SerializeField] private HeldItemBase _bonusPack;
        [Tooltip("Chance per station that the bonus pack appears (0.04 = 4%).")]
        [SerializeField, Range(0f, 1f)] private float _bonusPackChance = 0.04f;
        [Tooltip("First station index that may hold the bonus pack (station 0 never does).")]
        [SerializeField, Min(1)] private int _bonusPackFromStation = 1;

        [Header("Purchase")]
        [Tooltip("E hold to buy, s: the wallet is the whole crew's, no buying by accident.")]
        [SerializeField, Min(0.05f)] private float _buyHoldSeconds = 0.6f;
        [Tooltip("Server: max distance from the buyer to the goods, m.")]
        [SerializeField, Min(1f)] private float _maxBuyDistance = 5f;
        // Purchase / denied sounds: AudioTuning -> Station.shopPurchase / shopDenied.
        [Tooltip("Under-crosshair notice when the crew can't pay.")]
        [SerializeField] private string _insufficientNotice = "INSUFFICIENT FUNDS.";
        [Tooltip("Notice when the shop is closed (the train is not docked).")]
        [SerializeField] private string _closedNotice = "COUNTER CLOSED UNTIL ARRIVAL.";

        public ShopGoods[] Pedestals => _pedestals;
        public ShopDispenserGoods[] Dispensers => _dispensers;
        public HeldItemBase CoalSmall => _coalSmall;
        public HeldItemBase CoalBig => _coalBig;
        public int StartCoalSmall => _startCoalSmall;
        public int StartCoalBig => _startCoalBig;
        public Vector2Int StationCoalSmall => _stationCoalSmall;
        /// <summary>Extra free CoalSmall at station &gt;= 1: +1 every N stations past station 1, capped.</summary>
        public int StationCoalBonus(int station) =>
            station <= 1 ? 0 : Mathf.Min(_stationCoalBonusMax, (station - 1) / Mathf.Max(1, _stationCoalBonusEvery));
        public HeldItemBase BonusPack => _bonusPack;
        public float BonusPackChance => _bonusPackChance;
        public int BonusPackFromStation => _bonusPackFromStation;
        public float BuyHoldSeconds => _buyHoldSeconds;
        public float MaxBuyDistance => _maxBuyDistance;
        public string InsufficientNotice => _insufficientNotice;
        public string ClosedNotice => _closedNotice;

        public ShopGoods GetPedestal(ShopCategory category)
        {
            foreach (ShopGoods goods in _pedestals)
                if (goods != null && goods.Category == category) return goods;
            return null;
        }

        public ShopDispenserGoods GetDispenser(ShopCategory category)
        {
            foreach (ShopDispenserGoods goods in _dispensers)
                if (goods != null && goods.Category == category) return goods;
            return null;
        }

        /// <summary>Price of the next item from a dispenser after <paramref name="bought"/> purchases at this station.</summary>
        public static int DispenserPrice(ShopDispenserGoods goods, int bought)
        {
            if (goods == null) return MaxPrice;
            double price = (goods.BasePrice + (double)goods.PriceStep * bought) * Math.Pow(goods.PriceGrowth, bought);
            return (int)Math.Min(MaxPrice, Math.Round(price));
        }

        /// <summary>"$40" style amount; same wording as the altar and price tags.</summary>
        public static string FormatPrice(int price) => RemnantPriceCaption.Format(price);
    }
}
