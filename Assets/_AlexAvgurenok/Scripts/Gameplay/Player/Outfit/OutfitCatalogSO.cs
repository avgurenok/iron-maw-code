using System.Collections.Generic;
using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Every outfit piece per slot. The list index IS the id that PlayerOutfit carries over the network and in
    /// PlayerPrefs: append only, never reorder or remove (retire a piece by hiding it in the shop instead).
    /// Index 0 of each slot is the starting piece and the fallback for unknown indices. Also the outfit meta shop:
    /// starters = index 0 of a slot and every face (faces are not sold); prices live on the pieces.
    /// </summary>
    [CreateAssetMenu(menuName = "IRON MAW/Player/Outfit Catalog", fileName = "OutfitCatalog")]
    public class OutfitCatalogSO : MetaShopCatalogSO, IOutfitCatalog
    {
        [Tooltip("Append only: the index is the network/save id.")]
        [SerializeField] private OutfitPieceSO[] _uniforms = System.Array.Empty<OutfitPieceSO>();
        [Tooltip("Append only: the index is the network/save id.")]
        [SerializeField] private OutfitPieceSO[] _boots = System.Array.Empty<OutfitPieceSO>();
        [Tooltip("Append only: the index is the network/save id. Empty = the face material keeps its own texture.")]
        [SerializeField] private OutfitPieceSO[] _faces = System.Array.Empty<OutfitPieceSO>();

        public IReadOnlyList<OutfitPieceSO> Of(OutfitSlot slot) => slot switch
        {
            OutfitSlot.Uniform => _uniforms,
            OutfitSlot.Boots => _boots,
            OutfitSlot.Face => _faces,
            _ => System.Array.Empty<OutfitPieceSO>(),
        };

        /// <summary>The piece at an index; index 0 when out of range (a newer build's piece); null for an empty slot.</summary>
        public OutfitPieceSO Get(OutfitSlot slot, byte index)
        {
            IReadOnlyList<OutfitPieceSO> pieces = Of(slot);
            if (pieces.Count == 0) return null;
            return index < pieces.Count && pieces[index] != null ? pieces[index] : pieces[0];
        }

        /// <summary>Finds a piece by its save id.</summary>
        public bool TryFind(string id, out OutfitSlot slot, out byte index)
        {
            foreach (OutfitSlot s in new[] { OutfitSlot.Uniform, OutfitSlot.Boots, OutfitSlot.Face })
            {
                IReadOnlyList<OutfitPieceSO> pieces = Of(s);
                for (int i = 0; i < pieces.Count && i <= byte.MaxValue; i++)
                {
                    if (pieces[i] == null || pieces[i].Id != id) continue;
                    slot = s;
                    index = (byte)i;
                    return true;
                }
            }
            slot = default;
            index = 0;
            return false;
        }

        public override string ShopId => "outfits";

        public override IEnumerable<MetaShopItemSO> Items
        {
            get
            {
                foreach (OutfitPieceSO p in _uniforms) yield return p;
                foreach (OutfitPieceSO p in _boots) yield return p;
                foreach (OutfitPieceSO p in _faces) yield return p;
            }
        }

        protected override bool IsStarterItem(MetaShopItemSO item) =>
            item is OutfitPieceSO piece && (piece.Slot == OutfitSlot.Face || (TryFind(piece.Id, out _, out byte index) && index == 0));

        /// <summary>Id of the piece at an index; false for an empty slot or an index this build does not know (no fallback).</summary>
        public bool TryGetId(OutfitSlot slot, byte index, out string id)
        {
            IReadOnlyList<OutfitPieceSO> pieces = Of(slot);
            id = index < pieces.Count && pieces[index] != null ? pieces[index].Id : null;
            return !string.IsNullOrEmpty(id);
        }

        /// <summary>Save id of each slot's piece, for logs and the future account record.</summary>
        public string Describe(PlayerOutfit outfit) =>
            $"{Get(OutfitSlot.Uniform, outfit.Uniform)?.Id ?? "-"} / {Get(OutfitSlot.Boots, outfit.Boots)?.Id ?? "-"} / {Get(OutfitSlot.Face, outfit.Face)?.Id ?? "-"}";

#if UNITY_EDITOR
        public void EditorSet(OutfitPieceSO[] uniforms, OutfitPieceSO[] boots, OutfitPieceSO[] faces)
        {
            _uniforms = uniforms;
            _boots = boots;
            _faces = faces;
        }
#endif
    }
}
