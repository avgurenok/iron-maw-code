using UnityEngine;
using Unity.Scripting.LifecycleManagement;
using Avgurenok.Gameplay;
using UnityEngine.InputSystem;

namespace Avgurenok.UI
{
    /// <summary>
    /// Contributor controls card: the same list as page 2 of the start-of-game manual sheet. Playtest aid:
    /// remove before release, or gate behind a debug flag. F4 conceals.
    /// Stacks directly under TrainPressureDebugUI via its TotalHeight.
    /// </summary>
    [DefaultExecutionOrder(1000)]
    public class ControlsHintUI : IntroGatedDebugOverlay
    {
        [Header("Layout")]
        [Tooltip("Gap between the boiler panel above and this card.")]
        [SerializeField] private int _gapBelowTelemetry = 8;

        protected override Key DefaultToggleKey => Key.F4;


        private const int PanelX = 10;
        private const int PanelWidth = 330;
        private const int Padding = 10;
        private const int LeaderWidth = 38;
        private const int FooterSpacing = 6;
        private const int FooterRowCount = 2; // "CARD 1 OF 1" + conceal hint

        // Same safety margin as TrainPressureDebugUI.TotalHeight — see its comment.
        private const int SafetyMargin = 12;

        private int PanelY => 10 + TrainPressureDebugUI.TotalHeight + _gapBelowTelemetry;

        // Action first, key second — a register entry, not a keybind list.
        [NoAutoStaticsCleanup]
        private static readonly (string Action, string Key)[] _bindings = new[]
        {
            ("MOVE",             "WASD"),
            ("SPRINT",           "SHIFT"),
            ("JUMP",             "SPACE"),
            ("CROUCH",           "C"),
            ("HANDLE / TAKE",    "E"),
            ("USE HELD ITEM",    "LMB"),
            ("ALT USE ITEM",     "RMB / Q"),
            ("SWITCH ITEM",      "WHEEL / Z / X"),
            ("RELEASE ITEM",     "G"),
            ("WEAR HEADWEAR",    "H"),
            ("OWN CHANNEL MUTE", "V"),
            ("MENU",             "TAB"),
        };


        protected override void DrawOverlay()
        {
            // Must match every GUILayout call below row-for-row — see TrainPressureDebugUI's
            // TotalHeight comment for why fixedHeight styles make this safe to predict.
            int panelHeight = Padding * 2
                + (RowHeight + 4)                          // header
                + _bindings.Length * RowHeight             // one row per binding
                + FooterSpacing
                + FooterRowCount * RowHeight                // "CARD 1 OF 1" + conceal hint
                + SafetyMargin;

            Rect panel = new(PanelX, PanelY, PanelWidth, panelHeight);
            DrawPanelChrome(panel);

            GUILayout.BeginArea(new Rect(
                PanelX + Padding, PanelY + Padding,
                PanelWidth - Padding * 2, panelHeight - Padding * 2));

            // "Subject" is the accounting term. It is not to be explained to them.
            GUILayout.Label(RecordSlipped
                ? "[ SUBJECT INSTRUCTION CARD ]"
                : "[ CONTRIBUTOR CONTROLS ]", HeaderStyle);

            foreach (var (action, key) in _bindings)
                GUILayout.Label(Leader(action, key, LeaderWidth), LabelStyle);

            GUILayout.Space(6);

            GUILayout.Label("CARD 1 OF 1 . REVERSE BLANK", FaintStyle);
            GUILayout.Label($"[{ActiveToggleKey} CONCEAL]", FaintStyle);

            GUILayout.EndArea();
        }
    }
}