using Avgurenok.API;
using System.Collections.Generic;
using System.Linq;

namespace Avgurenok.Boot.Cheats
{
    /// <summary>
    /// The Sovereign account (meta shop currency) of the local contributor. Changes are saved at once; in account mode
    /// they sync like any other change (owned items merge as a union, so an account cannot lose them by a local reset).
    /// </summary>
    public class MetaCheats : CheatModule
    {
        public override string Title => "Meta";

        public override string Status()
        {
            if (!ServiceLocator.TryResolve(out ISovereignWallet wallet) || !wallet.IsInitialized) return string.Empty;
            return Describe(wallet);
        }

        public static string Describe(ISovereignWallet wallet)
        {
            IReadOnlyCollection<string> owned = wallet.OwnedIds;
            return $"sov={wallet.Balance} rem=${wallet.DollarRemainder} owned=[{(owned.Count == 0 ? "-" : string.Join(",", owned.OrderBy(x => x)))}]";
        }

        public override void RegisterCommands(CheatConsole console)
        {
            Command(console, "sov", "[n]", "show the Sovereign balance; n > 0 grants n, n < 0 takes n (may go below 0)", a =>
            {
                if (!TryWallet("sov", out ISovereignWallet wallet)) return null;
                if (a.Has(0)) wallet.Dev_Grant(a.Int(0));
                return Describe(wallet);
            });
            Command(console, "own", "[id|all|reset]", "mark a meta shop item owned without paying (no args: list items); all = every paid item of every shop; reset = clear the owned set (account: the cloud copy brings them back on the next sync)", a =>
            {
                if (!TryWallet("own", out ISovereignWallet wallet)) return null;
                string arg = a.String(0);
                if (string.IsNullOrEmpty(arg)) return $"{Describe(wallet)}; items: {ListItems(wallet)}";
                if (arg == "reset") wallet.Dev_ClearOwned();
                else if (arg == "all")
                {
                    foreach (IMetaShopCatalog shop in wallet.Shops)
                        foreach (string id in shop.AllIds)
                            if (!shop.IsStarter(id)) wallet.Dev_SetOwned(id, true);
                }
                else if (wallet.Shops.Any(s => s.Contains(arg))) wallet.Dev_SetOwned(arg, true);
                else return $"unknown item '{arg}'; items: {ListItems(wallet)}";
                return Describe(wallet);
            });
            Command(console, "shop", "[open|close|pick id|press]", "main-menu wardrobe: open/close it, pick (select) a piece as a click would, press the receipt button (BUY/WEAR); no args: its state", a =>
            {
                if (!ServiceLocator.TryResolve(out IRuntimeRegistry registry) || !registry.TryGetFirst(out UI.MainMenuUIHost host) || host.Menu == null)
                {
                    Refuse("shop", "no main menu (the wardrobe lives in the main menu only).");
                    return null;
                }
                UI.WardrobeUIPanel panel = host.Panels.Wardrobe;
                switch (a.String(0))
                {
                    case "open": host.OpenWardrobe(); break;
                    case "close": host.Menu.Close(panel); break;
                    case "pick":
                        if (!panel.Dev_Select(a.String(1))) return $"cannot pick '{a.String(1)}': {panel.Dev_Describe()}";
                        break;
                    case "press": return panel.Dev_PressAction();
                }
                return panel.Dev_Describe();
            });
            Command(console, "buy", "[id]", "buy a meta shop item at its price through the real purchase path (TryBuy; no args: list items)", a =>
            {
                if (!TryWallet("buy", out ISovereignWallet wallet)) return null;
                string id = a.String(0);
                if (string.IsNullOrEmpty(id)) return $"items: {ListItems(wallet)}";
                SovereignBuyResult result = wallet.TryBuy(id);
                return $"{result} {id} (price {wallet.PriceOf(id)}): {Describe(wallet)}";
            });
        }

        private static string ListItems(ISovereignWallet wallet) => string.Join("; ", wallet.Shops.Select(shop =>
            $"{shop.ShopId}: " + string.Join(", ", shop.AllIds.Select(id => shop.IsStarter(id) ? $"{id}(starter)" : $"{id}={shop.PriceOf(id)}"))));

        private bool TryWallet(string command, out ISovereignWallet wallet)
        {
            if (ServiceLocator.TryResolve(out wallet) && wallet.IsInitialized) return true;
            Refuse(command, "ISovereignWallet is not ready.");
            return false;
        }
    }
}
