using UnityEngine;

namespace Avgurenok.API
{
    /// <summary>
    /// Tint for grey-mask art layers (the Worker Profile photo's coat and respirator, the cursor sleeve):
    /// mask pixels at the main shade print the color exactly, darker greys shade it.
    /// </summary>
    public static class MaskTint
    {
        /// <summary>Scales the color by 255 / mainShade (clamped), for an Image drawing a mask authored at mainShade.</summary>
        public static Color Lift(Color32 color, byte mainShade)
        {
            float k = 255f / mainShade;
            return new Color(Mathf.Min(1f, color.r / 255f * k), Mathf.Min(1f, color.g / 255f * k),
                Mathf.Min(1f, color.b / 255f * k), 1f);
        }
    }
}
