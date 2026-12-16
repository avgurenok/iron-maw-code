using Cysharp.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Threading;

namespace Avgurenok.API
{
    /// <summary>Fixed rules of the account currency (Sovereigns). Run money ($, code Money) is a different thing.</summary>
    public static class SovereignRules
    {
        /// <summary>Altar dollars per Sovereign. The remainder is kept: $7 + $5 = 1 Sovereign and $2 toward the next.</summary>
        public const int DollarsPerSovereign = 10;

        /// <summary>
        /// First StationDirector.StationIndex whose altar income counts (anti-farm). StationIndex is the station the
        /// Carrier stands at or last left: 0 = the tutorial start (Repository 001), 1 = after leg 0, 2 = Repository 003.
        /// </summary>
        public const int FirstCountedStation = 2;

        /// <summary>Whole Sovereigns in a dollar total (floor; negative totals give 0).</summary>
        public static long SovereignsIn(double dollars) => dollars <= 0.0 ? 0L : (long)Math.Floor(dollars / DollarsPerSovereign);
    }

    /// <summary>Outcome of a meta shop purchase, for the shop UI feedback.</summary>
    public enum SovereignBuyResult : byte { Bought, AlreadyOwned, NotEnough, NotForSale, UnknownItem, NotReady }

    /// <summary>
    /// The contributor's Sovereign account: balance and owned meta shop items (by global item Id), stored with the player
    /// statistics (sealed PlayerPrefs + Cloud Save merge). Shop-agnostic: items of every IMetaShopCatalog by global Id. Balance = floor(credited dollars / 10) - spent.
    /// Loads lazily on first use; every change is saved at once.
    /// </summary>
    public interface ISovereignWallet : IService
    {
        bool IsInitialized { get; }

        /// <summary>Every registered meta shop (Bootstrapper._metaShops).</summary>
        IReadOnlyList<IMetaShopCatalog> Shops { get; }

        /// <summary>Sovereigns available. May be below 0 only after a merge of offline spending on two devices.</summary>
        long Balance { get; }

        /// <summary>Dollars credited toward the next Sovereign (0..9).</summary>
        int DollarRemainder { get; }

        /// <summary>(old, new) every time the balance moves: credit, spend, load, account switch, cloud merge.</summary>
        event Action<long, long> OnBalanceChanged;

        /// <summary>The owned set changed (purchase, load, account switch, cloud merge).</summary>
        event Action OnOwnershipChanged;

        /// <summary>Paid items bought in any meta shop (starters are not listed; Owns answers true for them).</summary>
        IReadOnlyCollection<string> OwnedIds { get; }

        /// <summary>True for a bought item and for every starter item of a registered shop.</summary>
        bool Owns(string itemId);

        /// <summary>True when every slot of the outfit is owned (unknown indices count as the starter).</summary>
        bool OwnsOutfit(PlayerOutfit outfit);

        /// <summary>The outfit with every slot that is not owned replaced by the starter piece.</summary>
        PlayerOutfit Wearable(PlayerOutfit outfit);

        /// <summary>Price of an item in Sovereigns (from its shop); 0 = free or not for sale.</summary>
        int PriceOf(string itemId);

        /// <summary>Takes Sovereigns only if the balance covers it. Never goes below 0 on this device.</summary>
        bool TrySpend(int amount, string reason);

        /// <summary>Buys an item at its shop price: spend and ownership are saved together.</summary>
        SovereignBuyResult TryBuy(string itemId);

        /// <summary>
        /// Adds altar dollars that count (already gated by station on the server). Returns the whole Sovereigns this
        /// credit completed (the remainder carries over).
        /// </summary>
        long CreditDollars(int dollars, string reason);

        /// <summary>Account mode: merges with Cloud Save now (call when the shop opens). Local mode: no-op.</summary>
        UniTask RefreshAsync(CancellationToken ct = default);

        // ─── Dev (cheats) ─────────────────────────────────────────────────────
        void Dev_Grant(long sovereigns);
        void Dev_SetOwned(string itemId, bool owned);
        void Dev_ClearOwned();
    }
}
