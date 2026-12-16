using Unity.Scripting.LifecycleManagement;
﻿using UnityEngine;

namespace Avgurenok.API
{
    /// <summary>
    /// Shared drawing primitives for the game's raw-OnGUI overlays, so every panel reads as
    /// the same terminal without forcing unrelated classes to share a base class. 🖥️
    /// Colors come from IronMawUIPalette — never hardcode them at the call site.
    /// </summary>
    public static partial class IronMawOverlayChrome
    {
        private const float RuleThickness = 2f;
        private const int FontSize = 13;

        // Order = preference; one or two names per OS (Windows / macOS / Linux).
        // Never pass this array to CreateDynamicFontFromOSFont directly; see TerminalFont.
        private static readonly string[] MonospaceCandidates =
        {
            "Consolas", "Courier New", "Menlo", "DejaVu Sans Mono", "Liberation Mono"
        };

        [AutoStaticsCleanup]
        private static Font _terminalFont;
        [AutoStaticsCleanup]
        private static bool _fontResolved;

        /// <summary>
        /// OS monospace font, or null (styles then keep the default font).
        /// The array overload of CreateDynamicFontFromOSFont uses the FIRST name as the primary face
        /// and the rest only as glyph fallbacks. A missing primary (e.g. Consolas on macOS) logs an
        /// error on every text draw and renders no text, so we create the font from a single name
        /// that the OS reports as installed.
        /// </summary>
        public static Font TerminalFont
        {
            get
            {
                // Cache failure too, so a missing font is not retried on every access.
                if (_fontResolved) return _terminalFont;

                _fontResolved = true;
                _terminalFont = ResolveInstalledMonospaceFont();
                return _terminalFont;
            }
        }

        private static Font ResolveInstalledMonospaceFont()
        {
            string[] installed;
            try
            {
                installed = Font.GetOSInstalledFontNames();
            }
            catch
            {
                // Platform cannot enumerate fonts; fall back to the skin's default font.
                return null;
            }

            if (installed == null || installed.Length == 0) return null;

            foreach (string candidate in MonospaceCandidates)
            {
                string installedName = MatchInstalled(installed, candidate);
                if (installedName == null) continue;

                Font font = Font.CreateDynamicFontFromOSFont(installedName, FontSize);
                if (font != null) return font;
            }

            return null;
        }

        // Return the exact string the OS reported: it may be a family ("Menlo") or a full name
        // ("Menlo Regular", "Menlo-Regular"), so we do not guess the format.
        private static string MatchInstalled(string[] installed, string candidate)
        {
            foreach (string name in installed)
            {
                if (string.Equals(name, candidate, System.StringComparison.OrdinalIgnoreCase))
                    return name;
            }

            foreach (string name in installed)
            {
                if (name != null && name.StartsWith(candidate, System.StringComparison.OrdinalIgnoreCase))
                    return name;
            }

            return null;
        }

        /// <summary>Panel fill plus a venous top rule. Optional bottom rule for large, centered panels.</summary>
        public static void DrawPanel(Rect panel, bool bottomRule = false)
        {
            GUI.color = IronMawUIPalette.PanelBackground;
            GUI.DrawTexture(panel, Texture2D.whiteTexture);
            GUI.color = Color.white;

            DrawRule(new Rect(panel.x, panel.y, panel.width, RuleThickness), IronMawUIPalette.Corrupted);

            if (bottomRule)
            {
                DrawRule(new Rect(panel.x, panel.yMax - RuleThickness, panel.width, RuleThickness),
                    IronMawUIPalette.Corrupted);
            }
        }

        public static void DrawRule(Rect rect, Color color)
        {
            GUI.color = color;
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = Color.white;
        }

        /// <summary>
        /// "LABEL ......... VALUE" — the register-entry look of every printed IRONWAY document.
        /// Allocates per call; fine for debug panels, do not use in a hot loop.
        /// </summary>
        public static string Leader(string label, string value, int totalChars)
        {
            int dots = Mathf.Max(2, totalChars - label.Length - value.Length - 2);
            return $"{label} {new string('.', dots)} {value}";
        }

        /// <summary>
        /// Recolors a style in place and returns it. Only ever pass a style dedicated to
        /// per-frame tinting — passing a shared style will permanently clobber its color.
        /// </summary>
        public static GUIStyle Tint(GUIStyle style, Color color)
        {
            style.normal.textColor = color;
            return style;
        }
    }
}