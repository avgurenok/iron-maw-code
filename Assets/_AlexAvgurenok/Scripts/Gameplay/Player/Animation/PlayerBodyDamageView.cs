using Avgurenok.API;
using System.Collections.Generic;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Dresses the living player's body from PlayerHealth.BodyState on EVERY client, driven by the same server
    /// NetworkVariable, so damage matches everywhere and reaches late joiners with the spawn. Clean/Bloodied/Torn/NoArm
    /// go through ForgottenAppearance; Dead hides the body entirely since PlayerCorpse takes its place.
    /// A ghost (PlayerGhost) is the exception: whole again, in white unlit with its own hair color, and only on machines
    /// whose local player is a ghost too. The living never see it. Its renderers move to the GhostBody layer, which
    /// GhostBodyRendererFeature draws after post-processing, so the ghost's black-and-white grade keeps the hair color;
    /// a remote ghost casts no shadow.
    /// </summary>
    public class PlayerBodyDamageView : MonoBehaviour
    {
        private const string HairMaterialName = "M_Forgotten_Hair";
        private const string GhostBodyLayerName = "GhostBody";

        [SerializeField, RequiredValue] private PlayerHealth _health;
        [SerializeField, RequiredValue] private ForgottenAppearance _appearance;

        [Tooltip("Visible model root: on death every renderer under it is disabled (shadows included).")]
        [SerializeField, RequiredValue] private Transform _modelRoot;

        [Header("Ghost (written by IRON MAW/Player/Setup Ghost)")]
        [SerializeField] private PlayerGhost _ghost;
        [Tooltip("Every non-hair material slot of a ghost (body, cloak, face).")]
        [SerializeField] private Material _ghostBodyMaterial;
        [Tooltip("The hair slot of a ghost; PlayerHairColor still tints it with the contributor's color.")]
        [SerializeField] private Material _ghostHairMaterial;

        private Renderer[] _renderers;
        private bool[] _authoredEnabled;
        private bool _hidden;

        private readonly Dictionary<Renderer, Material[]> _livingMaterials = new();
        private readonly Dictionary<Renderer, (int layer, UnityEngine.Rendering.ShadowCastingMode shadows)> _livingDraw = new();
        private bool _ghostLook;
        private FrostTintView _frost;

        private void OnEnable()
        {
            _health.OnBodyStateChanged += HandleBodyStateChanged;
            if (_ghost != null) _ghost.OnGhostChanged += HandleGhostChanged;
            PlayerGhost.LocalGhostChanged += HandleLocalGhostChanged;
            PlayerGhost.LocalSpectateChanged += HandleLocalSpectateChanged;
            Refresh();
        }

        private void OnDisable()
        {
            _health.OnBodyStateChanged -= HandleBodyStateChanged;
            if (_ghost != null) _ghost.OnGhostChanged -= HandleGhostChanged;
            PlayerGhost.LocalGhostChanged -= HandleLocalGhostChanged;
            PlayerGhost.LocalSpectateChanged -= HandleLocalSpectateChanged;
        }

        // OnEnable may run before spawn (state payload not applied yet), so catch up here.
        private void Start() => Refresh();

        private void HandleBodyStateChanged(ForgottenDamageState _, ForgottenDamageState __) => Refresh();
        private void HandleGhostChanged(PlayerGhost _, bool __) => Refresh();
        private void HandleLocalGhostChanged(bool _) => Refresh();
        private void HandleLocalSpectateChanged(PlayerComponentsContainer _) => Refresh();

        private void Refresh()
        {
            ForgottenDamageState state = _health.IsSpawned ? _health.BodyState : ForgottenDamageState.Clean;
            bool dead = state == ForgottenDamageState.Dead;
            // Never the owner's own body: in first person it would hang around the eye (the respirator is not ShadowsOnly).
            // A spectating ghost sees through living eyes, which see no ghosts.
            bool showGhost = dead && _ghost != null && _ghost.IsSpawned && !_ghost.IsOwner && _ghost.IsGhost
                             && PlayerGhost.LocalIsGhost && !PlayerGhost.LocalIsSpectating;

            if (showGhost)
            {
                SetHidden(false);
                if (_ghostLook) return; // already dressed: a layout pass now would put the living body material back
                _appearance.SetState(ForgottenDamageState.Clean);
                SetGhostLook(true);
                return;
            }

            SetGhostLook(false);
            if (!dead) _appearance.SetState(state);
            SetHidden(dead);
        }

        private void SetHidden(bool hidden)
        {
            if (_hidden == hidden) return;

            CollectRenderers();
            for (int i = 0; i < _renderers.Length; i++)
            {
                if (_renderers[i] == null) continue;
                if (hidden) _authoredEnabled[i] = _renderers[i].enabled;
                _renderers[i].enabled = !hidden && _authoredEnabled[i];
            }

            _hidden = hidden;
            // Back to life: ForgottenAppearance lays out the mesh variants again.
            if (!hidden) _appearance.SetState(_health.BodyState);
        }

        private void CollectRenderers()
        {
            if (_renderers != null) return;
            _renderers = _modelRoot.GetComponentsInChildren<Renderer>(includeInactive: true);
            _authoredEnabled = new bool[_renderers.Length];
            for (int i = 0; i < _renderers.Length; i++) _authoredEnabled[i] = _renderers[i] != null && _renderers[i].enabled;
        }

        /// <summary>Swaps every slot to the ghost materials (hair keeps its own slot) and back, then re-tints.</summary>
        private void SetGhostLook(bool ghost)
        {
            if (_ghostLook == ghost) return;
            if (ghost && (_ghostBodyMaterial == null || _ghostHairMaterial == null))
            {
                Debug.LogError($"[{nameof(PlayerBodyDamageView)}] Ghost materials are missing on {name}: run IRON MAW/Player/Setup Ghost.", this);
                return;
            }
            _ghostLook = ghost;
            CollectRenderers();
            int ghostLayer = LayerMask.NameToLayer(GhostBodyLayerName);
            if (ghost && ghostLayer < 0)
                Debug.LogError($"[{nameof(PlayerBodyDamageView)}] Layer '{GhostBodyLayerName}' is missing: run IRON MAW/Player/Setup Ghost. Ghost hair will be graded gray.", this);

            foreach (Renderer r in _renderers)
            {
                if (r == null || r is ParticleSystemRenderer) continue;
                if (ghost)
                {
                    Material[] living = r.sharedMaterials;
                    _livingMaterials[r] = living;
                    // Extra slots past the submeshes redraw the last one (the SignalYellow coat's pierce pass): the
                    // ghost draws each submesh once.
                    int slots = r is SkinnedMeshRenderer skinned && skinned.sharedMesh != null
                        ? Mathf.Min(living.Length, Mathf.Max(1, skinned.sharedMesh.subMeshCount)) : living.Length;
                    var swapped = new Material[slots];
                    for (int i = 0; i < slots; i++)
                        swapped[i] = living[i] != null && living[i].name == HairMaterialName ? _ghostHairMaterial : _ghostBodyMaterial;
                    r.sharedMaterials = swapped;
                    _livingDraw[r] = (r.gameObject.layer, r.shadowCastingMode);
                    if (ghostLayer >= 0) r.gameObject.layer = ghostLayer;
                    // The owner's own body stays ShadowsOnly (PlayerBodyAnimator); a remote ghost drops its shadow.
                    if (r.shadowCastingMode == UnityEngine.Rendering.ShadowCastingMode.On)
                        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                }
                else
                {
                    if (_livingMaterials.TryGetValue(r, out Material[] living)) r.sharedMaterials = living;
                    if (_livingDraw.TryGetValue(r, out var draw))
                    {
                        r.gameObject.layer = draw.layer;
                        r.shadowCastingMode = draw.shadows;
                    }
                }
            }
            if (!ghost)
            {
                _livingMaterials.Clear();
                _livingDraw.Clear();
                // The body-material swap of the current damage state is ForgottenAppearance's again.
                _appearance.SetState(_health.IsSpawned ? _health.BodyState : ForgottenDamageState.Clean);
            }

            if (_frost == null) _frost = GetComponentInParent<PlayerComponentsContainer>(true)?.GetComponentInChildren<FrostTintView>(true);
            if (_frost != null) _frost.Reapply();
        }
    }
}
