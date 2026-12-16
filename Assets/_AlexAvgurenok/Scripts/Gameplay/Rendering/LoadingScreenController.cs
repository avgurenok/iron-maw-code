using Avgurenok.API;
using Cysharp.Threading.Tasks;
using DG.Tweening;
using System;
using System.Collections.Generic;
using System.Threading;
using TMPro;
using Unity.Netcode;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.Rendering;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Full-screen loading screen for both directions: menu -> Game (dispatch, with the crew roster) and
    /// Game -> menu (return). The view (LoadingScreenView) lives on this object's Screen Space - Overlay canvas,
    /// so it covers the screen no matter which camera renders underneath.
    ///
    /// Dispatch (per machine, locally):
    ///   FadeToBlack (host: transition start, clients: NGO load start) -> [NGO loads Game] -> PlayIntroSequence ->
    ///     audio duck + hum -> padded hold -> loading camera off, OnGameCameraActivationAllowed (player camera renders
    ///     UNDER the opaque view) -> shader warmup until frames are steady -> audio back, view fades out ->
    ///     OnSequenceCompleted.
    /// Return: BeginReturnToMenuAsync (view fades in, world audio ducks) -> caller leaves the session and loads
    ///   MainMenu -> EndReturnToMenuAsync (warmup, view fades out over the menu).
    ///
    /// The loading camera renders nothing (solid black, empty culling mask): it only keeps a camera alive while
    /// no game or menu camera exists. Rendering world layers from it once showed the bare Game scene.
    ///
    /// The hum is a UI-bus loop owned by AudioManager, not by this object, so every exit path
    /// (normal end, forced disconnect, cancellation, teardown) kills it explicitly. See StopHum.
    /// </summary>
    [RequireComponent(typeof(Canvas))]
    public class LoadingScreenController : MonoBehaviour, ILoadingScreenService, IRuntimable
    {
        // Negative = hold until we restore explicitly (see IAudioWriteService.DuckMixerParameter).
        private const float HeldDuckFadeIn = -1f;

        // Above every menu/game canvas, below the forced-disconnect blackout and the cursor (BlackScreen canvas, 32767).
        private const int ViewSortingOrder = 32000;

        // ── Inspector ────────────────────────────────────────────────────────

        [Header("Loading View")]
        [SerializeField, RequiredValue] private TMP_FontAsset _font;
        [Tooltip("Retro ink (IRON MAW/UI/Retro Ink SDF, LoadingInk_Retro): the font's default one carries fog and an HDR face color.")]
        [SerializeField, RequiredValue] private Material _fontMaterial;
        [Tooltip("Retro image material (LoadingUI_Retro) for the backdrop and spinner: dither on the 640x360 grid.")]
        [SerializeField, RequiredValue] private Material _imageMaterial;

        [Header("Forced Disconnect Blackout")]
        [Tooltip("Image on a SEPARATE Screen Space - Overlay Canvas above the loading view. Only the forced-disconnect path uses it; the pause menu raises its message above it.")]
        [SerializeField, RequiredValue] private Image _blackoutOverlay;
        [SerializeField] private float _blackoutFadeInDuration = 0.15f;

        [Header("Debug")]
        [Tooltip("Skip Intro and its timing multiplier live in DevLaunchSettingsSO, the single dev-launch panel.")]
        [SerializeField, RequiredValue] private DevLaunchSettingsSO _devLaunchSettings;

        [Header("Dispatch Timing (seconds)")]
        [SerializeField] private float _fadeToBlackDuration = 0.5f;
        [Tooltip("Opaque hold after the local load, before the game camera turns on.")]
        [SerializeField] private float _holdOnBlack = 1.5f;
        [Tooltip("Shortest time the view stays up before the game camera turns on, counted from its fade-in. Pads quick loads.")]
        [SerializeField] private float _minimumViewTime = 2.5f;
        [Tooltip("Text and snake fade out this fast, alone; the bare dark backdrop stays for the beat.")]
        [SerializeField] private float _contentFadeOutDuration = 0.25f;
        [Tooltip("Then the dark backdrop fades away over this long.")]
        [SerializeField] private float _backdropFadeOutDuration = 2.2f;

        [Header("Shader Warmup (seconds)")]
        [Tooltip("The new scene renders under the opaque view for at least this long, so first-draw shader hitches stay hidden.")]
        [SerializeField] private float _warmupMinSeconds = 1.5f;
        [Tooltip("Gives up waiting for steady frames after this long.")]
        [SerializeField] private float _warmupMaxSeconds = 8f;
        [Tooltip("A frame at or under this duration counts as steady.")]
        [SerializeField] private float _steadyFrameSeconds = 0.05f;
        [SerializeField] private int _steadyFramesRequired = 20;
        [Tooltip("Web: the dispatch view stays up until IShaderWarmupService finishes (first visit ~10 s on a desktop GPU, more on laptops), at most this long.")]
        [SerializeField] private float _shaderWarmupMaxSeconds = 90f;
        private int _shaderNotePercent = -1;

        [Header("Return Timing (seconds)")]
        [SerializeField] private float _returnFadeOutDuration = 0.8f;
        [SerializeField] private float _returnMinimumViewTime = 2.5f;
        [SerializeField] private float _returnWarmupMinSeconds = 0.5f;
        [Tooltip("Backdrop fade-out over the menu, after the content has gone.")]
        [SerializeField] private float _returnBackdropFadeOutDuration = 1.1f;

        [Header("Audio")]
        [Tooltip("Ducked for the whole loading screen. UIVolume is deliberately NOT here — UI clicks stay audible.")]
        [SerializeField]
        private MixerParameter[] _duckedParameters =
        {
            MixerParameter.VoiceChatVolume,
            MixerParameter.SFXVolume,
        };
        [Tooltip("How hard the duck attenuates — 0 = fully muted.")]
        [SerializeField, Range(0f, 1f)] private float _audioDuckToNormalized = 0f;
        [SerializeField] private float _audioFadeOutDuration = 0.1f;
        [SerializeField] private float _audioFadeInDuration = 2.5f;

        [Header("Loading Hum")]
        [Tooltip("Quiet hum under the dispatch screen. Lives on the UI bus, the only one the loading duck does NOT touch (see Ducked Parameters), so it rises exactly as the world goes silent. OFF for now: HorrorHum0 has no clip in AudioLibrary (removed to save build size); bind one before turning this on.")]
        [SerializeField] private bool _playLoadingHum = false;
        [SerializeField, Range(0f, 1f)] private float _humVolume = 0.18f;
        [SerializeField] private float _humFadeInDuration = 3.0f;
        [Tooltip("The hum leaves with the view; matches Backdrop Fade Out Duration by default.")]
        [SerializeField] private float _humFadeOutDuration = 2.0f;

        [Header("Optional Volume (only for Screen Space - Camera)")]
        [Tooltip("STRICTLY OPTIONAL. Needed only if the loading canvas is switched from Screen Space - Overlay (current) to Screen Space - Camera, where post-processing would apply to it. Overlay UI is never post-processed, so leave empty. Kept at weight 0 when assigned.")]
        [SerializeField] private Volume _loadingVolume;

        [Header("Camera")]
        [Tooltip("Black, renders no layers. On only while no game/menu camera should exist.")]
        [SerializeField, RequiredValue] private Camera _overlayCamera;
        [Tooltip("AudioListener of the loading camera. Unity errors on 2+ active listeners, so it only runs while no player listener exists.")]
        [SerializeField, RequiredValue] private AudioListener _overlayAudioListener;

        // ── Events ───────────────────────────────────────────────────────────

        public bool IsIntroPlaying { get; private set; }

        /// <summary>True once the view has fully faded out after a dispatch: the real "we're in the game" moment.</summary>
        public bool IsSequenceCompleted { get; private set; }

        /// <summary>True from the moment the view starts fading out (the world is still partly covered) until the next sequence.</summary>
        public bool IsFadingIn { get; private set; }

        public event Action OnGameCameraActivationAllowed;
        public event Action OnSequenceStarted;
        public event Action OnSequenceCompleted;

        /// <summary>
        /// Sorting order of the Screen Space - Overlay Canvas hosting _blackoutOverlay.
        /// Lets other Overlay-canvas UI (e.g. GameUIHost's pause menu during a forced
        /// disconnect) position itself above the blackout via GameUIHost.RaiseAboveBlackout.
        /// </summary>
        public int BlackoutCanvasSortingOrder => _blackoutOverlay.canvas.sortingOrder;

        // ── Private state ─────────────────────────────────────────────────────

        private readonly Lazy<IAudioWriteService> _audioWrite =
            new(() => ServiceLocator.Resolve<IAudioWriteService>());

        private readonly Lazy<IRuntimeRegistry> _registry =
            new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        private readonly Lazy<IRenderResolutionWriteService> _renderResolution =
            new(() => ServiceLocator.Resolve<IRenderResolutionWriteService>());

        private LoadingScreenView _view;
        private CancellationTokenSource _cts;

        // Bumped by every RestartCts. Cancellation is observed on the next PlayerLoop tick, so a
        // late finally from the previous run could otherwise stop the NEXT run's hum.
        private int _sequenceGeneration;

        // Tracks the in-flight ducks so a forced-disconnect or a second sequence can
        // restore them early instead of leaving the mixer stuck at the ducked value.
        private readonly List<AudioDuckHandle> _activeDucks = new();
        private readonly List<AudioListener> _suspendedListeners = new();
        private bool _holdOverlayListener;

        // Loop on a dedicated UI-pool source owned by AudioManager, not this object: unless stopped
        // explicitly it survives scene unloads and returning to the menu.
        private const UISoundType HumSound = UISoundType.HorrorHum0;

        private bool _humPlaying;

        // ── Debug skip helpers ───────────────────────────────────────────────

        // Scales a timing down for DevLaunchSettingsSO.SkipIntro instead of zeroing it — a zero-duration
        // DOTween call still completes correctly, but keeping it non-zero avoids edge cases
        // in ToUniTask()/sequencing that only show up at exactly 0s.
        private float Scaled(float duration) => _devLaunchSettings.SkipIntro ? duration * _devLaunchSettings.SkipIntroScale : duration;

        // ── Audio helpers ─────────────────────────────────────────────────────

        private void StartDucks(float fadeOutDuration)
        {
            RestoreDucks(0f);
            foreach (var parameter in _duckedParameters)
            {
                _activeDucks.Add(_audioWrite.Value.DuckMixerParameter(
                    parameter, _audioDuckToNormalized, fadeOutDuration, HeldDuckFadeIn));
            }
        }

        private void RestoreDucks(float duration)
        {
            foreach (var handle in _activeDucks) _audioWrite.Value.RestoreMixerParameter(handle, duration);
            _activeDucks.Clear();
        }

        // Idempotent: FadeInUISoundLoop on a playing loop only ramps volume, never stacks a copy.
        private void StartHum()
        {
            if (!_playLoadingHum)
            {
                // Toggle was turned off between runs; don't leave the previous hum hanging.
                StopHum(0f);
                return;
            }

            _humPlaying = true;
            _audioWrite.Value.FadeInUISoundLoop(HumSound, _humVolume, Scaled(_humFadeInDuration));
        }

        /// <summary>
        /// Stops the hum only if <paramref name="generation"/> is still current; for finally blocks
        /// that may run after the next sequence started (see _sequenceGeneration).
        /// </summary>
        private void StopHum(float fadeOutDuration, int generation)
        {
            if (generation != _sequenceGeneration) return;
            StopHum(fadeOutDuration);
        }

        private void StopHum(float fadeOutDuration)
        {
            // Without this guard a second call (happy path + finally) restarts the fade from the
            // current volume, dragging the hum tail into gameplay.
            if (!_humPlaying) return;
            _humPlaying = false;

            // TryResolve, not _audioWrite.Value: on app quit the locator may be gone, and Lazy
            // would cache the thrown exception forever.
            if (ServiceLocator.TryResolve<IAudioWriteService>(out var audio))
                audio.FadeOutUISoundLoop(HumSound, fadeOutDuration);
        }

        // Hard unconditional stop for teardown, where a fade would never finish.
        private void StopHumImmediate()
        {
            _humPlaying = false;

            if (ServiceLocator.TryResolve<IAudioWriteService>(out var audio))
                audio.StopUISoundLoop(HumSound);
        }

        // ── Lifecycle ─────────────────────────────────────────────────────────

        private void Awake()
        {
            var canvas = GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = ViewSortingOrder;
            _view = LoadingScreenView.Create(canvas, _font, _fontMaterial, _imageMaterial);

            // Enforced here, not only in the scene: a world-rendering loading camera is exactly the bug
            // that showed the bare Game scene through the loading screen.
            _overlayCamera.clearFlags = CameraClearFlags.SolidColor;
            _overlayCamera.backgroundColor = Color.black;
            _overlayCamera.cullingMask = 0;

            if (_loadingVolume != null) _loadingVolume.weight = 0f;

            // Off by default: nothing needs it until a sequence runs.
            SetOverlayCameraEnabled(false);

            _blackoutOverlay.color = Color.clear;
            _blackoutOverlay.raycastTarget = false;
        }

        // Camera and listener together, so they can't drift out of sync (listener fighting the
        // player's for the "one active listener" slot). Turning the overlay OFF keeps its listener alive
        // until another one is active (LateUpdate hand-off): the player's listener can appear many frames
        // later (host waiting for a slow client), and a gap means "no audio listeners" spam.
        private void SetOverlayCameraEnabled(bool value)
        {
            // Teardown: Persistent unloads cameras before a cancelled sequence's finally runs.
            if (_overlayCamera == null || _overlayAudioListener == null) return;
            _overlayCamera.enabled = value;
            if (value)
            {
                _overlayAudioListener.enabled = true;
                _holdOverlayListener = false;
                return;
            }
            RestoreSuspendedListeners();
            _holdOverlayListener = true;
            _overlayAudioListener.enabled = true;
            ReleaseOverlayListenerIfReplaced();
        }

        private void LateUpdate()
        {
            if (_holdOverlayListener) ReleaseOverlayListenerIfReplaced();
            UpdateShaderNote();
        }

        private void ReleaseOverlayListenerIfReplaced()
        {
            if (_overlayAudioListener == null || _overlayCamera.enabled) return;
            foreach (var listener in FindObjectsByType<AudioListener>())
            {
                if (listener == _overlayAudioListener || !listener.enabled) continue;
                _overlayAudioListener.enabled = false;
                _holdOverlayListener = false;
                return;
            }
        }

        // Scene load starts: the menu/player listener is about to unload and the main thread stalls, so
        // the overlay listener takes over now. Others are muted to keep exactly one active; whatever
        // survives is restored when the overlay turns off.
        private void TakeOverAudioListener()
        {
            if (_overlayAudioListener == null) return;
            foreach (var listener in FindObjectsByType<AudioListener>())
            {
                if (listener == _overlayAudioListener || !listener.enabled) continue;
                listener.enabled = false;
                _suspendedListeners.Add(listener);
            }
            SetOverlayCameraEnabled(true);
        }

        private void RestoreSuspendedListeners()
        {
            foreach (var listener in _suspendedListeners)
                if (listener != null) listener.enabled = true;
            _suspendedListeners.Clear();
        }

        private void OnEnable() => _registry.Value.Register(this);

        private void OnDisable()
        {
            _registry.Value.Unregister(this);

            // The loop lives on AudioManager, so disabling this canvas alone would not stop it.
            StopHumImmediate();
        }

        private void OnDestroy()
        {
            _cts?.Cancel();
            _cts?.Dispose();

            // Last-resort safety net — no-op on already restored/superseded handles.
            // Without this, a teardown mid-duck would leave voice and SFX stuck silent.
            RestoreDucks(0f);
            StopHumImmediate();
        }

        // ── ILoadingScreenService ─────────────────────────────────────────────

        public void FadeToBlack(float duration = 0.5f)
        {
            MarkSequenceStarted();
            // Snap, never tween: the Game load stalls the main thread and a fade would freeze half-transparent.
            _view.ShowOpaque(LoadingScreenView.Mode.Dispatch);
            TakeOverAudioListener();
            // The menu camera lives into the Game load frame and drew the fresh world under the view: every unwarmed
            // variant compiled in that one frame (8.7 s on a cold Web cache). It has nothing left to show anyway.
            DisableMenuCameras();
            // The screen is black from here on: compile the remaining shaders while the Game scene loads.
            BeginShaderWarmup();
        }

        private void DisableMenuCameras()
        {
            bool any = false;
            foreach (Camera cam in Camera.allCameras)
            {
                if (cam == _overlayCamera || cam.gameObject.scene.name != ScenesKeys.MainMenu) continue;
                cam.enabled = false;
                any = true;
            }
            // Something must still clear the backbuffer under the view; the intro sequence takes it from here.
            if (any) SetOverlayCameraEnabled(true);
        }

        public void PlayIntroSequence()
        {
            RestartCts();
            MarkSequenceStarted();
            IsIntroPlaying = true;

            // The loading camera bridges the gap between the menu camera unloading and the player camera.
            SetOverlayCameraEnabled(true);

            RunSequenceAsync(_cts.Token, _sequenceGeneration).Forget();
        }

        /// <summary>
        /// Forced-disconnect blackout — plays when the local player loses their character
        /// mid-session (host crash/kick/lobby closed) BEFORE NetworkManager.Shutdown()
        /// despawns their PlayerObject. Holds black with the pause menu's message raised above it
        /// (see BlackoutCanvasSortingOrder) until the return to the menu clears it.
        /// </summary>
        public void PlayForcedDisconnectSequence()
        {
            RestartCts();
            IsIntroPlaying = false;
            MarkSequenceStarted();

            // Kill first: a pending clear's OnKill would reset the raycast flag set below.
            _blackoutOverlay.DOKill();
            // Block clicks through the black: the message's own canvas sits above it.
            _blackoutOverlay.raycastTarget = true;

            // No hum on a forced exit. Stopped here, not in finally: the cancelled intro's
            // generation-checked finally will no longer fire it.
            StopHum(_humFadeOutDuration);

            RunForcedDisconnectSequenceAsync(_cts.Token).Forget();
        }

        /// <summary>
        /// Symmetric exit from PlayForcedDisconnectSequence. Call once the loading view covers the screen
        /// (BeginReturnToMenuAsync) or after the menu is up; it never fades out on its own.
        /// </summary>
        public void ClearForcedDisconnectBlackout()
        {
            _blackoutOverlay.DOKill();
            _blackoutOverlay.DOFade(0f, _blackoutFadeInDuration).SetUpdate(true)
                .OnKill(() => _blackoutOverlay.raycastTarget = false);
        }

        public async UniTask BeginReturnToMenuAsync(CancellationToken ct)
        {
            RestartCts();
            IsIntroPlaying = false;
            MarkSequenceStarted();
            StopHum(_humFadeOutDuration);

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _cts.Token);

            // A forced disconnect already ducked; re-ducking would restore first and pop the world audio back.
            if (_activeDucks.Count == 0) StartDucks(_returnFadeOutDuration);
            _view.Show(LoadingScreenView.Mode.Return);
            await _view.FadeAsync(1f, _returnFadeOutDuration, Ease.InOutSine, linked.Token);

            // Camera only: the player's listener is alive until the session shuts down.
            _overlayCamera.enabled = true;
        }

        public async UniTask EndReturnToMenuAsync(CancellationToken ct)
        {
            if (_cts == null) RestartCts();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _cts.Token);
            try
            {
                // The menu brings its own camera and listener.
                SetOverlayCameraEnabled(false);

                await WaitUntilAsync(_view.ShownAt + _returnMinimumViewTime, linked.Token);
                await WarmupAsync(_returnWarmupMinSeconds, requireLocalPlayer: false, linked.Token);

                RestoreDucks(_audioFadeInDuration);
                await _view.FadeOutAsync(_contentFadeOutDuration, _returnBackdropFadeOutDuration, Ease.InOutSine, linked.Token);
            }
            finally
            {
                ForceLoadingVfxOff();
            }
        }

        /// <summary>
        /// Called by EVERY sequence entry: IsSequenceCompleted survives returning to the menu, and
        /// Game-scene objects wake before PlayIntroSequence and would otherwise see the previous run's true.
        /// </summary>
        private void MarkSequenceStarted()
        {
            IsSequenceCompleted = false;
            IsFadingIn = false;
            OnSequenceStarted?.Invoke();
        }

        private void RestartCts()
        {
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = new CancellationTokenSource();
            _sequenceGeneration++;
        }

        // ── Sequence ──────────────────────────────────────────────────────────

        private async UniTaskVoid RunSequenceAsync(CancellationToken ct, int generation)
        {
            try
            {
                // Clients may get here before their FadeToBlack tween finished; continue from the current alpha.
                _view.Show(LoadingScreenView.Mode.Dispatch);
                BeginShaderWarmup(); // idempotent; covers a sequence that started without FadeToBlack
                if (_view.Alpha < 1f)
                    await _view.FadeAsync(1f, Scaled(_fadeToBlackDuration), Ease.Linear, ct);

                StartDucks(_audioFadeOutDuration);

                // Right after the duck: the world falls silent as the hum rises.
                StartHum();

                float holdUntil = Mathf.Max(Time.unscaledTime + Scaled(_holdOnBlack), _view.ShownAt + Scaled(_minimumViewTime));
                await WaitUntilAsync(holdUntil, ct);

                // Web: the world must not draw before the shaders are in, or every unwarmed variant compiles in one frame.
                await WaitForShadersAsync(ct);

                // The view stays opaque: the player camera starts rendering underneath it.
                SetOverlayCameraEnabled(false);
                IsIntroPlaying = false;
                OnGameCameraActivationAllowed?.Invoke();

                // Switch to pixel resolution while the view still hides it.
                _renderResolution.Value.Refresh();

                await WarmupAsync(Scaled(_warmupMinSeconds), requireLocalPlayer: true, ct, waitForShaders: true);

                RestoreDucks(Scaled(_audioFadeInDuration));

                // Hum fades with the view; clears _humPlaying so finally won't touch this fade.
                StopHum(Scaled(_humFadeOutDuration));

                IsFadingIn = true;
                await _view.FadeOutAsync(Scaled(_contentFadeOutDuration), Scaled(_backdropFadeOutDuration), Ease.InOutSine, ct);

                IsSequenceCompleted = true;
                OnSequenceCompleted?.Invoke();
            }
            finally
            {
                IsIntroPlaying = false;

                // Cancellation must take the hum along; generation check spares the next run's hum.
                StopHum(Scaled(_humFadeOutDuration), generation);

                ForceLoadingVfxOff();
            }
        }

        private static async UniTask WaitUntilAsync(float unscaledTime, CancellationToken ct)
        {
            float wait = unscaledTime - Time.unscaledTime;
            if (wait > 0f)
                await UniTask.WaitForSeconds(wait, ignoreTimeScale: true, cancellationToken: ct);
        }

        /// <summary>
        /// Keeps the view up while the scene underneath compiles shaders and streams in: at least
        /// minSeconds, then until enough steady frames in a row (and the local player exists), capped.
        /// </summary>
        private async UniTask WarmupAsync(float minSeconds, bool requireLocalPlayer, CancellationToken ct, bool waitForShaders = false)
        {
            float start = Time.unscaledTime;
            float maxSeconds = Mathf.Max(minSeconds, Scaled(_warmupMaxSeconds));
            int steadyFrames = 0;
            IShaderWarmupService shaders = waitForShaders && ServiceLocator.TryResolve(out IShaderWarmupService s) ? s : null;

            try
            {
                while (true)
                {
                    await UniTask.Yield(PlayerLoopTiming.Update, ct);

                    float elapsed = Time.unscaledTime - start;
                    // Compile frames are long by design: steadiness only counts once the shaders are in.
                    bool shadersReady = shaders == null || shaders.IsComplete;
                    steadyFrames = shadersReady && Time.unscaledDeltaTime <= _steadyFrameSeconds ? steadyFrames + 1 : 0;

                    bool playerReady = !requireLocalPlayer || IsLocalPlayerReady();
                    if (elapsed >= minSeconds && steadyFrames >= _steadyFramesRequired && playerReady && shadersReady)
                    {
                        Debug.Log($"[{nameof(LoadingScreenController)}] Warmup done after {elapsed:0.0}s.");
                        return;
                    }

                    if ((elapsed >= maxSeconds && shadersReady) || elapsed >= Mathf.Max(maxSeconds, _shaderWarmupMaxSeconds))
                    {
                        Debug.Log($"[{nameof(LoadingScreenController)}] Warmup cap reached after {elapsed:0.0}s " +
                                  $"(steady frames {steadyFrames}/{_steadyFramesRequired}, local player ready: {playerReady}, " +
                                  $"shaders {(shaders == null ? "n/a" : shaders.Progress.ToString("P0"))}).");
                        return;
                    }
                }
            }
            finally
            {
                _view.SetProgressNote(null);
            }
        }

        private async UniTask WaitForShadersAsync(CancellationToken ct)
        {
            if (!ServiceLocator.TryResolve(out IShaderWarmupService shaders) || shaders.IsComplete) return;
            shaders.BeginAggressive(); // idempotent
            float start = Time.unscaledTime;
            while (!shaders.IsComplete && Time.unscaledTime - start < _shaderWarmupMaxSeconds)
                await UniTask.Yield(PlayerLoopTiming.Update, ct);
            Debug.Log($"[{nameof(LoadingScreenController)}] Shaders {(shaders.IsComplete ? "warmed" : "NOT warmed (cap)")} " +
                      $"after {Time.unscaledTime - start:0.0}s under the view.");
        }

        // Pulled every frame while the view is up, from the very first one (FadeToBlack), not only in the warmup step.
        private void UpdateShaderNote()
        {
            if (!_view.IsVisible) return;
            int percent = ServiceLocator.TryResolve(out IShaderWarmupService shaders) && !shaders.IsComplete
                ? Mathf.FloorToInt(shaders.Progress * 100f) : -1;
            // The view re-hides the line on every new Show: re-apply whenever the state differs from what it shows.
            if (percent == _shaderNotePercent && _view.HasProgressNote == percent >= 0) return;
            _shaderNotePercent = percent;
            _view.SetProgressNote(percent < 0 ? null : Loc.F(LoadingScreenCopy.ShaderWarmupNote, percent));
        }

        private static void BeginShaderWarmup()
        {
            if (ServiceLocator.TryResolve(out IShaderWarmupService shaders))
                shaders.BeginAggressive();
        }

        private static bool IsLocalPlayerReady()
        {
            NetworkManager nm = NetworkManager.Singleton;
            return nm == null || !nm.IsClient || nm.LocalClient?.PlayerObject != null;
        }

        private async UniTaskVoid RunForcedDisconnectSequenceAsync(CancellationToken ct)
        {
            try
            {
                // Ended explicitly by the return to the menu, never by their own timer: the black hold
                // can last an arbitrary time.
                StartDucks(_audioFadeOutDuration);

                // Camera-independent: survives the player camera despawning in NetworkManager.Shutdown().
                await _blackoutOverlay.DOFade(1f, _fadeToBlackDuration).SetUpdate(true).ToUniTask(cancellationToken: ct);
            }
            finally
            {
                ForceLoadingVfxOff();
            }
        }

        /// <summary>
        /// Single unconditional point that returns the loading camera to a safe default state — called from
        /// finally in every sequence. Idempotent.
        /// </summary>
        private void ForceLoadingVfxOff()
        {
            if (_loadingVolume != null) _loadingVolume.weight = 0f;
            SetOverlayCameraEnabled(false);
        }
    }
}
