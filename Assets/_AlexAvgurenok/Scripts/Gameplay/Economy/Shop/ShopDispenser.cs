using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// An infinite dispenser (coal, adrenalin): aim at the cabinet and hold E. Never runs out; each issue at this station
    /// makes the next one dearer (StationShopSettingsSO.DispenserPrice) and the sign follows. Its spots only show the
    /// product (syringes behind the adrenalin window; the coal hopper shows its heap in the model) and are never emptied.
    /// </summary>
    public class ShopDispenser : ShopCounter, IInteractable, IHoldInteractable, IInteractionPrompt, IAimCaption
    {
        private ShopDispenserGoods _goods;
        private Renderer[] _outline = System.Array.Empty<Renderer>();

        public int Priority => 2;
        public bool CanInteract => _goods != null && Shop != null;
        public float HoldSeconds => _goods != null ? HoldSecondsFor(Price) : 0f;
        string IInteractionPrompt.InteractionPrompt => HoldSeconds > 0f ? ControlHints.HoldBuy : ControlHints.Buy;

        public string AimCaption => _goods != null ? Caption(_goods.Title, Price, _goods.Description) : null;

        private int Price => Shop != null ? Shop.DispenserPrice(StationIndex, Category) : StationShopSettingsSO.MaxPrice;

        protected override void BuildDisplays()
        {
            _goods = Settings.GetDispenser(Category);
            if (_goods == null)
            {
                Debug.LogError($"[{nameof(ShopDispenser)}] No dispenser goods for {Category} in {Settings.name}.", this);
                return;
            }
            foreach (Transform spot in Spots)
                ShopDisplayModel.Build(_goods.Prefab, spot, _goods.DisplayEuler, 0f, out _, out _);

            // Cabinet only: the sign's face and the display copies would outline as noise.
            var list = new System.Collections.Generic.List<Renderer>();
            foreach (MeshRenderer r in GetComponents<MeshRenderer>()) list.Add(r);
            _outline = list.ToArray();
        }

        protected override void Refresh()
        {
            if (_goods == null) return;
            ShowPrice(Price, hasGoods: true);
        }

        public override bool TryGetGoodsPosition(int spot, out Vector3 position)
        {
            position = transform.position;
            return true;
        }

        public void Interact()
        {
            if (_goods != null) Order(0, Price, transform.position + Vector3.up);
        }

        public void HoldStarted() { }

        public void HoldCanceled() { }

        Renderer[] IHighlightable.GetOutlineRenderers() => _outline;
    }
}
