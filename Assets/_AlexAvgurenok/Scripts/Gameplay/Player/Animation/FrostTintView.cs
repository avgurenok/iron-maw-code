using System.Collections.Generic;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Frost on the body, purely local cosmetics. The owner (PlayerFrostTint on a living player, PlayerCorpse on a
    /// corpse) sets Target 0..1 from the networked cold STAGE; this component eases toward it on every machine and
    /// tints the model renderers via MaterialPropertyBlock.
    ///
    /// Stages rather than warmth: warmth changes every frame and isn't replicated to other clients, while the stage
    /// is one byte that changes a dozen times at most. Smoothing happens here, locally, with no extra traffic.
    ///
    /// The color is derived from the material's own _BaseColor/_Color, so material swaps (ForgottenAppearance)
    /// don't break it: call Reapply(). Shared materials are untouched, and other block properties (e.g. the corpse's
    /// closed-eye UVs) survive because the block is read before writing.
    /// </summary>
    public class FrostTintView : MonoBehaviour
    {
        [Tooltip("Model root: every renderer under it is tinted. Empty means this object.")]
        [SerializeField] private Transform _modelRoot;

        [Tooltip("Frost color. Above 1 brightens the body.")]
        [SerializeField] private Color _frostColor = new(0.85f, 1f, 1.3f, 1f);

        [Tooltip("Strength at Target = 1 (how far BaseColor shifts toward the frost color). Peak means death from heat loss.")]
        [SerializeField, Range(0f, 1f)] private float _peakStrength = 0.95f;

        [Tooltip("How fast the visible tint follows the target (fraction of the range per second). Smooths out stepwise changes.")]
        [SerializeField, Min(0.01f)] private float _followSpeed = 0.15f;

        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int ColorId = Shader.PropertyToID("_Color");

        private readonly List<Renderer> _renderers = new();
        private MaterialPropertyBlock _block;
        private float _shown;
        private float _applied = -1f;
        private readonly Dictionary<string, Color> _baseOverrides = new();

        /// <summary>Tint target 0..1, set by the owner from the networked stage.</summary>
        public float Target { get; set; }

        /// <summary>Jump to the target without easing (statue spawn, late join).</summary>
        public void Snap()
        {
            _shown = Target;
            Apply(_shown);
        }

        /// <summary>
        /// Replaces the base color the frost starts from, for the renderers using the named material (the hair color
        /// the contributor picked). Without this the frost block would paint the material's own color over it.
        /// </summary>
        public void SetBaseColorOverride(string materialName, Color color)
        {
            _baseOverrides[materialName] = color;
            Apply(_shown);
        }

        /// <summary>Re-tint after the model's materials change.</summary>
        public void Reapply() => Apply(_shown);

        private void Awake()
        {
            _block = new MaterialPropertyBlock();
            CollectRenderers();
        }

        private void LateUpdate()
        {
            if (Mathf.Approximately(_shown, Target) && Mathf.Approximately(_applied, _shown)) return;
            _shown = Mathf.MoveTowards(_shown, Target, _followSpeed * Time.deltaTime);
            if (Mathf.Abs(_shown - _applied) >= 0.004f || Mathf.Approximately(_shown, Target)) Apply(_shown);
        }

        private void CollectRenderers()
        {
            _renderers.Clear();
            Transform root = _modelRoot != null ? _modelRoot : transform;
            foreach (Renderer r in root.GetComponentsInChildren<Renderer>(true))
                if (r is not ParticleSystemRenderer) _renderers.Add(r);
        }

        private void Apply(float amount)
        {
            _applied = amount;
            float strength = amount * _peakStrength;
            _block ??= new MaterialPropertyBlock();

            foreach (Renderer r in _renderers)
            {
                if (r == null) continue;
                Material[] mats = r.sharedMaterials;
                for (int i = 0; i < mats.Length; i++)
                {
                    Material m = mats[i];
                    if (m == null) continue;
                    r.GetPropertyBlock(_block, i);
                    if (m.HasProperty(BaseColorId))
                    {
                        Color start = _baseOverrides.TryGetValue(m.name, out Color own) ? own : m.GetColor(BaseColorId);
                        _block.SetColor(BaseColorId, Color.Lerp(start, _frostColor, strength));
                    }
                    if (m.HasProperty(ColorId)) _block.SetColor(ColorId, Color.Lerp(m.GetColor(ColorId), _frostColor, strength));
                    r.SetPropertyBlock(_block, i);
                }
            }
        }
    }
}
