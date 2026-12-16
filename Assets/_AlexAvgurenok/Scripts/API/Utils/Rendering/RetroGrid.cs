using UnityEngine;

namespace Avgurenok.API
{
    /// <summary>
    /// The fixed retro frame: the player camera always renders 270 px tall (width follows the aspect),
    /// and every HUD canvas uses the same reference so one canvas unit is one frame pixel.
    /// Not a player setting: Native would multiply fog/post cost and break the look.
    /// </summary>
    public static class RetroGrid
    {
        public const int Height = 270;
        public const int Width = 480; // 16:9 reference; the real width follows the screen aspect

        public static readonly Vector2 ReferenceResolution = new(Width, Height);
    }
}
