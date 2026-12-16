using Avgurenok.API;
using System.IO;
using System.Text;
using UnityEngine;

namespace Avgurenok.Core
{
    internal readonly struct SettingsApplyContext
    {
        public readonly int ApplyIndex;
        public readonly string CallerMember;
        public readonly string CallerFile;
        public readonly int CallerLine;
        public readonly bool IsFirstInitialization;
        public readonly float RequestedAt;

        public SettingsApplyContext(int applyIndex, string callerMember, string callerFile,
            int callerLine, bool isFirstInitialization, float requestedAt)
        {
            ApplyIndex = applyIndex;
            CallerMember = callerMember;
            CallerFile = callerFile;
            CallerLine = callerLine;
            IsFirstInitialization = isFirstInitialization;
            RequestedAt = requestedAt;
        }

        public string CallerShort => $"{Path.GetFileNameWithoutExtension(CallerFile)}.{CallerMember}:{CallerLine}";
    }

    /// <summary>
    /// Builds one diagnostic block for Player.log: what was requested, what actually applied, by whom and when.
    /// </summary>
    internal static class SettingsApplyReport
    {
        private const string MismatchTag = " ⟵ MISMATCH";

        public static string Build(in SettingsData requested, in SettingsApplyContext context, out bool hasMismatch)
        {
            hasMismatch = false;
            var builder = new StringBuilder(1024);

            AppendHeader(builder, in context);
            AppendDisplay(builder, in requested, ref hasMismatch);
            AppendRender(builder, in requested, ref hasMismatch);
            AppendFrameRate(builder, in requested, ref hasMismatch);
            AppendMisc(builder, in requested);

            builder.AppendLine("└──────────────────────────────────────────────────────────────");
            return builder.ToString();
        }

        private static void AppendHeader(StringBuilder builder, in SettingsApplyContext context)
        {
            float elapsed = Time.realtimeSinceStartup - context.RequestedAt;

            builder.AppendLine(); // Log prefix (time, tag) stays on its own line, the block starts clean.
            builder.AppendLine("┌── SETTINGS APPLIED ──────────────────────────────────────────");
            builder.AppendLine($"│ apply #{context.ApplyIndex}{(context.IsFirstInitialization ? "  (boot)" : string.Empty)}");
            builder.AppendLine($"│ caller     : {context.CallerShort}");
            builder.AppendLine($"│ time       : t+{context.RequestedAt:F2}s  frame {Time.frameCount}  settled in {elapsed:F2}s");
            builder.AppendLine($"│ wall clock : {System.DateTime.Now:HH:mm:ss}");
        }

        private static void AppendDisplay(StringBuilder builder, in SettingsData requested, ref bool hasMismatch)
        {
#if UNITY_EDITOR
            // Play Mode: the Game view dictates window mode and size, so a mismatch is expected.
            bool modeMatch = true;
            bool sizeMatch = true;
#else
            // Web: the page sizes the canvas and may relayout after boot; nothing was requested, so nothing can mismatch.
            bool browser = DisplayResolutionValidator.BrowserOwnsWindow;
            bool modeMatch = browser || Screen.fullScreenMode == requested.ScreenMode;
            bool sizeMatch = browser
                          || (Screen.width == requested.ResolutionWidth && Screen.height == requested.ResolutionHeight);
#endif
            hasMismatch |= !modeMatch || !sizeMatch;

            Vector2Int native = DisplayResolutionValidator.GetNativeResolution();
            double refresh = Screen.currentResolution.refreshRateRatio.value;

            builder.AppendLine("│");
            builder.AppendLine("│ DISPLAY");
            builder.AppendLine($"│   mode       : {requested.ScreenMode} -> {Screen.fullScreenMode}{Tag(modeMatch)}");
            builder.AppendLine($"│   window     : {requested.ResolutionWidth}x{requested.ResolutionHeight} " +
                               $"-> {Screen.width}x{Screen.height}{Tag(sizeMatch)}");
            builder.AppendLine($"│   native     : {native.x}x{native.y} @ {refresh:F0}Hz");
            builder.AppendLine($"│   dpi        : {Screen.dpi:F0}   displays: {Display.displays.Length}");
        }

