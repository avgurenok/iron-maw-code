using Avgurenok.API;
using Avgurenok.Gameplay;
using Cysharp.Threading.Tasks;
using System;
using System.Threading;
using UnityEngine;

namespace Avgurenok.UI
{
    /// <summary>
    /// Closing entry printed by the terminal when the consignment is delivered. Flat register
    /// wording, no congratulation and no threat — the Institute records the outcome and stops.
    /// Registers itself in IRuntimeRegistry so a caller can find it via TryGetFirst without a direct
    /// scene reference. Purely cosmetic: owns no leave/kick timing.
    /// Unused since the route became endless (it was shown at the route's end); kept for a future run ending.
    /// </summary>
    [DefaultExecutionOrder(1000)]
    public class RouteCompletedUI : MonoBehaviour, IRuntimable
    {
        [Tooltip("How long the entry stays visible once Show() is called.")]
        [SerializeField] private float _visibleSeconds = 7f;

        [Tooltip("Chance per session that the crew field prints the Institute's internal accounting term instead. Keep it rare — it must read as an accident.")]
        [SerializeField, Range(0f, 0.5f)] private float _slipChance = 0.12f;

        private bool _visible;
        private ImguiPainter _painter;
        private bool _recordSlipped;
        private CancellationTokenSource _hideCts;

        private const int PanelWidth = 560;
        private const int PanelHeight = 246;
        private const int Padding = 18;
        private const int RowHeight = 20;
        private const int LeaderWidth = 46;

        private GUIStyle _headerStyle;
        private GUIStyle _labelStyle;
        private GUIStyle _dimStyle;
        private GUIStyle _dynamicStyle;
        private bool _stylesInitialised;

        private readonly Lazy<IRuntimeRegistry> _runtimeRegistry =
            new(() => ServiceLocator.Resolve<IRuntimeRegistry>());


        private void Awake()
        {
            _recordSlipped = UnityEngine.Random.value < _slipChance;

            // 🖥️ Shown for seconds per trip, but an enabled OnGUI costs IMGUI events every frame;
            // painting lives on a painter enabled only while visible. See ImguiPainter.
            _painter = ImguiPainter.Attach(gameObject, PaintOverlay);

            _runtimeRegistry.Value.Register(this);
        }

        private void OnDestroy()
        {
            _hideCts?.Cancel();
            _hideCts?.Dispose();

            if (_runtimeRegistry.IsValueCreated)
                _runtimeRegistry.Value.Unregister(this);
        }

        /// <summary>Shows the entry for _visibleSeconds. Safe to call more than once — restarts the timer.</summary>
        public void Show()
        {
            _visible = true;
            _painter?.SetPainting(true);

            _hideCts?.Cancel();
            _hideCts?.Dispose();
            _hideCts = new CancellationTokenSource();

            HideAfterDelay(_hideCts.Token).Forget();
        }

        private async UniTaskVoid HideAfterDelay(CancellationToken ct)
        {
            await UniTask.WaitForSeconds(_visibleSeconds, ignoreTimeScale: true, cancellationToken: ct);
            _visible = false;
            _painter?.SetPainting(false);
        }


        private void PaintOverlay()
        {
            if (!_visible) return;

            InitStylesIfNeeded();

            Rect panel = new(
                (Screen.width - PanelWidth) / 2f,
                (Screen.height - PanelHeight) / 2.5f,
                PanelWidth, PanelHeight);

            IronMawOverlayChrome.DrawPanel(panel, bottomRule: true);

            GUILayout.BeginArea(new Rect(
                panel.x + Padding, panel.y + Padding,
                PanelWidth - Padding * 2, PanelHeight - Padding * 2));

            DrawEntry();

            GUILayout.EndArea();
        }

        // The header breathes on unscaled time — a dead block of text reads as a system
        // dialog, not as something the programme is doing on its own. 🩸
        private void DrawEntry()
        {
            GUILayout.Label("CONSIGNMENT ORDER CLOSED", IronMawOverlayChrome.Tint(
                _dynamicStyle, IronMawUIPalette.Pulse(IronMawUIPalette.CorruptedBright, 1.6f, 0.7f)));

            GUILayout.Space(10);

            GUILayout.Label(IronMawOverlayChrome.Leader("DELIVERY", "ACCEPTED", LeaderWidth), _labelStyle);
            GUILayout.Label(IronMawOverlayChrome.Leader(
                _recordSlipped ? "SUBJECTS" : "CREW", "RELEASED FROM THE ORDER", LeaderWidth), _labelStyle);
            GUILayout.Label(IronMawOverlayChrome.Leader("RECORD", "RETAINED", LeaderWidth), _labelStyle);

            GUILayout.Space(14);

            GUILayout.Label("The terminal session is ending. Nothing further is", _dimStyle);
            GUILayout.Label("required of you. Nothing further will be recorded.", _dimStyle);

            GUILayout.Space(14);

            GUILayout.Label("Crews engaged under this order are not recalled.", _dimStyle);
        }

        private void InitStylesIfNeeded()
        {
            if (_stylesInitialised) return;
            _stylesInitialised = true;

            _labelStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 14,
                alignment = TextAnchor.MiddleLeft,
                wordWrap = false,
                fixedHeight = RowHeight,
                normal = { textColor = IronMawUIPalette.Healthy }
            };

            if (IronMawOverlayChrome.TerminalFont != null)
                _labelStyle.font = IronMawOverlayChrome.TerminalFont;

            _dimStyle = new GUIStyle(_labelStyle) { normal = { textColor = IronMawUIPalette.HealthyDim } };
            _headerStyle = new GUIStyle(_labelStyle) { fontStyle = FontStyle.Bold, fixedHeight = RowHeight + 4 };
            _dynamicStyle = new GUIStyle(_headerStyle);
        }
    }
}