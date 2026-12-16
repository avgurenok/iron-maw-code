using Avgurenok.API;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Carries the player's outfit to every client. The owner writes its profile outfit (IPlayerLocalProfile.Outfit)
    /// into an owner-write NetworkVariable on spawn and whenever the profile changes; every machine, late joiners
    /// included, dresses the body (ForgottenAppearance) from it. The owner's first-person clone mirrors the body's
    /// materials, so it follows without its own code. The death corpse copies Current at the moment of death.
    ///
    /// Callers: change the saved choice with IPlayerInfoWriteService.SetOutfit (menu, shop); this follows.
    /// Owner_Wear is a session-only override (cheats, try-on) that the next profile change replaces.
    /// Cosmetic only, so the owner is trusted; an unknown index falls back to the slot's starting piece.
    /// </summary>
    public class PlayerOutfitSync : NetworkBehaviour
    {
        [SerializeField, RequiredValue] private ForgottenAppearance _appearance;

        private readonly NetworkVariable<PlayerOutfit> _outfit = new(
            default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

        private IPlayerLocalProfile _profile;
        private PlayerOutfit _perksFor;
        private OutfitPerkSet _perks;
        private bool _perksResolved;

        /// <summary>The outfit this player wears on every machine.</summary>
        public PlayerOutfit Current => _outfit.Value;

        /// <summary>
        /// Perks of the worn pieces (meta shop bonuses), from the synced outfit, so every machine agrees once it has
        /// the value. Cached per outfit.
        /// </summary>
        public OutfitPerkSet Perks
        {
            get
            {
                PlayerOutfit current = _outfit.Value;
                if (_perksResolved && current == _perksFor) return _perks;
                _perks = OutfitPerkSet.Resolve(_appearance != null ? _appearance.Catalog : null, current);
                _perksFor = current;
                _perksResolved = true;
                return _perks;
            }
        }

        /// <summary>All machines: the synced outfit changed (old, new). PlayerHealth tops up max health from it on the server.</summary>
        public event System.Action<PlayerOutfit, PlayerOutfit> OnOutfitChanged;

        public ForgottenAppearance Appearance => _appearance;

        public override void OnNetworkSpawn()
        {
            _outfit.OnValueChanged += HandleOutfitChanged;
            if (IsOwner && ServiceLocator.TryResolve(out _profile))
            {
                _profile.OnOutfitChanged += Owner_Wear;
                _outfit.Value = _profile.Outfit;
            }
            _appearance.SetOutfit(_outfit.Value);
        }

        public override void OnNetworkDespawn()
        {
            _outfit.OnValueChanged -= HandleOutfitChanged;
            if (_profile != null) _profile.OnOutfitChanged -= Owner_Wear;
            _profile = null;
        }

        /// <summary>Owner-only: wear this outfit now, on every client. Not saved.</summary>
        public void Owner_Wear(PlayerOutfit outfit)
        {
            if (!IsSpawned || !IsOwner)
            {
                Debug.LogError($"[{nameof(PlayerOutfitSync)}] Owner_Wear({outfit}) on {name}: only the spawned owner may change its outfit.", this);
                return;
            }
            _outfit.Value = outfit;
            _appearance.SetOutfit(outfit); // OnValueChanged also fires for the writer; this keeps it explicit and idempotent
        }

        private void HandleOutfitChanged(PlayerOutfit previous, PlayerOutfit current)
        {
            _appearance.SetOutfit(current);
            OnOutfitChanged?.Invoke(previous, current);
        }
    }
}
