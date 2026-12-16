using Avgurenok.API;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace Avgurenok.UI
{
    /// <summary>
    /// Lets the retro UI shader rasterize this graphic on its coarse cell grid instead of native pixels, so a tilted
    /// sheet gets chunky stair-step edges. Each quad grows by a margin (uv0 extrapolated to match) and carries its own
    /// 0..1 coordinates in uv1; the shader (_RetroCellClip) drops every cell whose center lies outside 0..1.
    /// Needs a material with _RetroCellClip = 1 (UI_RetroPaper) and TexCoord1 on the canvas (enabled here).
    /// </summary>
    [RequireComponent(typeof(Graphic))]
    public class RetroCellQuad : BaseMeshEffect
    {
        // Margin in RetroGrid pixels: must exceed half a clip cell (2 RetroGrid px) at any tilt.
        private const float MarginGridPixels = 3f;

        private readonly List<UIVertex> _verts = new();

        protected override void OnEnable()
        {
            base.OnEnable();
            Canvas canvas = graphic.canvas;
            if (canvas == null) return;
            Canvas root = canvas.rootCanvas;
            root.additionalShaderChannels |= AdditionalCanvasShaderChannels.TexCoord1;
        }

        public override void ModifyMesh(VertexHelper vh)
        {
            if (!IsActive()) return;
            int count = vh.currentVertCount;
            // Simple Image/RawImage: 4 vertices per quad (BL, TL, TR, BR), kept in place so the quad layout survives.
            if (count == 0 || count % 4 != 0) return;
            float margin = 0f;
            if (RetroUIGlobals.IsActive)
            {
                float pixelsPerUnit = Mathf.Max(Mathf.Abs(transform.lossyScale.x), 1e-4f);
                margin = MarginGridPixels * (Screen.height / (float)RetroGrid.Height) / pixelsPerUnit;
            }

            for (int q = 0; q < count; q += 4)
            {
                _verts.Clear();
                for (int i = 0; i < 4; i++)
                {
                    UIVertex v = default;
                    vh.PopulateUIVertex(ref v, q + i);
                    _verts.Add(v);
                }

                Vector2 min = _verts[0].position, max = min;
                Vector2 uvMin = _verts[0].uv0, uvMax = uvMin;
                foreach (UIVertex v in _verts)
                {
                    if (v.position.x < min.x) { min.x = v.position.x; uvMin.x = v.uv0.x; }
                    if (v.position.y < min.y) { min.y = v.position.y; uvMin.y = v.uv0.y; }
                    if (v.position.x > max.x) { max.x = v.position.x; uvMax.x = v.uv0.x; }
                    if (v.position.y > max.y) { max.y = v.position.y; uvMax.y = v.uv0.y; }
                }
                Vector2 size = max - min;
                if (size.x <= 0f || size.y <= 0f) continue;
                Vector2 uvPerUnit = new((uvMax.x - uvMin.x) / size.x, (uvMax.y - uvMin.y) / size.y);

                for (int i = 0; i < 4; i++)
                {
                    UIVertex v = _verts[i];
                    Vector2 grow = new(v.position.x <= min.x ? -margin : margin, v.position.y <= min.y ? -margin : margin);
                    Vector2 p = (Vector2)v.position + grow;
                    v.position = new Vector3(p.x, p.y, v.position.z);
                    v.uv0 = new Vector4(v.uv0.x + grow.x * uvPerUnit.x, v.uv0.y + grow.y * uvPerUnit.y, v.uv0.z, v.uv0.w);
                    v.uv1 = new Vector4((p.x - min.x) / size.x, (p.y - min.y) / size.y, 0f, 0f);
                    vh.SetUIVertex(v, q + i);
                }
            }
        }
    }
}
