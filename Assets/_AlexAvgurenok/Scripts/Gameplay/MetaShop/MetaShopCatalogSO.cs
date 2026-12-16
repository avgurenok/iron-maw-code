using System.Collections.Generic;
using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Base of every main-menu meta shop catalog (outfits now, Carriers later). A subclass lists its items and says which
    /// are starters; the Sovereign wallet (Core) sees it as IMetaShopCatalog, handed in by the Bootstrapper
    /// (Bootstrapper._metaShops). Item Ids are global across shops.
    /// </summary>
    public abstract class MetaShopCatalogSO : ScriptableObject, IMetaShopCatalog
    {
        public abstract string ShopId { get; }

        /// <summary>Every item of this shop (nulls skipped by the callers below).</summary>
        public abstract IEnumerable<MetaShopItemSO> Items { get; }

        /// <summary>Free for everyone, never bought.</summary>
        protected abstract bool IsStarterItem(MetaShopItemSO item);

        public MetaShopItemSO FindItem(string itemId)
        {
            if (string.IsNullOrEmpty(itemId)) return null;
            foreach (MetaShopItemSO item in Items)
                if (item != null && item.Id == itemId) return item;
            return null;
        }

        public bool Contains(string itemId) => FindItem(itemId) != null;

        public bool IsStarter(string itemId)
        {
            MetaShopItemSO item = FindItem(itemId);
            return item != null && IsStarterItem(item);
        }

        public int PriceOf(string itemId)
        {
            MetaShopItemSO item = FindItem(itemId);
            return item == null || IsStarterItem(item) ? 0 : item.Price;
        }

        public IEnumerable<string> AllIds
        {
            get
            {
                foreach (MetaShopItemSO item in Items)
                    if (item != null && !string.IsNullOrEmpty(item.Id)) yield return item.Id;
            }
        }
    }
}
