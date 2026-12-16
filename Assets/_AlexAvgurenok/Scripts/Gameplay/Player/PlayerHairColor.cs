using Avgurenok.API;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Paints the character's hair in the color its contributor picked on the card. The choice travels with the synced
    /// player registry (lobby data -> host -> everyone), so every machine finds the same byte for an owner id. The
    /// hair is found by its material name, so a model swap keeps working. A property block tints it: the shared
    /// material asset stays untouched. The player's FrostTintView, when present, applies it (see its base override).
    /// </summary>
    public class PlayerHairColor : NetworkBehaviour
    {
        private const string HairMaterialName = "M_Forgotten_Hair";
        // A ghost (PlayerBodyDamageView) wears this hair material instead, in the same color.
        private const string GhostHairMaterialName = "M_Forgotten_Hair_Ghost";
        private const float RetryPeriod = 0.5f;

        /// <summary>Whose hair this is: the player's own client id; a corpse overrides it with the dead player.</summary>
        protected virtual ulong HairOwnerClientId => OwnerClientId;

        private bool _applied;
        private float _nextTry;

        public override void OnNetworkSpawn()
        {
            _applied = false;
            _nextTry = 0f;
            TryApply();
        }

        // The registry entry can arrive a moment after the player object (clients fill it during the load).
        private void Update()
        {
            if (_applied || !IsSpawned || Time.unscaledTime < _nextTry) return;
            _nextTry = Time.unscaledTime + RetryPeriod;
            TryApply();
        }

        private void TryApply()
        {
            if (!ServiceLocator.TryResolve(out IPlayerRegistry registry) || !registry.IsActive) return;
            if (!registry.TryResolve(HairOwnerClientId, out PlayerInfo info) || !info.HasHairColor) return;

            Color color = HairPalette.ColorOf(info.HairColor);
            // The frost tint rewrites every material's base color each time it changes, so it owns the hair too.
            FrostTintView frost = GetComponentInChildren<FrostTintView>(true);
            if (frost != null)
            {
                frost.SetBaseColorOverride(HairMaterialName, color);
                frost.SetBaseColorOverride(GhostHairMaterialName, color);
            }
            else Paint(color);
            _applied = true;
        }

        private void Paint(Color color)
        {
            int baseColorId = Shader.PropertyToID("_BaseColor");
            var block = new MaterialPropertyBlock();
            foreach (Renderer renderer in GetComponentsInChildren<Renderer>(true))
            {
                Material[] materials = renderer.sharedMaterials;
                for (int i = 0; i < materials.Length; i++)
                {
                    if (materials[i] == null || (materials[i].name != HairMaterialName && materials[i].name != GhostHairMaterialName)) continue;
                    renderer.GetPropertyBlock(block, i);
                    block.SetColor(baseColorId, color);
                    renderer.SetPropertyBlock(block, i);
                }
            }
        }
    }
}
