using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// One item on a pedestal: the aim target (a box around the display copy), its caption and the E hold that orders it.
    /// Hidden with its display once sold at this station.
    /// </summary>
    public class ShopSpot : MonoBehaviour, IInteractable, IHoldInteractable, IInteractionPrompt, IAimCaption
    {
        private ShopStand _stand;
        private GameObject _display;
        private Renderer[] _renderers = System.Array.Empty<Renderer>();
        private Collider _collider;

        public int Index { get; private set; }
        public string Title { get; private set; }
        public string Description { get; private set; }

        // Above loose items (they may lie on a pedestal), below doors and cab controls.
        public int Priority => 2;
        public bool CanInteract => _stand != null && _stand.IsAvailable(Index);
        public float HoldSeconds => _stand != null ? _stand.HoldSecondsFor(this) : 0f;
        string IInteractionPrompt.InteractionPrompt => HoldSeconds > 0f ? ControlHints.HoldBuy : ControlHints.Buy;

        public string AimCaption => CanInteract ? _stand.CaptionFor(this) : null;

        public void Setup(ShopStand stand, int index, GameObject display, Renderer[] renderers, (string Title, string Description) text)
        {
            _stand = stand;
            Index = index;
            _display = display;
            _renderers = renderers ?? System.Array.Empty<Renderer>();
            (Title, Description) = text;
            _collider = GetComponent<Collider>();
        }

        public void SetAvailable(bool available)
        {
            if (_display != null && _display.activeSelf != available) _display.SetActive(available);
            if (_collider != null) _collider.enabled = available;
        }

        public void Interact() => _stand?.OrderFrom(this);

        public void HoldStarted() { }

        public void HoldCanceled() { }

        Renderer[] IHighlightable.GetOutlineRenderers() => _renderers;
    }
}
