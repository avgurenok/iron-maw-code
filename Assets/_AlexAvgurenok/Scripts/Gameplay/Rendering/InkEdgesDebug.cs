using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Live overrides for InkEdgesRendererFeature, driven by the render.ink cheats (A/B screenshots, tuning).
    /// Null = the value from Web_Renderer. Never written by gameplay code.
    /// Reset by an explicit SubsystemRegistration hook, not AutoStaticsCleanup: a debug mode once survived
    /// the Play session and painted the world blue for the user (2026-11-25). The renderer feature also runs
    /// outside Play Mode, so the hook resets on every Play enter and the feature ignores overrides in edit mode.
    /// </summary>
    public static class InkEdgesDebug
    {
        [NoAutoStaticsCleanup] public static bool Disabled;
        [NoAutoStaticsCleanup] public static float? Opacity;
        [NoAutoStaticsCleanup] public static float? ConvexStart;
        [NoAutoStaticsCleanup] public static float? CreaseWeight;
        [NoAutoStaticsCleanup] public static float? ConcaveWeight;
        [NoAutoStaticsCleanup] public static float? Silhouette;
        [NoAutoStaticsCleanup] public static float? FadeEnd;
        [NoAutoStaticsCleanup] public static float? BreakupAmount;
        [NoAutoStaticsCleanup] public static float? BreakupCell;
        [NoAutoStaticsCleanup] public static float? Outer;
        [NoAutoStaticsCleanup] public static float? GlowGain;
        [NoAutoStaticsCleanup] public static float? GlowMax;
        [NoAutoStaticsCleanup] public static float? AngleStart;
        [NoAutoStaticsCleanup] public static float? FoliageContour;
        [NoAutoStaticsCleanup] public static float? FoliageRing;
        /// <summary>0 = off, 1 = lines in red, 2 = lines in black (ignores ink color/opacity), 3 = depth stripes, 4 = Laplacian threshold map.</summary>
        [NoAutoStaticsCleanup] public static float DebugMode;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        public static void Reset()
        {
            Disabled = false;
            DebugMode = 0f;
            Opacity = ConvexStart = CreaseWeight = ConcaveWeight = Silhouette = FadeEnd = BreakupAmount = BreakupCell = Outer = GlowGain = GlowMax = AngleStart = FoliageContour = FoliageRing = null;
        }

        /// <summary>Sets one override by cheat name; false = unknown name.</summary>
        public static bool Set(string name, float value)
        {
            switch (name)
            {
                case "opacity": Opacity = value; return true;
                case "convex": ConvexStart = value; return true;
                case "crease": CreaseWeight = value; return true;
                case "concave": ConcaveWeight = value; return true;
                case "silhouette": Silhouette = value; return true;
                case "fade": FadeEnd = value; return true;
                case "breakup": BreakupAmount = value; return true;
                case "cell": BreakupCell = value; return true;
                case "outer": Outer = value; return true;
                case "glow": GlowGain = value; return true;
                case "glowmax": GlowMax = value; return true;
                case "angle": AngleStart = value; return true;
                case "foliage": FoliageContour = value; return true;
                case "foliagering": FoliageRing = value; return true;
                case "debug": DebugMode = value; return true;
                default: return false;
            }
        }

        public const string Names = "opacity|convex|crease|concave|silhouette|fade|breakup|cell|outer|glow|glowmax|angle|foliage|foliagering|debug";
    }
}
