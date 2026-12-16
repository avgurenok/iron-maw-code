using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;

namespace Avgurenok.Editor
{
    /// <summary>
    /// 🌐 Applies the Player Settings the web (WebGL) build needs for multiplayer. Idempotent,
    /// so running it again is safe. It writes to the ACTIVE Build Profile's Player Settings.
    /// It goes through the Editor API rather than editing ProjectSettings.asset by hand,
    /// because an open Editor overwrites that file when it saves.
    /// The Relay protocol (WSS on web, DTLS elsewhere) and UseWebSockets are chosen in code in
    /// NetworkManagerStarter, so no scene settings need changing.
    /// </summary>
    internal static class WebBuildSettingsApplier
    {
        [MenuItem("IRON MAW/Build/Apply Web Multiplayer Settings")]
        public static void Apply()
        {
            var report = new List<string>();

            // Keeps the loop running when the canvas loses focus. Without this, alt-tabbing drops the session.
            // (NetworkManager.RunInBackground also sets this at runtime, but the web template reads
            // it earlier, at startup.)
            if (!PlayerSettings.runInBackground)
            {
                PlayerSettings.runInBackground = true;
                report.Add("runInBackground → true");
            }

            // Full-window page: the canvas fills the window or iframe and the game never resizes it
            // (DisplayResolutionValidator.BrowserOwnsWindow). The Default template is a fixed 960x600 box.
            const string Template = "PROJECT:IronMaw";
            if (PlayerSettings.WebGL.template != Template)
            {
                PlayerSettings.WebGL.template = Template;
                report.Add($"WebGL template → {Template}");
            }

            // The whole network stack uses exceptions for control flow (OperationCanceledException
            // for timeouts, LobbyServiceException for "lobby gone", and so on). With "None", the first
            // throw aborts the web player. So "None" is the only level this tool corrects. Any level
            // above it is a deliberate per-profile choice (Release: ExplicitlyThrownExceptionsOnly
            // for size, DEBUG: FullWithStacktrace), and this tool leaves it alone. Remember that
            // below Full, a runtime NRE (not a `throw`) is not catchable on the web. That includes
            // the one LobbyUpdateService.FetchLobbyAsync catches when Services are torn down.
            if (PlayerSettings.WebGL.exceptionSupport == WebGLExceptionSupport.None)
            {
                PlayerSettings.WebGL.exceptionSupport = WebGLExceptionSupport.ExplicitlyThrownExceptionsOnly;
                report.Add("WebGL exceptionSupport None → ExplicitlyThrownExceptionsOnly");
            }

            // Standalone has ODIN_* and UNITASK_DOTWEEN_SUPPORT and WebGL didn't, so the two
            // targets compiled different code. WebGL gets the union of both sets.
            var standalone = PlayerSettings.GetScriptingDefineSymbols(NamedBuildTarget.Standalone)
                .Split(';').Where(s => !string.IsNullOrWhiteSpace(s));
            var web = PlayerSettings.GetScriptingDefineSymbols(NamedBuildTarget.WebGL)
                .Split(';').Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
            var missing = standalone.Where(s => !web.Contains(s)).ToList();
            if (missing.Count > 0)
            {
                PlayerSettings.SetScriptingDefineSymbols(NamedBuildTarget.WebGL, string.Join(";", web.Concat(missing)));
                report.Add($"WebGL defines + {string.Join(", ", missing)}");
            }

            // Managed stripping is deliberately NOT synced with Standalone anymore: the web profiles
            // run Medium for size, and stripping breakages get fixed with link.xml / [Preserve].

            AssetDatabase.SaveAssets();

            Debug.Log(report.Count == 0
                ? "[WebBuildSettings] Everything was already configured."
                : "[WebBuildSettings] Applied:\n• " + string.Join("\n• ", report));
        }
    }
}
