using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Local-only ghost of a mount where it would stand: a copy of the source prefab's meshes in one translucent
    /// material, tinted green when the spot is valid and red when it isn't. No colliders, no shadows, never networked:
    /// only the placing player needs it. Created and owned by the item that places (HarpoonLauncherItem).
    /// </summary>
    public class PlacementHologram : MonoBehaviour
    {
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");

        private readonly List<Renderer> _renderers = new();
        private MaterialPropertyBlock _block;
        private Color _valid;
        private Color _invalid;
        private float _pulseHz;
        private bool _visible = true;
        private bool _isValid;

        /// <summary>Copies every MeshRenderer under <paramref name="source"/> (a prefab root) in its rest pose.</summary>
        public static PlacementHologram Create(Transform source, Material material, Color valid, Color invalid, float pulseHz)
        {
            var root = new GameObject($"{source.name}_Hologram");
            var hologram = root.AddComponent<PlacementHologram>();
            hologram._valid = valid;
            hologram._invalid = invalid;
            hologram._pulseHz = pulseHz;
            hologram._block = new MaterialPropertyBlock();

            Matrix4x4 toRoot = source.worldToLocalMatrix;
            foreach (MeshRenderer sourceRenderer in source.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (!sourceRenderer.TryGetComponent(out MeshFilter filter) || filter.sharedMesh == null) continue;

                var part = new GameObject(sourceRenderer.name);
                part.transform.SetParent(root.transform, false);
                Matrix4x4 local = toRoot * sourceRenderer.transform.localToWorldMatrix;
                part.transform.SetLocalPositionAndRotation(local.GetPosition(), local.rotation);
                part.transform.localScale = local.lossyScale;

                part.AddComponent<MeshFilter>().sharedMesh = filter.sharedMesh;
                var renderer = part.AddComponent<MeshRenderer>();
                var materials = new Material[filter.sharedMesh.subMeshCount];
                for (int i = 0; i < materials.Length; i++) materials[i] = material;
                renderer.sharedMaterials = materials;
                renderer.shadowCastingMode = ShadowCastingMode.Off;
                renderer.receiveShadows = false;
                renderer.lightProbeUsage = LightProbeUsage.Off;
                renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
                hologram._renderers.Add(renderer);
            }

            hologram.SetVisible(false);
            return hologram;
        }

        public void Show(Vector3 position, Quaternion rotation, bool isValid)
        {
            transform.SetPositionAndRotation(position, rotation);
            _isValid = isValid;
            SetVisible(true);
        }

        public void Hide() => SetVisible(false);

        private void LateUpdate()
        {
            if (!_visible) return;

            // A slow breath in alpha reads as "not real yet" without a shader of its own.
            Color color = _isValid ? _valid : _invalid;
            float breath = 0.75f + 0.25f * Mathf.Sin(Time.unscaledTime * _pulseHz * Mathf.PI * 2f);
            color.a *= breath;
            _block.SetColor(BaseColorId, color);
            foreach (Renderer r in _renderers) r.SetPropertyBlock(_block);
        }

        private void SetVisible(bool visible)
        {
            if (_visible == visible) return;
            _visible = visible;
            foreach (Renderer r in _renderers) r.enabled = visible;
        }
    }
}
