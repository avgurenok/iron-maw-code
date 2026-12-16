using Avgurenok.API;
using Cysharp.Threading.Tasks;
using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace Avgurenok.Core
{
    /// <summary>
    /// ISovereignWallet: the Sovereign balance and the owned meta shop items live in the statistics record (format 5), so
    /// they share its seal, account cache and Cloud Save merge. Every wallet change is saved at once (a crash loses
    /// nothing); a purchase also syncs at once in account mode. Shop-agnostic: items are found in the registered
    /// IMetaShopCatalogs by global Id; only OwnsOutfit/Wearable know the outfit slots.
    /// </summary>
    public sealed partial class PlayerStatsService : ISovereignWallet
    {
        private readonly IMetaShopCatalog[] _shops;
        private readonly IOutfitCatalog _outfits;

        // What the wallet events last told listeners: the next change is reported relative to it.
        private long _shownBalance;
        private readonly HashSet<string> _shownOwned = new(StringComparer.Ordinal);

        public PlayerStatsService(IEnumerable<IMetaShopCatalog> shops)
        {
            var list = new List<IMetaShopCatalog>();
            var seen = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (IMetaShopCatalog shop in shops ?? Array.Empty<IMetaShopCatalog>())
            {
                if (shop == null) continue;
                list.Add(shop);
                _outfits ??= shop as IOutfitCatalog;
                foreach (string id in shop.AllIds)
                {
                    if (seen.TryGetValue(id, out string other))
                        Debug.LogError($"[{nameof(PlayerStatsService)}] Meta shop item Id '{id}' is in both '{other}' and '{shop.ShopId}': Ids must be global.");
                    else seen[id] = shop.ShopId;
                }
            }
            _shops = list.ToArray();
            if (_outfits == null)
                Debug.LogError($"[{nameof(PlayerStatsService)}] No outfit catalog was handed in: only the starter outfit can be worn.");
        }

        public IReadOnlyList<IMetaShopCatalog> Shops => _shops;

        public long Balance
        {
            get
            {
                EnsureLoaded();
                return _record.SovBalance;
            }
        }

        public int DollarRemainder
        {
            get
            {
                EnsureLoaded();
                double dollars = _record.SovDollars;
                return dollars <= 0.0 ? 0 : (int)(dollars - SovereignRules.SovereignsIn(dollars) * SovereignRules.DollarsPerSovereign);
            }
        }

        public event Action<long, long> OnBalanceChanged;
        public event Action OnOwnershipChanged;

        public IReadOnlyCollection<string> OwnedIds
        {
            get
            {
                EnsureLoaded();
                return new List<string>(_record.Owned);
            }
        }

        public bool Owns(string itemId)
        {
            if (string.IsNullOrEmpty(itemId)) return false;
            if (FindShop(itemId)?.IsStarter(itemId) == true) return true;
            EnsureLoaded();
            return _record.Owns(itemId);
        }

        public bool OwnsOutfit(PlayerOutfit outfit) =>
            SlotOwned(OutfitSlot.Uniform, outfit.Uniform) && SlotOwned(OutfitSlot.Boots, outfit.Boots) && SlotOwned(OutfitSlot.Face, outfit.Face);

        public PlayerOutfit Wearable(PlayerOutfit outfit) => new(
            SlotOwned(OutfitSlot.Uniform, outfit.Uniform) ? outfit.Uniform : (byte)0,
            SlotOwned(OutfitSlot.Boots, outfit.Boots) ? outfit.Boots : (byte)0,
            SlotOwned(OutfitSlot.Face, outfit.Face) ? outfit.Face : (byte)0);

        // Index 0 is the starter of every slot. Any other index must be a known, owned piece.
        private bool SlotOwned(OutfitSlot slot, byte index)
        {
            if (index == 0) return true;
            if (_outfits == null || !_outfits.TryGetId(slot, index, out string id)) return false;
            return Owns(id);
        }

        public int PriceOf(string itemId)
        {
            IMetaShopCatalog shop = FindShop(itemId);
            return shop == null || shop.IsStarter(itemId) ? 0 : Math.Max(0, shop.PriceOf(itemId));
        }

        private IMetaShopCatalog FindShop(string itemId)
        {
            if (string.IsNullOrEmpty(itemId)) return null;
            foreach (IMetaShopCatalog shop in _shops)
                if (shop.Contains(itemId)) return shop;
            return null;
        }

        // ─── Changes ───────────────────────────────────────────────────────────

        public bool TrySpend(int amount, string reason)
        {
            if (amount <= 0)
            {
                Debug.LogWarning($"[{nameof(PlayerStatsService)}] Spend of {amount} Sovereigns refused ({reason}): not a positive amount.");
                return false;
            }
            EnsureLoaded();
            if (_persistBroken || _record.SovBalance < amount) return false;
            _record.SovSpent += amount;
            if (!CommitWallet(syncNow: true)) return false;
            if (_persistBroken)
            {
                // Not on disk: undo, a spend that vanishes on the next launch is worse than a refusal.
                _record.SovSpent -= amount;
                RaiseChanged();
                return false;
            }
            Debug.Log($"[{nameof(PlayerStatsService)}] -{amount} Sovereigns ({reason}): balance {_record.SovBalance}.");
            return true;
        }

        public SovereignBuyResult TryBuy(string itemId)
        {
            if (!IsInitialized) return SovereignBuyResult.NotReady;
            IMetaShopCatalog shop = FindShop(itemId);
            if (shop == null) return SovereignBuyResult.UnknownItem;
            if (shop.IsStarter(itemId)) return SovereignBuyResult.AlreadyOwned;
            EnsureLoaded();
            if (_persistBroken) return SovereignBuyResult.NotReady; // the purchase could not be stored
            if (_record.Owns(itemId)) return SovereignBuyResult.AlreadyOwned;
            int price = shop.PriceOf(itemId);
            if (price <= 0) return SovereignBuyResult.NotForSale;
            if (_record.SovBalance < price) return SovereignBuyResult.NotEnough;

            // Spend and ownership go into the same record and the same save: never one without the other.
            if (!_record.AddOwned(itemId))
            {
                Debug.LogError($"[{nameof(PlayerStatsService)}] '{itemId}' could not be added to the owned set (bad Id or set full).");
                return SovereignBuyResult.NotForSale;
            }
            _record.SovSpent += price;
            if (!CommitWallet(syncNow: true)) return SovereignBuyResult.NotReady;
            if (_persistBroken)
            {
                // The save failed: undo both halves so memory matches the disk.
                _record.RemoveOwned(itemId);
                _record.SovSpent -= price;
                RaiseChanged();
                return SovereignBuyResult.NotReady;
            }
            Debug.Log($"[{nameof(PlayerStatsService)}] Bought '{itemId}' in {shop.ShopId} for {price} Sovereigns: balance {_record.SovBalance}.");
            return SovereignBuyResult.Bought;
        }

        public long CreditDollars(int dollars, string reason)
        {
            if (dollars <= 0) return 0;
            EnsureLoaded();
            long before = SovereignRules.SovereignsIn(_record.SovDollars);
            _record.SovDollars += dollars;
            if (!CommitWallet(syncNow: false)) return 0;
            long minted = SovereignRules.SovereignsIn(_record.SovDollars) - before;
            Debug.Log($"[{nameof(PlayerStatsService)}] +${dollars} toward Sovereigns ({reason}): +{minted}, balance {_record.SovBalance}, remainder ${DollarRemainder}.");
            return minted;
        }

        public async UniTask RefreshAsync(CancellationToken ct = default)
        {
            EnsureLoaded();
            if (!_account) return;
            await SyncAsync(ct);
        }

        public void Dev_Grant(long sovereigns)
        {
            if (sovereigns == 0) return;
            EnsureLoaded();
            if (sovereigns > 0) _record.SovDollars += sovereigns * (double)SovereignRules.DollarsPerSovereign;
            else _record.SovSpent += -sovereigns; // forced: may go below zero, a dev tool
            CommitWallet(syncNow: false);
        }

        public void Dev_SetOwned(string itemId, bool owned)
        {
            EnsureLoaded();
            bool changed = owned ? _record.AddOwned(itemId) : _record.RemoveOwned(itemId);
            if (!changed && owned) Debug.LogWarning($"[{nameof(PlayerStatsService)}] '{itemId}' was not added (bad Id or set full).");
            CommitWallet(syncNow: false);
        }

        public void Dev_ClearOwned()
        {
            EnsureLoaded();
            _record.ClearOwned();
            CommitWallet(syncNow: false);
        }

        /// <summary>Checks the record, saves it now, optionally syncs, raises the events. False = the record was dropped.</summary>
        private bool CommitWallet(bool syncNow)
        {
            if (!_record.IsSane())
            {
                DropTamperedMemory();
                return false;
            }
            _dirty = true;
            Persist(force: true);
            if (syncNow) RequestSyncIfDue(force: true);
            RaiseChanged();
            return true;
        }

        /// <summary>Part of RaiseChanged: reports balance and ownership moves against what listeners last heard.</summary>
        private void RaiseWalletEvents()
        {
            if (!_loaded) return;
            long balance = _record.SovBalance;
            if (balance != _shownBalance)
            {
                long old = _shownBalance;
                _shownBalance = balance;
                OnBalanceChanged?.Invoke(old, balance);
            }
            if (!_shownOwned.SetEquals(_record.Owned))
            {
                _shownOwned.Clear();
                _shownOwned.UnionWith(_record.Owned);
                OnOwnershipChanged?.Invoke();
            }
        }
    }
}
