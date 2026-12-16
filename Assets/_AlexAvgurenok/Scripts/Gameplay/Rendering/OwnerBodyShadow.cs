using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Keeps the owner's old networked body (drawn as a shadow only) from shadowing its own first-person clone.
    /// The old body's renderers carry <see cref="Bit"/> in renderingLayerMask (an extra bit: the CarriedGear bit and the
    /// light matching stay as they are); PSX Lit's ShadowCaster pushes their shadow-map depth away from the light along
    /// the light ray, so the ground shadow is unchanged but the clone, standing in the same volume, is in front of it.
    /// The push grows with the height above the owner's feet (small at the feet: the contact shadow survives).
    /// Globals default to 0 = no push; <see cref="Clear"/> restores that.
    /// </summary>
    public static class OwnerBodyShadow
    {
        /// <summary>Rendering layer bit 7 ("Light Layer 7", unused elsewhere). Mirrors PSX_OWNER_BODY_LAYER_BIT in PSXLitShadowPass.hlsl.</summary>
        public const uint Bit = 1u << 7;

        private static readonly int ShadowId = Shader.PropertyToID("_PSXOwnerShadow");
        private static readonly int RampId = Shader.PropertyToID("_PSXOwnerShadowRamp");

        public static void Tag(Renderer[] renderers)
        {
            foreach (Renderer r in renderers)
                if (r != null) r.renderingLayerMask |= Bit;
        }

        /// <summary>Per frame while the clone is visible: feet height, push at the feet / on the body (m), ramp heights above the feet (m).</summary>
        public static void Set(float feetY, float pushFeet, float pushBody, float rampStart, float rampEnd)
        {
            Shader.SetGlobalVector(ShadowId, new Vector4(feetY, pushFeet, pushBody, 0f));
            Shader.SetGlobalVector(RampId, new Vector4(rampStart, Mathf.Max(rampEnd, rampStart + 0.001f), 0f, 0f));
        }

        public static void Clear()
        {
            Shader.SetGlobalVector(ShadowId, Vector4.zero);
            Shader.SetGlobalVector(RampId, Vector4.zero);
        }
    }
}
