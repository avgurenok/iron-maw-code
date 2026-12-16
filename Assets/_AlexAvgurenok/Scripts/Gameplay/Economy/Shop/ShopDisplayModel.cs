using UnityEngine;
using UnityEngine.Rendering;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Visual-only copy of an item prefab for a shop display: its enabled MeshRenderers (shared meshes and materials) at
    /// their prefab pose and the prefab root's scale, nothing else (no NetworkObject, scripts, colliders, lights). Sits on
    /// a spot with its bounds' bottom centre on the spot, optionally sunk (a hat on a head form). What the crew sees on
    /// the pedestal is the model they will get, optionally scaled up (a cigarette pack is lost on a stand at real size).
    /// </summary>
    public static class ShopDisplayModel
    {
        public static GameObject Build(HeldItemBase prefab, Transform spot, Vector3 euler, float sink, out Bounds spotBounds,
            out Renderer[] renderers, float scale = 1f)
        {
            spotBounds = default;
            renderers = System.Array.Empty<Renderer>();
            if (prefab == null || spot == null) return null;

            Transform source = prefab.transform;
            var root = new GameObject($"Display_{prefab.name}");
            root.transform.SetParent(spot, false);
            root.transform.localRotation = Quaternion.Euler(euler);
            root.transform.localScale = Vector3.one * (scale > 0f ? scale : 1f); // 0 = an entry saved before the field existed

            var model = new GameObject("Model").transform;
            model.SetParent(root.transform, false);
            model.localScale = source.localScale;

            var copies = new System.Collections.Generic.List<Renderer>();
            Matrix4x4 toRoot = source.worldToLocalMatrix;
            foreach (MeshRenderer renderer in prefab.GetComponentsInChildren<MeshRenderer>(true))
            {
                if (!renderer.enabled || !IsActiveUnder(renderer.transform, source)) continue;
                if (!renderer.TryGetComponent(out MeshFilter filter) || filter.sharedMesh == null) continue;

                Matrix4x4 local = toRoot * renderer.transform.localToWorldMatrix;
                var part = new GameObject(renderer.name);
                part.transform.SetParent(model, false);
                part.transform.SetLocalPositionAndRotation(local.GetPosition(), local.rotation);
                part.transform.localScale = local.lossyScale;
                part.AddComponent<MeshFilter>().sharedMesh = filter.sharedMesh;
                var copy = part.AddComponent<MeshRenderer>();
                copy.sharedMaterials = renderer.sharedMaterials;
                copy.shadowCastingMode = ShadowCastingMode.On;
                copy.receiveShadows = true;
                copy.lightProbeUsage = LightProbeUsage.Off;
                copy.reflectionProbeUsage = ReflectionProbeUsage.Off;
                copies.Add(copy);
            }
            renderers = copies.ToArray();
            if (renderers.Length == 0)
            {
                Debug.LogError($"[{nameof(ShopDisplayModel)}] {prefab.name} has no enabled MeshRenderer to show.", prefab);
                return root;
            }

            // Bottom centre on the spot, measured in spot space after the display rotation.
            Bounds b = BoundsIn(spot, renderers);
            Vector3 shift = new(-b.center.x, -(b.min.y + b.size.y * sink), -b.center.z);
            root.transform.localPosition = shift;
            spotBounds = new Bounds(b.center + shift, b.size);
            return root;
        }

        // activeInHierarchy is false for every object of a prefab asset, so walk activeSelf up to the root.
        private static bool IsActiveUnder(Transform t, Transform root)
        {
            for (; t != null; t = t.parent)
            {
                if (!t.gameObject.activeSelf) return false;
                if (t == root) return true;
            }
            return true;
        }

        private static Bounds BoundsIn(Transform space, Renderer[] renderers)
        {
            Matrix4x4 toSpace = space.worldToLocalMatrix;
            var bounds = new Bounds();
            bool any = false;
            foreach (Renderer r in renderers)
            {
                Mesh mesh = r.GetComponent<MeshFilter>().sharedMesh;
                Bounds lb = mesh.bounds;
                Matrix4x4 m = toSpace * r.transform.localToWorldMatrix;
                for (int i = 0; i < 8; i++)
                {
                    var corner = new Vector3(i & 1, (i >> 1) & 1, (i >> 2) & 1);
                    Vector3 p = m.MultiplyPoint3x4(lb.min + Vector3.Scale(lb.size, corner));
                    if (!any) { bounds = new Bounds(p, Vector3.zero); any = true; }
                    else bounds.Encapsulate(p);
                }
            }
            return bounds;
        }
    }
}
