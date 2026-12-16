using Avgurenok.API;
using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>A shop prop the StationBuilder hands its station and category to right after instantiating it.</summary>
    public interface IStationShopProp
    {
        void Bind(StationSite site, ShopCategory category);
    }

    /// <summary>Registry face of a ShopCounter (the registry indexes interfaces, not base classes).</summary>
    public interface IShopCounter : IRuntimable
    {
        ShopCategory Category { get; }
        StationSite Site { get; }
        int StationIndex { get; }
        int SpotCount { get; }
        bool TryGetGoodsPosition(int spot, out Vector3 position);
    }

    /// <summary>
    /// One category of goods at one station: a pedestal (ShopStand) or a dispenser (ShopDispenser). Local scenery on every
    /// machine; it shows the goods and the price and turns the local player's hold of E into an order to StationShop,
    /// which owns the state and decides. Registered so the server can find a station's counter and check reach.
    /// </summary>
    public abstract class ShopCounter : MonoBehaviour, IStationShopProp, IShopCounter
    {
        [SerializeField] private ShopCategory _category;
        [Tooltip("Display spots (kit *_Spot#_Socket), in order. Filled by the station kit builder.")]
        [SerializeField] private Transform[] _spots = Array.Empty<Transform>();
        [Tooltip("CRT price sign (kit Shop_PriceSign under the Sign socket). Filled by the station kit builder.")]
        [SerializeField] private ShopPriceSign _sign;

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private IDisposable _shopSubscription;
        private bool _built;

        public ShopCategory Category => _category;
        public StationSite Site { get; private set; }
        public int StationIndex => Site != null ? Site.Index : -1;
        public int SpotCount => _spots.Length;
        protected Transform[] Spots => _spots;
        protected StationShop Shop { get; private set; }
        protected StationShopSettingsSO Settings => Shop != null ? Shop.Settings : null;

        public void Bind(StationSite site, ShopCategory category)
        {
            Site = site;
            _category = category;
        }

        protected virtual void OnEnable()
        {
            if (!Application.isPlaying) return; // editor world preview: no services, nothing to sell
            _registry.Value.Register<IShopCounter>(this);
            _shopSubscription = _registry.Value.Subscribe<StationShop>(Attach, Detach);
        }

        protected virtual void OnDisable()
        {
            if (!Application.isPlaying) return;
            _shopSubscription?.Dispose();
            _shopSubscription = null;
            Detach(Shop);
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry)) registry.Unregister<IShopCounter>(this);
        }

        private void Start()
        {
            if (Site == null) Site = GetComponentInParent<StationSite>();
            TryBuild();
        }

        private void Attach(StationShop shop)
        {
            Detach(Shop);
            Shop = shop;
            Shop.StateChanged += Refresh;
            if (Shop.Wallet != null) Shop.Wallet.BalanceChanged += HandleBalanceChanged;
            TryBuild();
            Refresh();
        }

        private void Detach(StationShop shop)
        {
            if (shop == null || shop != Shop) return;
            Shop.StateChanged -= Refresh;
            if (Shop.Wallet != null) Shop.Wallet.BalanceChanged -= HandleBalanceChanged;
            Shop = null;
        }

        private void HandleBalanceChanged(int _, int __) => Refresh();

        private void TryBuild()
        {
            if (_built || Shop == null || Site == null) return;
            _built = true;
            BuildDisplays();
            Refresh();
        }

        /// <summary>Puts the display copies on the spots, once the shop (settings, stock) is known.</summary>
        protected abstract void BuildDisplays();

        /// <summary>Shows sold / remaining goods and the price on the sign.</summary>
        protected abstract void Refresh();

        /// <summary>Server: where the goods of a spot are, for the reach check.</summary>
        public abstract bool TryGetGoodsPosition(int spot, out Vector3 position);

        protected void ShowPrice(int price, bool hasGoods)
        {
            if (_sign == null) return;
            if (!hasGoods) _sign.ShowEmpty();
            else _sign.ShowPrice(price, Shop != null && Shop.Wallet != null && Shop.Wallet.Balance >= price);
        }

        /// <summary>"FLASHLIGHT - $40\nPortable light."</summary>
        protected static string Caption(string title, int price, string description)
        {
            string head = $"{Loc.T(title)} - {StationShopSettingsSO.FormatPrice(price)}";
            if (string.IsNullOrEmpty(description)) return head;
            // One key per description line (a hat's text and its wear hint are two lines).
            string[] lines = description.Split('\n');
            for (int i = 0; i < lines.Length; i++) lines[i] = WrapWords(Loc.T(lines[i]), CaptionColumns);
            return head + "\n" + string.Join("\n", lines);
        }

        /// <summary>Monospace columns of one caption line; the notice font is 8 px wide on a 480 px canvas.</summary>
        private const int CaptionColumns = 44;

        /// <summary>Breaks a translated line at spaces so no row exceeds <paramref name="columns"/>; a longer word stays whole.</summary>
        private static string WrapWords(string text, int columns)
        {
            if (string.IsNullOrEmpty(text) || text.Length <= columns) return text;
            var sb = new System.Text.StringBuilder(text.Length + 4);
            int rowLength = 0;
            foreach (string word in text.Split(' '))
            {
                if (rowLength > 0 && rowLength + 1 + word.Length > columns)
                {
                    sb.Append('\n');
                    rowLength = 0;
                }
                else if (rowLength > 0)
                {
                    sb.Append(' ');
                    rowLength++;
                }
                sb.Append(word);
                rowLength += word.Length;
            }
            return sb.ToString();
        }

        /// <summary>Hold time for the local player now; 0 when the order would be refused, so E answers at once.</summary>
        protected float HoldSecondsFor(int price) =>
            Shop != null && Shop.IsOpenAt(StationIndex) && Shop.Wallet != null && Shop.Wallet.Balance >= price
                ? Settings.BuyHoldSeconds
                : 0f;

        /// <summary>Local player finished the hold (or pressed E on a refused order): refuse here or send the order.</summary>
        protected void Order(int spot, int price, Vector3 feedbackAt)
        {
            if (Shop == null) return;
            if (!Shop.IsOpenAt(StationIndex))
            {
                Shop.ShowRefusal(Settings.ClosedNotice, feedbackAt);
                return;
            }
            if (Shop.Wallet == null || Shop.Wallet.Balance < price)
            {
                Shop.ShowRefusal(Settings.InsufficientNotice, feedbackAt);
                return;
            }
            Shop.RequestBuy(StationIndex, _category, spot);
        }

#if UNITY_EDITOR
        public void EditorSetup(ShopCategory category, Transform[] spots, ShopPriceSign sign)
        {
            _category = category;
            _spots = spots ?? Array.Empty<Transform>();
            _sign = sign;
        }
#endif
    }
}
