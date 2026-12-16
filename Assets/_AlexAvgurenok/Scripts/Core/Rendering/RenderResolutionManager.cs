using Avgurenok.API;
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering.Universal;

namespace Avgurenok.Core
{
    /// <summary>
    /// Single source of truth for render resolution. Owns one RenderTexture that pixelated cameras
    /// render into, and one Overlay presenter that shows it:
    ///   game camera → RenderTexture 270p, width follows the aspect (Point) → RawImage on a Screen Space - Overlay canvas →
    ///   backbuffer. Game UI draws on top at native resolution via higher-sortingOrder canvases.
    ///
    /// INVARIANT: no separate presenter camera. An empty camera to hide the editor-only
    /// "No cameras rendering" warning cost a full second render pass per frame. The backbuffer clear
    /// it provided is replaced by the presenter's black cover (see SyncBackbufferCover).
    ///
    /// The target is fixed (RetroGrid), not a setting: the system adapts on its own to resizes, page zoom,
    /// tiny or extreme-aspect windows, a lost GPU context (WebGL) and a failed allocation (retried with backoff).
    /// </summary>
    [DefaultExecutionOrder(-9000)]
    internal class RenderResolutionManager : MonoBehaviour,
        IRenderResolutionReadService, IRenderResolutionWriteService, IInitializable
    {
        private readonly struct CameraEntry
        {
            public readonly Camera Camera;
            public readonly bool WantsPixelated;

            public CameraEntry(Camera camera, bool wantsPixelated)
            {
                Camera = camera;
                WantsPixelated = wantsPixelated;
            }
        }

        private const RenderResolutionMode ScaledMode = RenderResolutionMode.FixedHeight;
        // Fractional fit on purpose: integer-only letterboxes most browser windows.
        private const bool IntegerScaleOnly = false;
        private const float MaxRetryDelay = 15f;

        [Header("🛡️ SAFETY")]
        [SerializeField] private float _minAspect = 1.0f;
        [SerializeField] private float _maxAspect = 3.6f;
        [SerializeField] private int _maxRenderWidth = 2560;
        [SerializeField] private float _screenPollInterval = 0.25f;
        [SerializeField] private float _resizeDebounce = 0.2f;
        [SerializeField] private float _failureRetryDelay = 1f;

        [Header("🖼️ PRESENTER")]
        [SerializeField, RequiredValue] private RetroPresenter _presenterPrefab;
        [SerializeField] private Color _letterboxColor = Color.black;

        public bool IsInitialized { get; private set; }
        public bool IsActive => _current.UseRenderTexture && _renderTexture != null;
        public bool WantsPixelated => _appliedPixelated;
        public Vector2Int CurrentRenderSize => _current.RenderSize;
        public Vector2Int CurrentPresentSize => _current.PresentSize;
        public RenderTexture CurrentTarget => _renderTexture;
        public event Action<Vector2Int> OnRenderResolutionChanged;

        private RetroPresenter _presenter;
        private RenderTexture _renderTexture;
        private RenderResolutionResult _current;

        private Vector2Int _appliedScreen = new(-1, -1);
        private Vector2Int _observedScreen = new(-1, -1);
        private Vector2Int _presentedFor = new(-1, -1);
        private Vector2Int _retroUiPushedFor = new(-1, -1);
        private float _pollTimer;
        private float _debounceTimer;
        private float _retryTime;
        private bool _isFailed;
        private int _failureCount;
        private bool _isDirty = true;
        private bool _appliedPixelated;

        private readonly List<CameraEntry> _cameras = new();

        // Reused buffer for Camera.GetAllCameras so polling doesn't allocate (Camera.allCameras does).
        private Camera[] _cameraScan = new Camera[8];

        public void Initialize()
        {
            if (IsInitialized) return;
            IsInitialized = true;

            _presenter = Instantiate(_presenterPrefab, transform);
            _presenter.SetLetterboxColor(_letterboxColor);
            _presenter.Hide();

            _observedScreen = ScreenSize();
            _retroUiPushedFor = _observedScreen;
            RetroUIGlobals.Push(_observedScreen); // before the first canvas rebuild: RetroCellQuad margins read it
            Apply(_observedScreen);
        }

        private void Update()
        {
            if (!IsInitialized) return;

            // Every frame, not per poll: a camera can vanish between polls and leave garbage in the backbuffer.
            SyncBackbufferCover();

            // Every frame too: a resize must not show the old frame size for a poll + debounce.
            Vector2Int now = ScreenSize();
            if (now != _presentedFor && now.x > 1 && now.y > 1) RefitPresentation(now);
            if (now != _retroUiPushedFor) { _retroUiPushedFor = now; RetroUIGlobals.Push(now); }

            _pollTimer -= Time.unscaledDeltaTime;
            if (_pollTimer > 0f) return;
            _pollTimer = _screenPollInterval;

            if (_isFailed)
            {
                if (Time.unscaledTime < _retryTime) return;
                _isFailed = false;
                _isDirty = true;
            }

            Vector2Int screen = ScreenSize();
            if (screen.x <= 1 || screen.y <= 1) return;

            // WebGL context loss / device reset drops RT contents and storage: rebuild at once.
            if (_current.UseRenderTexture && (_renderTexture == null || !_renderTexture.IsCreated()))
            {
                Debug.LogWarning("[RenderResolution] Pixel target was lost (GPU context reset?), recreating.");
                ReleaseTexture(ref _renderTexture);
                Apply(screen);
                return;
            }

            if (ShouldRenderPixelated() != _appliedPixelated)
            {
                Apply(screen);
                return;
            }

            if (screen != _observedScreen)
            {
                _observedScreen = screen;
                _debounceTimer = _resizeDebounce;
                return;
            }

            if (_debounceTimer > 0f)
            {
                _debounceTimer -= _screenPollInterval;
                if (_debounceTimer > 0f) return;
            }

            if (!_isDirty && screen == _appliedScreen) return;
            Apply(screen);
        }

        private void OnDestroy()
        {
            RetroUIGlobals.Clear();
            UnbindAllCameras();
            ReleaseTexture(ref _renderTexture);
        }

        public void RegisterCamera(Camera camera, bool renderPixelated)
        {
            if (camera == null) return;

            RemoveEntry(camera);
            _cameras.Add(new CameraEntry(camera, renderPixelated));
            WarnAboutRaycastHazards(camera, renderPixelated);
            Refresh();
        }

        public void UnregisterCamera(Camera camera)
        {
            if (camera != null && camera.targetTexture == _renderTexture)
                camera.targetTexture = null;

            RemoveEntry(camera);
            Refresh();
        }

        public void Refresh()
        {
            _isDirty = true;
            _isFailed = false;
            if (!IsInitialized) return; // applied in Initialize
            Apply(ScreenSize());
        }

        public Vector2 ScreenToRenderPoint(Vector2 screenPoint)
        {
            if (!IsActive) return screenPoint;

            Vector2 screen = ScreenSize();
            Vector2 present = _current.PresentSize;
            if (present.x <= 0f || present.y <= 0f) return screenPoint;

            Vector2 origin = (screen - present) * 0.5f;
            Vector2 local = screenPoint - origin;
            return new Vector2(
                local.x / present.x * _current.RenderSize.x,
                local.y / present.y * _current.RenderSize.y);
        }

        private void Apply(Vector2Int screen)
        {
            if (screen.x <= 1 || screen.y <= 1) return;

            _isDirty = false;
            _appliedScreen = screen;
            _presentedFor = screen;
            _appliedPixelated = ShouldRenderPixelated();

            RenderResolutionMode mode = _appliedPixelated ? ScaledMode : RenderResolutionMode.Native;
            var request = new RenderResolutionRequest(screen, mode, RetroGrid.Height, RetroGrid.Width,
                IntegerScaleOnly, _minAspect, _maxAspect, _maxRenderWidth);
            RenderResolutionResult result = RenderResolutionCalculator.Evaluate(in request);

            if (!result.UseRenderTexture) { GoNative(result); return; }

            if (!EnsureRenderTexture(result.RenderSize))
            {
                // Native meanwhile (costly but visible); retry soon with backoff, the GPU is often just busy.
                _isFailed = true;
                _failureCount++;
                _retryTime = Time.unscaledTime + Mathf.Min(MaxRetryDelay, _failureRetryDelay * (1 << Mathf.Min(_failureCount - 1, 4)));
                GoNative(RenderResolutionResult.Native(screen, "RenderTexture allocation failed"));
                return;
            }
            _failureCount = 0;

            Vector2Int previousSize = _current.RenderSize;
            _current = result;
            BindAllCameras(_renderTexture);
            _presenter.Show(_renderTexture, result.PresentSize);

            if (previousSize != result.RenderSize) OnRenderResolutionChanged?.Invoke(result.RenderSize);
        }

        /// <summary>
        /// Resize in progress (window drag, browser fullscreen, page zoom): stretch the current target to the
        /// new screen at once. Only the RenderTexture rebuild waits for the debounce; without this the frame
        /// sat at its old pixel size, small in a black field or cropped, until the size settled.
        /// </summary>
        private void RefitPresentation(Vector2Int screen)
        {
            _presentedFor = screen;
            if (!_current.UseRenderTexture || _renderTexture == null) return;

            Vector2Int present = RenderResolutionCalculator.CalculatePresentSize(screen, _current.RenderSize, IntegerScaleOnly);
            _current = RenderResolutionResult.Scaled(_current.RenderSize, present, _current.Reason);
            _presenter.Show(_renderTexture, present);
        }

        private void GoNative(RenderResolutionResult result)
        {
            bool wasActive = _current.UseRenderTexture;
            Vector2Int previousSize = _current.RenderSize;

            _current = result;
            UnbindAllCameras();
            _presenter?.Hide();
            SyncBackbufferCover();
            ReleaseTexture(ref _renderTexture);

            if (wasActive || previousSize != result.RenderSize) OnRenderResolutionChanged?.Invoke(result.RenderSize);
        }

        private bool EnsureRenderTexture(Vector2Int size)
        {
            if (_renderTexture != null && _renderTexture.IsCreated()
                && _renderTexture.width == size.x && _renderTexture.height == size.y)
                return true;

            RenderTexture created = TryCreateRenderTexture(size);
            if (created == null) return false;

            RenderTexture old = _renderTexture;
            _renderTexture = created;

            // Order matters: rebind consumers to the new RT before releasing the old one.
            BindAllCameras(_renderTexture);
            _presenter.SetTexture(_renderTexture);
            ReleaseTexture(ref old);
            return true;
        }

        // A camera with targetTexture makes URP build its whole intermediate buffer from this RT's
        // descriptor, so an 8-bit RT silently disables HDR for the frame (bright lights clip, fog and
        // glass composite over clipped values). The RT must use the HDR format URP would pick itself:
        // pixel mode must differ from Native ONLY in resolution.
        private static RenderTexture TryCreateRenderTexture(Vector2Int size)
        {
            foreach (GraphicsFormat format in ColorFormatCandidates())
            {
                if (!SystemInfo.IsFormatSupported(format, GraphicsFormatUsage.Render)) continue;

                try
                {
                    var descriptor = new RenderTextureDescriptor(size.x, size.y, format, 24)
                    {
                        msaaSamples = 1,
                        useMipMap = false,
                        autoGenerateMips = false,
                        volumeDepth = 1
                    };

                    var texture = new RenderTexture(descriptor)
                    {
                        name = $"IRONMAW_RetroTarget_{size.x}x{size.y}",
                        filterMode = FilterMode.Point,
                        wrapMode = TextureWrapMode.Clamp,
                        anisoLevel = 0
                    };

                    if (texture.Create())
                    {
                        WarnIfHdrLost(format);
                        return texture;
                    }
                    Destroy(texture);
                }
                catch (Exception exception)
                {
                    Debug.LogWarning($"[RenderResolution] Failed with {format}: {exception.Message}");
                }
            }

            Debug.LogError($"[RenderResolution] Could not allocate {size.x}x{size.y}. Falling back to native.");
            return null;
        }

        // HDR formats in URP's own order (HDRColorBufferPrecision), then LDR fallbacks for GPUs
        // that can't render to float (WebGL2 without EXT_color_buffer_float).
        private static IEnumerable<GraphicsFormat> ColorFormatCandidates()
        {
            if (PipelineWantsHdr(out bool prefer64Bits))
            {
                if (!prefer64Bits) yield return GraphicsFormat.B10G11R11_UFloatPack32;
                yield return GraphicsFormat.R16G16B16A16_SFloat;
                if (prefer64Bits) yield return GraphicsFormat.B10G11R11_UFloatPack32;
            }

            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            yield return linear ? GraphicsFormat.R8G8B8A8_SRGB : GraphicsFormat.R8G8B8A8_UNorm;
            yield return GraphicsFormat.R5G6B5_UNormPack16;
        }

        private static bool PipelineWantsHdr(out bool prefer64Bits)
        {
            UniversalRenderPipelineAsset pipeline = UniversalRenderPipeline.asset;
            prefer64Bits = pipeline != null && pipeline.hdrColorBufferPrecision == HDRColorBufferPrecision._64Bits;
            return pipeline != null && pipeline.supportsHDR;
        }

        private static void WarnIfHdrLost(GraphicsFormat format)
        {
            if (!DevBuild.IsEnabled || !PipelineWantsHdr(out _) || GraphicsFormatUtility.IsHDRFormat(format)) return;
            Debug.LogWarning($"[RenderResolution] Pipeline is HDR but the pixel target fell back to {format}. " +
                             "The whole frame renders LDR in pixel mode: bright lights clip and bleed through fog.");
        }

        // Cameras that didn't ask for pixelation always render straight to the display.
        private void BindAllCameras(RenderTexture target)
        {
            for (int i = _cameras.Count - 1; i >= 0; i--)
            {
                CameraEntry entry = _cameras[i];
                if (entry.Camera == null) { _cameras.RemoveAt(i); continue; }
                entry.Camera.targetTexture = entry.WantsPixelated ? target : null;
            }
        }

        private void UnbindAllCameras() => BindAllCameras(null);

        private static void ReleaseTexture(ref RenderTexture texture)
        {
            if (texture == null) return;
            texture.Release();
            Destroy(texture);
            texture = null;
        }

        private static Vector2Int ScreenSize() => new(Screen.width, Screen.height);

        // Covers the screen ourselves when no camera renders to Display 1 (pixel mode, or scene
        // transitions between cameras): without a camera Unity doesn't clear the backbuffer.
        private void SyncBackbufferCover()
        {
            if (_presenter == null) return;
            if (_current.UseRenderTexture) return; // in pixel mode Show() owns the cover

            _presenter.SetBackbufferCover(!AnyCameraRendersToDisplay());
        }

        private bool AnyCameraRendersToDisplay()
        {
            int count = Camera.allCamerasCount;
            if (count <= 0) return false;
            if (_cameraScan.Length < count) _cameraScan = new Camera[Mathf.NextPowerOfTwo(count)];

            // GetAllCameras returns only enabled cameras.
            Camera.GetAllCameras(_cameraScan);
            for (int i = 0; i < count; i++)
            {
                Camera camera = _cameraScan[i];
                if (camera == null) continue;
                if (camera.targetTexture != null) continue;
                if (camera.targetDisplay != 0) continue;
                return true;
            }
            return false;
        }

        // targetTexture breaks the camera pixelRect, so GraphicRaycaster/PhysicsRaycaster drop the
        // cursor outside the RT. Catch it before playtesting.
        private static void WarnAboutRaycastHazards(Camera camera, bool renderPixelated)
        {
            if (!DevBuild.IsEnabled || !renderPixelated) return;

            if (camera.GetComponent<UnityEngine.EventSystems.PhysicsRaycaster>() != null)
                Debug.LogWarning($"[RenderResolution] '{camera.name}' has a PhysicsRaycaster and renders " +
                                 "into a RenderTexture. Mouse picking will be offset.", camera);

            Canvas[] canvases = FindObjectsByType<Canvas>(FindObjectsInactive.Include);
            foreach (Canvas canvas in canvases)
            {
                if (canvas.renderMode == RenderMode.ScreenSpaceOverlay) continue;
                if (canvas.worldCamera != camera) continue;
                // Display-only canvases (the HUD) never raycast.
                if (!canvas.TryGetComponent(out UnityEngine.UI.GraphicRaycaster _)) continue;
                Debug.LogWarning($"[RenderResolution] Canvas '{canvas.name}' renders through pixelated camera " +
                                 $"'{camera.name}'. Its raycasts will be dead.", canvas);
            }
        }

        private void RemoveEntry(Camera camera)
        {
            for (int i = _cameras.Count - 1; i >= 0; i--)
            {
                if (_cameras[i].Camera == null || _cameras[i].Camera == camera)
                    _cameras.RemoveAt(i);
            }
        }

        // Only actively rendering cameras vote; a spawned but disabled player camera must not enable the presenter.
        private bool ShouldRenderPixelated()
        {
            for (int i = _cameras.Count - 1; i >= 0; i--)
            {
                Camera camera = _cameras[i].Camera;
                if (camera == null || !camera.isActiveAndEnabled) continue;
                return _cameras[i].WantsPixelated;
            }
            return false;
        }
    }
}