        private static void AppendRender(StringBuilder builder, in SettingsData requested, ref bool hasMismatch)
        {
            builder.AppendLine("│");
            builder.AppendLine("│ RENDER TARGET");

            if (!ServiceLocator.TryResolve(out IRenderResolutionReadService render))
            {
                hasMismatch = true;
                builder.AppendLine($"│   actual     : SERVICE NOT REGISTERED{MismatchTag}");
                return;
            }

            // Fixed retro target; the downscale-only guard legitimately goes native when the window isn't taller.
            bool guardExpectsNative = Screen.height <= RetroGrid.Height;
#if UNITY_EDITOR
            // Play Mode: the forced Game view size makes the expected state unreliable.
            bool stateMatch = true;
#else
            // No pixel camera yet (boot at frame ~3, the paper main menu): native is expected there.
            // Comparing against "always active" flagged nearly every web session as a warning.
            bool noPixelCamera = !render.WantsPixelated;
            bool stateMatch = render.IsActive == (render.WantsPixelated && !guardExpectsNative);
#endif
            hasMismatch |= !stateMatch;

            float scale = render.IsActive && render.CurrentRenderSize.y > 0
                ? (float)Screen.height / render.CurrentRenderSize.y
                : 1f;

            builder.AppendLine($"│   target     : {RetroGrid.Height}p (fixed)");
            builder.AppendLine($"│   active     : {render.IsActive}{Tag(stateMatch)}" +
                               $"{(guardExpectsNative ? "   (window too small — guard)" : string.Empty)}" +
#if UNITY_EDITOR
                               string.Empty);
#else
                               $"{(noPixelCamera ? "   (no pixel camera — native)" : string.Empty)}");
#endif
            builder.AppendLine($"│   renderSize : {render.CurrentRenderSize.x}x{render.CurrentRenderSize.y}");
            builder.AppendLine($"│   presentSize: {render.CurrentPresentSize.x}x{render.CurrentPresentSize.y}");
            builder.AppendLine($"│   upscale    : x{scale:F3}{(Mathf.Approximately(scale, Mathf.Round(scale)) ? "  (integer)" : "  (fractional)")}");
        }

        private static void AppendFrameRate(StringBuilder builder, in SettingsData requested, ref bool hasMismatch)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            // Web: the browser paces frames via requestAnimationFrame; SettingsManager never
            // touches vSyncCount there and always sets targetFrameRate -1.
            int expectedVSync = QualitySettings.vSyncCount;
            int expectedTarget = -1;
#else
            int expectedVSync = requested.VSync ? 1 : 0;
            int expectedTarget = requested.VSync ? -1 : (requested.TargetFrameRate > 0 ? requested.TargetFrameRate : -1);
#endif

            bool vSyncMatch = QualitySettings.vSyncCount == expectedVSync;
            bool targetMatch = Application.targetFrameRate == expectedTarget;
            hasMismatch |= !vSyncMatch || !targetMatch;

            builder.AppendLine("│");
            builder.AppendLine("│ FRAME RATE");
            builder.AppendLine($"│   vSync      : {requested.VSync}  -> vSyncCount {QualitySettings.vSyncCount}{Tag(vSyncMatch)}");
            builder.AppendLine($"│   targetFPS  : {Describe(requested.TargetFrameRate)} " +
                               $"-> {Application.targetFrameRate}{Tag(targetMatch)}");
        }

        private static void AppendMisc(StringBuilder builder, in SettingsData requested)
        {
            builder.AppendLine("│");
            builder.AppendLine("│ INPUT / AUDIO");
            builder.AppendLine($"│   sensitivity: {requested.MouseSensitivity:F2}");
            builder.AppendLine($"│   master     : {requested.MasterVolume:F2}   music: {requested.MusicVolume:F2}");
            builder.AppendLine("│");
            builder.AppendLine($"│ schema v{requested.SettingsVersion}   gpu: {SystemInfo.graphicsDeviceName}");
        }

        private static string Tag(bool matched) => matched ? string.Empty : MismatchTag;

        private static string Describe(int value) => value > 0 ? $"{value}" : "unlimited/native";
    }
}