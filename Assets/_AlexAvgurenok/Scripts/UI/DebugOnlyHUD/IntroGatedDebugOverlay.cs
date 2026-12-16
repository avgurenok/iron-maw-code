using Avgurenok.API;
using Avgurenok.Gameplay;
using Cysharp.Threading.Tasks;
using System;
using System.Threading;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Avgurenok.UI
{
    /// <summary>
    /// Base for raw-OnGUI terminal panels that must stay hidden until the loading screen has
    /// fully finished its visual handoff — i.e. LoadingScreenController.OnSequenceCompleted,
    /// which fires only after _blackoutOverlay has faded all the way back to alpha 0.
    ///
    /// The gate is two-way: OnSequenceStarted closes it again. The controller is DontDestroyOnLoad and
    /// remembers the PREVIOUS run's completion, so without the closing edge panels showed over the briefing on a second run.
    ///
    /// Finds the controller through IRuntimeRegistry (it registers itself as IRuntimable),
    /// so no scene reference and no execution-order coupling is needed. Also owns the
    /// conceal key, the shared terminal styles and the rare "slipped record" roll. 🖥️
    /// </summary>
    public abstract class IntroGatedDebugOverlay : MonoBehaviour
    {
        // Single row height for every style below AND for every derived panel's own
        // height math — TotalHeight predictions must use this, never a private duplicate.
        protected const int RowHeight = 22;

        [Header("Panel Gate")]
        [Tooltip("Leave as None to use this panel's own default key.")]
        // ⚠️ Renamed from _toggleKey (was KeyCode) deliberately, NOT [FormerlySerializedAs]'d:
        // Unity serializes enum fields as raw ints, and KeyCode/Key use completely different
        // numbering. Keeping the old field name would have silently reinterpreted any scene-
        // saved KeyCode value as an unrelated (and often out-of-range — ArgumentOutOfRangeException
        // from Keyboard.get_Item) Key value. A fresh field name forces every instance back to
        // Key.None, i.e. "use this panel's own DefaultToggleKey" — the correct behavior here
        // since no panel actually overrode this per-instance.
        [SerializeField] private Key _toggleKeyOverride = Key.None;
        [Tooltip("Extra beat after the loading screen has fully faded out, before the panel appears.")]
        [SerializeField] private float _appearDelay = 0.75f;
        [Tooltip("Playtest fallback: if the Game scene is entered directly (no Bootstrap, no loading screen), unlock anyway after this long.")]
        [SerializeField] private float _noLoadingScreenFallback = 4f;
        [Tooltip("Off = the panel unlocks silently and only appears once the conceal key is pressed.")]
        [SerializeField] private bool _autoShowOnUnlock = true;

        [Header("Record Slip")]
        [Tooltip("Chance per session that this panel prints internal Institute wording that was never meant to reach the operator. Keep it rare — it must read as an accident, not as flavour text.")]
        [SerializeField, Range(0f, 0.5f)] private float _slipChance = 0.07f;

        /// <summary>Rolled once per session. Derived panels use it to swap a single word or field label.</summary>
        protected bool RecordSlipped { get; private set; }


        /// <summary>
        /// 🖥️ Not an auto-property: visibility must toggle the OnGUI painter. Any enabled OnGUI component
        /// costs IMGUI events twice per frame with allocations; see ImguiPainter.
        /// </summary>
        protected bool IsVisible
        {
            get => _isVisible;
            private set
            {
                if (_isVisible == value) return;
                _isVisible = value;
                _painter?.SetPainting(value);
            }
        }

        private bool _isVisible;
        private ImguiPainter _painter;
        protected Key ActiveToggleKey => _toggleKeyOverride == Key.None ? DefaultToggleKey : _toggleKeyOverride;
        protected virtual Key DefaultToggleKey => Key.F3;

        private readonly Lazy<IRuntimeRegistry> _registry =
            new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        private IDisposable _subscription;
        private LoadingScreenController _loadingScreen;
        private CancellationTokenSource _cts;
        private bool _unlocked;
        private GameUIHost _gameUi;

        // Bumped on every Lock(); a pending delayed reveal bails if the gate closed while it waited.
        private int _gateGeneration;


        protected virtual void Awake()
        {
            RecordSlipped = UnityEngine.Random.value < _slipChance;
            _painter = ImguiPainter.Attach(gameObject, PaintOverlay);
        }

        protected virtual void OnEnable()
        {
            _cts = new CancellationTokenSource();

            // Subscribe replays already-registered instances, so a controller that
            // registered before this panel woke up is still delivered here.
            _subscription = _registry.Value.Subscribe<LoadingScreenController>(
                OnLoadingScreenAdded, OnLoadingScreenRemoved);

            WaitForFallbackAsync(_cts.Token).Forget();

            // The painter is a separate component and is not disabled along with the panel.
            _painter?.SetPainting(IsVisible);
        }

        protected virtual void OnDisable()
        {
            _painter?.SetPainting(false);

            _cts?.Cancel();
            _cts?.Dispose();
            _cts = null;

            DetachFromLoadingScreen();

            _subscription?.Dispose();
            _subscription = null;

            // Rebuild styles next time — GUI.skin references go stale after a domain reload.
            _stylesInitialised = false;
        }

        protected virtual void Update()
        {
            if (!_unlocked) return;

            // Keyboard.current is null when no keyboard device is present (e.g. headless) —
            // the old Input.GetKeyDown never had this failure mode, so it's the one thing
            // this migration actually adds over the legacy call.
            if (Keyboard.current != null && Keyboard.current[ActiveToggleKey].wasPressedThisFrame)
                IsVisible = !IsVisible;
        }


        private void OnLoadingScreenAdded(LoadingScreenController controller)
        {
            if (_loadingScreen != null) return;
            _loadingScreen = controller;

            // 🔒 Both gate edges: the intro can start AFTER the panel woke up (Train.prefab loads before
            // PlayIntroSequence), and that start must lock the panel again.
            controller.OnSequenceStarted += Lock;
            controller.OnSequenceCompleted += Unlock;

            // A panel enabled after the sequence finished must not wait for an event that won't fire again.
            if (controller.IsSequenceCompleted) Unlock();
        }

        private void OnLoadingScreenRemoved(LoadingScreenController controller)
        {
            if (_loadingScreen != controller) return;
            DetachFromLoadingScreen();
        }

        private void DetachFromLoadingScreen()
        {
            if (_loadingScreen == null) return;

            _loadingScreen.OnSequenceStarted -= Lock;
            _loadingScreen.OnSequenceCompleted -= Unlock;
            _loadingScreen = null;
        }

        // 🐞 Only covers the "no loading screen exists at all" case — once a controller is
        // found we wait for its event however long the briefing takes (~50 s unskipped).
        private async UniTaskVoid WaitForFallbackAsync(CancellationToken ct)
        {
            await UniTask.WaitForSeconds(_noLoadingScreenFallback, ignoreTimeScale: true, cancellationToken: ct);

            if (_loadingScreen == null) Unlock();
        }

        private void Unlock()
        {
            if (_unlocked) return;
            _unlocked = true;

            if (_autoShowOnUnlock && _cts != null)
                RevealAfterDelayAsync(_gateGeneration, _cts.Token).Forget();
        }

        /// <summary>
        /// Resets the gate: hides the panel and waits for OnSequenceCompleted again. Bumping the generation
        /// kills a pending RevealAfterDelayAsync; _cts can't be cancelled since the fallback timer shares it.
        /// </summary>
        private void Lock()
        {
            _gateGeneration++;
            _unlocked = false;
            IsVisible = false;
        }

        private async UniTaskVoid RevealAfterDelayAsync(int generation, CancellationToken ct)
        {
            await UniTask.WaitForSeconds(_appearDelay, ignoreTimeScale: true, cancellationToken: ct);

            if (generation != _gateGeneration) return;

            // 🛡️ The sequence may have started before we subscribed to OnSequenceStarted; re-arm the gate
            // so only OnSequenceCompleted (blackout fully faded) can open it.
            if (_loadingScreen != null && !_loadingScreen.IsSequenceCompleted)
            {
                Lock();
                return;
            }

            IsVisible = true;
        }


        // Called by ImguiPainter, not by Unity directly; see IsVisible.
        private void PaintOverlay()
        {
            if (!IsVisible || IsCoveredByPauseMenu()) return;

            EnsureStyles();
            DrawOverlay();
        }

        protected abstract void DrawOverlay();

        // IMGUI always draws over every uGUI canvas, so the panels step aside while a pause sheet is up.
        private bool IsCoveredByPauseMenu()
        {
            if (_gameUi == null && !_registry.Value.TryGetFirst(out _gameUi)) return false;
            return _gameUi.PauseMenu != null && _gameUi.PauseMenu.IsOpen;
        }

        // Thin wrappers over IronMawOverlayChrome — keeps derived panels terse and lets
        // non-gated surfaces (RouteCompletedUI) reuse the exact same drawing code.
        protected static void DrawPanelChrome(Rect panel) => IronMawOverlayChrome.DrawPanel(panel);

        protected static GUIStyle Tint(GUIStyle style, Color color) => IronMawOverlayChrome.Tint(style, color);

        protected static string Leader(string label, string value, int totalChars)
            => IronMawOverlayChrome.Leader(label, value, totalChars);


        protected GUIStyle HeaderStyle { get; private set; }
        protected GUIStyle LabelStyle { get; private set; }
        protected GUIStyle DimStyle { get; private set; }
        protected GUIStyle FaintStyle { get; private set; }
        protected GUIStyle DynamicStyle { get; private set; }

        private bool _stylesInitialised;

        private void EnsureStyles()
        {
            if (_stylesInitialised) return;
            _stylesInitialised = true;

            // fixedHeight alone is not enough: GUI.skin.label carries its own margin/padding,
            // and GUILayout adds style.margin on top of fixedHeight when stacking rows. Left
            // uncleared, that margin compounds across a dozen rows into real clipped height —
            // which is exactly what happened here. Zero both out so RowHeight is the ENTIRE
            // row, no hidden extra pixels from the skin.
            LabelStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 13,
                fontStyle = FontStyle.Normal,
                alignment = TextAnchor.MiddleLeft,
                wordWrap = false,
                fixedHeight = RowHeight,
                margin = new RectOffset(0, 0, 0, 0),
                padding = new RectOffset(0, 0, 0, 0),
                normal = { textColor = IronMawUIPalette.Healthy }
            };

            if (IronMawOverlayChrome.TerminalFont != null)
                LabelStyle.font = IronMawOverlayChrome.TerminalFont;

            DimStyle = new GUIStyle(LabelStyle) { normal = { textColor = IronMawUIPalette.HealthyDim } };
            FaintStyle = new GUIStyle(LabelStyle) { normal = { textColor = IronMawUIPalette.HealthyFaint } };
            DynamicStyle = new GUIStyle(LabelStyle);
            HeaderStyle = new GUIStyle(LabelStyle)
            {
                fontStyle = FontStyle.Bold,
                fixedHeight = RowHeight + 4
            };

            OnStylesCreated();
        }

        /// <summary>Hook for derived panels that need extra styles built inside OnGUI.</summary>
        protected virtual void OnStylesCreated() { }
    }
}