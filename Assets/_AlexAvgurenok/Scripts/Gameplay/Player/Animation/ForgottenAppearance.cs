using System;
using Avgurenok.API;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>Body damage state. Serialized as a number (NetworkVariable, scenes): only append new values.</summary>
    public enum ForgottenDamageState : byte { Clean, Bloodied, Torn, NoArm, Dead }

    /// <summary>
    /// Look of the Forgotten model: damage state (which cloak/arms/bandage meshes are visible) and outfit (textures).
    /// The FBX contains every mesh variant at once; without this component the character wears three cloaks.
    ///
    /// Materials: the model uses exactly one shared material per slot (M_Forgotten_Body, _Boots, _Face). In play mode
    /// this component swaps them, once, for its OWN instances, then only sets their base texture: damage state and
    /// outfit are texture changes, never material swaps, and no per-outfit material assets exist. Everyone that reads
    /// sharedMaterials (FirstPersonBody mirror, ghost swap, frost tint) keeps working on the instances.
    ///
    /// Local only. Who drives it: PlayerBodyDamageView (state) + PlayerOutfitSync (outfit) on the player,
    /// PlayerCorpse on the corpse, or any menu code directly (SetOutfit). Edit mode lays out meshes only.
    /// Dead without its own look falls back to NoArm, which is how the corpse is dressed.
    /// </summary>
    [ExecuteAlways]
    public class ForgottenAppearance : MonoBehaviour
    {
        [Serializable]
        public class StateLook
        {
            public ForgottenDamageState State;
            [Tooltip("Which Variant Renderers are enabled in this state.")]
            public Renderer[] Visible;
        }

        [SerializeField] private ForgottenDamageState _state = ForgottenDamageState.Clean;
        [SerializeField] private PlayerOutfit _outfit;

        [Tooltip("Outfit pieces by slot (Settings/Player/Outfits/OutfitCatalog). Without it the base textures stay.")]
        [SerializeField] private OutfitCatalogSO _catalog;

        [Header("Shared slot materials (the only ones the model uses)")]
        [SerializeField] private Material _bodyMaterial;
        [SerializeField] private Material _bootsMaterial;
        [SerializeField] private Material _faceMaterial;

        [Header("Coat through fog (outfit perk CoatPiercesFog, SignalYellow)")]
        [Tooltip("M_Forgotten_CoatPierce (PSX Lit Fog Pierce copy of the body material, built by Setup Outfits). Empty = never (menu doll).")]
        [SerializeField] private Material _coatPierceMaterial;
        [Tooltip("Coat meshes (Coat_clean / Coat_torn / Coat_NoArmL) that switch to the pierce material while the perk is worn.")]
        [SerializeField] private Renderer[] _coatRenderers;

        [Tooltip("Meshes that change between states (cloaks, arms, bandage). Those not in the current state's Visible list are disabled.")]
        [SerializeField] private Renderer[] _variantRenderers;

        [SerializeField] private StateLook[] _looks;

        private Material _body, _boots, _face, _coatPierce;
        private bool _instanced;

        public ForgottenDamageState State => _state;
        public PlayerOutfit Outfit => _outfit;
        public OutfitCatalogSO Catalog => _catalog;

        /// <summary>Debug: textures on this character's body/boots instances (status profile).</summary>
        public string BodyTextureName => $"{(_body != null ? _body.mainTexture?.name : "-")}/{(_boots != null ? _boots.mainTexture?.name : "-")}";

        public void SetState(ForgottenDamageState state)
        {
            _state = state;
            Apply();
        }

        public void SetOutfit(PlayerOutfit outfit)
        {
            _outfit = outfit;
            Apply();
        }

        private void OnEnable() => Apply();
        private void OnValidate() => Apply();

        private void OnDestroy()
        {
            DestroyInstance(ref _body);
            DestroyInstance(ref _boots);
            DestroyInstance(ref _face);
            SetPierceInkUser(false);
            DestroyInstance(ref _coatPierce);
        }

        private void Apply()
        {
            StateLook look = FindLook(_state) ?? (_state == ForgottenDamageState.Dead ? FindLook(ForgottenDamageState.NoArm) : null);
            if (look != null && _variantRenderers != null)
                foreach (Renderer r in _variantRenderers)
                    if (r != null) r.enabled = look.Visible != null && Array.IndexOf(look.Visible, r) >= 0;

            // Edit mode would write instances into the prefab/scene: textures change in play mode only, and never on
            // a prefab asset (OnValidate runs on those during play mode too).
            if (!Application.isPlaying || !gameObject.scene.IsValid()) return;
            EnsureInstances();
            if (_catalog == null) return;
            OutfitPieceSO uniform = _catalog.Get(OutfitSlot.Uniform, _outfit.Uniform);
            Texture2D bodyTexture = uniform != null ? uniform.TextureFor(_state) : null;
            Paint(_body, bodyTexture);
            Paint(_boots, _catalog.Get(OutfitSlot.Boots, _outfit.Boots)?.Texture);
            Paint(_face, _catalog.Get(OutfitSlot.Face, _outfit.Face)?.Texture);
            ApplyCoatPierce(uniform != null && uniform.Perks != null && uniform.Perks.CoatPiercesFog, bodyTexture);
        }

        /// <summary>
        /// SignalYellow: each coat mesh draws twice, [body instance, pierce instance]. The body pass puts the coat in the
        /// depth texture (fog distance, Ink Edges); the pierce pass redraws it after the fog (FogPierceRendererFeature), so the
        /// coat shows through while the rest of the body fogs. The pierce material marks its pixels (alpha 0.875) and
        /// InkEdgesRendererFeature re-inks them after the pierce draw (PierceInkUsers). Only renderers whose first slot is
        /// OUR body instance are touched, so a foreign swap (ghost body, PlayerBodyDamageView) is left alone; its restore
        /// calls SetState, which lands here again. The own FP clone mirrors sharedMaterials, so it follows.
        /// </summary>
        private void ApplyCoatPierce(bool pierce, Texture2D bodyTexture)
        {
            if (_coatRenderers == null || _coatRenderers.Length == 0 || _body == null) return;
            pierce &= _coatPierceMaterial != null;
            SetPierceInkUser(pierce);
            if (pierce)
            {
                _coatPierce ??= Clone(_coatPierceMaterial);
                Paint(_coatPierce, bodyTexture);
                // Emission = coat texture x _EmissionColor (tuned on the asset): a faint hi-vis glow at night.
                if (bodyTexture != null && _coatPierce.HasProperty(EmissionMapId) && _coatPierce.GetTexture(EmissionMapId) != bodyTexture)
                    _coatPierce.SetTexture(EmissionMapId, bodyTexture);
            }
            int count = pierce ? 2 : 1;
            foreach (Renderer r in _coatRenderers)
            {
                if (r == null) continue;
                Material[] current = r.sharedMaterials;
                if (current.Length == 0 || current[0] != _body) continue; // not ours right now (ghost swap)
                if (current.Length == count && (!pierce || current[1] == _coatPierce)) continue;
                r.sharedMaterials = pierce ? new[] { _body, _coatPierce } : new[] { _body };
            }
        }

        private bool _pierceInkCounted;

        private void SetPierceInkUser(bool on)
        {
            if (on == _pierceInkCounted) return;
            _pierceInkCounted = on;
            InkEdgesRendererFeature.PierceInkUsers = Mathf.Max(0, InkEdgesRendererFeature.PierceInkUsers + (on ? 1 : -1));
        }

        private void OnDisable() => SetPierceInkUser(false);

        [Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup] private static readonly int EmissionMapId = Shader.PropertyToID("_EmissionMap");

        private static void Paint(Material material, Texture2D texture)
        {
            if (material != null && texture != null && material.mainTexture != texture) material.mainTexture = texture;
        }

        // Every slot holding a shared slot material gets this character's instance (named like the asset, since
        // look scripts match materials by name). Runs once: later swaps (ghost) restore the instances themselves.
        private void EnsureInstances()
        {
            if (_instanced) return;
            _instanced = true;
            if (_bodyMaterial == null || _bootsMaterial == null || _faceMaterial == null)
            {
                Debug.LogError($"[{nameof(ForgottenAppearance)}] Slot materials are missing on {name}: run IRON MAW/Player/Setup Outfits.", this);
                return;
            }

            foreach (Renderer r in GetComponentsInChildren<Renderer>(true))
            {
                if (r is ParticleSystemRenderer) continue;
                Material[] materials = r.sharedMaterials;
                bool changed = false;
                for (int i = 0; i < materials.Length; i++)
                {
                    Material instance = InstanceFor(materials[i]);
                    if (instance == null) continue;
                    materials[i] = instance;
                    changed = true;
                }
                if (changed) r.sharedMaterials = materials;
            }
        }

        private Material InstanceFor(Material shared)
        {
            if (shared == null) return null;
            if (shared == _bodyMaterial) return _body ??= Clone(_bodyMaterial);
            if (shared == _bootsMaterial) return _boots ??= Clone(_bootsMaterial);
            if (shared == _faceMaterial) return _face ??= Clone(_faceMaterial);
            return null;
        }

        private static Material Clone(Material shared) => new(shared) { name = shared.name };

        private static void DestroyInstance(ref Material instance)
        {
            if (instance == null) return;
            Destroy(instance);
            instance = null;
        }

        private StateLook FindLook(ForgottenDamageState state)
        {
            if (_looks == null) return null;
            foreach (StateLook look in _looks)
                if (look != null && look.State == state) return look;
            return null;
        }

#if UNITY_EDITOR
        public void EditorSetMaterials(OutfitCatalogSO catalog, Material body, Material boots, Material face)
        {
            _catalog = catalog;
            _bodyMaterial = body;
            _bootsMaterial = boots;
            _faceMaterial = face;
        }

        public void EditorSetCoatPierce(Material coatPierce, Renderer[] coatRenderers)
        {
            _coatPierceMaterial = coatPierce;
            _coatRenderers = coatRenderers;
        }
#endif
    }
}
