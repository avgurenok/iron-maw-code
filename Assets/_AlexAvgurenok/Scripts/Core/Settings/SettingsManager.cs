using Avgurenok.API;
using Cysharp.Threading.Tasks;
using DG.Tweening;
using System;
using System.Threading;
using UnityEngine;
using System.Runtime.CompilerServices;

namespace Avgurenok.Core
{
    internal class SettingsManager : MonoBehaviour, ISettingsReadService, ISettingsWriteService, IInitializable
    {
        private SettingsData _currentSettings;

        [Header("🧾 DIAGNOSTICS")]
        [Tooltip("Logs one block after every settings apply. Keep it on: it costs almost nothing and saves hours of debugging.")]
        [SerializeField] private bool _logAppliedSettings = true;

        [Tooltip("Appends the full call stack. Only for tracking down who called Apply; not needed in release.")]
        [SerializeField] private bool _logCallStack = false;

        [SerializeField, RequiredValue] private SettingsDefaultsSO _defaults;
        [SerializeField] private int _minFPS = 30;
        public int MinFPS => _minFPS;
        [SerializeField] private int _maxFPS = 360;
        public int MaxFPS => _maxFPS;
        public SettingsData CurrentSettings => _currentSettings;
        public SettingsData DefaultSettings { get; private set; }

        private IInputWriteService InputCommand => _lazyInputCommand.Value;
        private readonly Lazy<IInputWriteService> _lazyInputCommand = new(() => ServiceLocator.Resolve<IInputWriteService>());
        private IAudioWriteService AudioCommand => _lazyAudioCommand.Value;
        private readonly Lazy<IAudioWriteService> _lazyAudioCommand = new(() => ServiceLocator.Resolve<IAudioWriteService>());

        public bool IsInitialized { get; private set; } = false;

        private Tween _volumeTween;
        private float _volumeTransitionDuration = 3f;
        private bool _isFirstInitialization = true;

        private const string SettingsKey = "Settings";
        private const string BootGuardKey = "Settings_ApplyInProgress";

        // Lives in the defaults asset next to the values it guards, so it's hard to forget to bump.
        private int CurrentSettingsVersion => _defaults.SettingsVersion;

        private int _applyCounter;
        private CancellationTokenSource _reportCts;

        public void Initialize()
        {
            if (IsInitialized) return;
            IsInitialized = true;

            DefaultSettings = _defaults.GetCopy();
            LoadSettings();
            ApplyCurrentSettings(InputCommand, AudioCommand);
            _isFirstInitialization = false;
        }

        private void OnDestroy()
        {
            // A clean OnDestroy means we survived the mode change; crashes never get here, which is what the boot guard relies on.
            if (PlayerPrefs.GetInt(BootGuardKey, 0) == 1)
            {
                PlayerPrefs.DeleteKey(BootGuardKey);
                PlayerPrefs.Save();
            }

            if (_volumeTween == null) return;
            if (_volumeTween.IsActive()) _volumeTween.Kill(complete: true);

            _reportCts?.Cancel();
            _reportCts?.Dispose();
        }

        public void LoadSettings()
        {
            // The previous launch died while applying settings; don't repeat it.
            if (PlayerPrefs.GetInt(BootGuardKey, 0) == 1)
            {
                Debug.LogWarning("[Settings] Previous launch failed while applying display settings — resetting to defaults.");
                PlayerPrefs.DeleteKey(BootGuardKey);
                ResetToDefaults();
                SaveCurrentSettings();
                return;
            }

            if (!PlayerPrefs.HasKey(SettingsKey)) { ResetToDefaults(); return; }

            if (!TryDeserialize(PlayerPrefs.GetString(SettingsKey), out SettingsData loaded))
            {
                ResetToDefaults();
                SaveCurrentSettings();
                return;
            }

            // Lower = old schema with fields deserialized as zeros; higher = player rolled back to an older build.
            if (loaded.SettingsVersion != CurrentSettingsVersion)
            {
                Debug.Log($"[Settings] Version changed ({loaded.SettingsVersion} -> {CurrentSettingsVersion}) — resetting to defaults.");
                ResetToDefaults();
                SaveCurrentSettings();
                return;
            }

            _currentSettings = loaded;
            SanitizeLoadedResolution();
        }

        public void UploadSettings(in SettingsData settings) => _currentSettings = settings;

        public void ApplyCurrentSettings(
            IInputWriteService input,
            IAudioWriteService audio,
            [CallerMemberName] string callerMember = "",
            [CallerFilePath] string callerFile = "",
            [CallerLineNumber] int callerLine = 0)
        {
            var context = new SettingsApplyContext(
                ++_applyCounter, callerMember, callerFile, callerLine,
                _isFirstInitialization, Time.realtimeSinceStartup);

            ApplyScreenResolutionIfChanged();
            ApplyFrameRatePolicy();

            input.SetMouseSensitivity(_currentSettings.MouseSensitivity);
            ApplyAudio(audio);

            ReportApply(context);
        }

        public void SaveCurrentSettings()
        {
            _currentSettings.SettingsVersion = CurrentSettingsVersion;
            PlayerPrefs.SetString(SettingsKey, JsonUtility.ToJson(_currentSettings));
            PlayerPrefs.Save();
        }

        // Fresh copy: native resolution may have changed since Initialize (monitor swap at runtime).
        public void ResetToDefaults()
        {
            DefaultSettings = _defaults.GetCopy();
            _currentSettings = DefaultSettings;
            Debug.Log("[Settings] Reset to defaults.");
        }

        private void ReturnMasterVolume(IAudioWriteService audio, float from, float to, float duration)
        {
            _volumeTween?.Kill();
            _volumeTween = DOTween.To(
                    () => from,
                    value => audio.SetMixerVolumeNormalized_from_0_to_1_ToDb(value, MixerParameter.MasterVolume),
                    to,
                    duration)
                .SetEase(Ease.Linear);
        }

        // Only change the window mode if it differs; otherwise we get a needless swapchain reset and a glitch frame.
        private void ApplyScreenResolutionIfChanged()
        {
            if (DisplayResolutionValidator.BrowserOwnsWindow)
            {
                SyncDisplayFromBrowser();
                return;
            }

            Vector2Int target = DisplayResolutionValidator.Sanitize(
                _currentSettings.ResolutionWidth, _currentSettings.ResolutionHeight, _currentSettings.ScreenMode);

            _currentSettings.ResolutionWidth = target.x;
            _currentSettings.ResolutionHeight = target.y;

            bool sameMode = Screen.fullScreenMode == _currentSettings.ScreenMode;
            bool sameSize = Screen.width == target.x && Screen.height == target.y;
            if (sameMode && sameSize) return;

            PlayerPrefs.SetInt(BootGuardKey, 1);
            PlayerPrefs.Save();

            Screen.SetResolution(target.x, target.y, _currentSettings.ScreenMode);
            ClearBootGuardWhenStableAsync(target, _currentSettings.ScreenMode).Forget();
        }

        // Wait for the mode to actually apply, not N frames: exclusive fullscreen can take the driver seconds.
        private async UniTaskVoid ClearBootGuardWhenStableAsync(Vector2Int target, FullScreenMode mode)
        {
            try
            {
                float deadline = Time.realtimeSinceStartup + 5f;

                while (Time.realtimeSinceStartup < deadline)
                {
                    await UniTask.Yield(PlayerLoopTiming.Update, destroyCancellationToken);

                    bool applied = Screen.fullScreenMode == mode
                                && Screen.width == target.x && Screen.height == target.y;
                    if (applied) break;
                }

                // A few more live frames: applied doesn't yet mean rendered.
                await UniTask.DelayFrame(10, cancellationToken: destroyCancellationToken);

                PlayerPrefs.DeleteKey(BootGuardKey);
                PlayerPrefs.Save();
            }
            catch (OperationCanceledException)
            {
                // Destroyed; OnDestroy clears the flag.
            }
        }

        // Settings survive a monitor swap, so the saved resolution may be impossible on this display.
        private void SanitizeLoadedResolution()
        {
            if (DisplayResolutionValidator.BrowserOwnsWindow)
            {
                SyncDisplayFromBrowser();
                return;
            }

            Vector2Int safe = DisplayResolutionValidator.Sanitize(
                _currentSettings.ResolutionWidth, _currentSettings.ResolutionHeight, _currentSettings.ScreenMode);

            if (safe.x == _currentSettings.ResolutionWidth && safe.y == _currentSettings.ResolutionHeight) return;

#if !UNITY_EDITOR
            // Editor Play Mode routinely reuses a saved resolution from another monitor; warn only in builds.
            Debug.LogWarning($"Saved resolution {_currentSettings.ResolutionWidth}x{_currentSettings.ResolutionHeight} " +
                             $"is not valid on this display — using {safe.x}x{safe.y}.");
#endif
            _currentSettings.ResolutionWidth = safe.x;
            _currentSettings.ResolutionHeight = safe.y;
        }

        // Web: record what the page gave us, so saved settings, the apply report and the revert guard all agree with it.
        private void SyncDisplayFromBrowser()
        {
            _currentSettings.ScreenMode = Screen.fullScreenMode;
            _currentSettings.ResolutionWidth = Screen.width;
            _currentSettings.ResolutionHeight = Screen.height;
        }

        // VSync and target FPS are mutually exclusive modes: targetFrameRate isn't ignored under VSync
        // everywhere (Editor Game View), so leaving it set makes the editor diverge from builds.
        private void ApplyFrameRatePolicy()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            // Browser frames are paced by requestAnimationFrame (= vsync); any targetFrameRate > 0
            // switches to setTimeout with worse timing and a console warning.
            Application.targetFrameRate = -1;
#else
            if (_currentSettings.VSync)
            {
                QualitySettings.vSyncCount = 1;
                Application.targetFrameRate = -1;
                return;
            }

            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = _currentSettings.TargetFrameRate > 0
                ? _currentSettings.TargetFrameRate
                : -1;
#endif
        }

        // A PlayerPrefs write cut off by power loss yields broken JSON; uncaught it would throw in Initialize.
        private static bool TryDeserialize(string json, out SettingsData result)
        {
            result = default;
            if (string.IsNullOrWhiteSpace(json)) return false;

            try
            {
                result = JsonUtility.FromJson<SettingsData>(json);
                return true;
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[Settings] Stored settings are corrupted, falling back to defaults: {exception.Message}");
                return false;
            }
        }

        // Separate method so the early return doesn't skip the report in ApplyCurrentSettings.
        private void ApplyAudio(IAudioWriteService audio)
        {
            if (_volumeTween is { } tween && tween.IsActive()) tween.Kill(complete: true);

            // Not part of the master fade-in: Master already silences everything on first init.
            audio.SetMixerVolumeNormalized_from_0_to_1_ToDb(_currentSettings.MusicVolume, MixerParameter.MusicVolume);

            if (_isFirstInitialization)
            {
                audio.SetMixerVolumeNormalized_from_0_to_1_ToDb(0f, MixerParameter.MasterVolume);
                ReturnMasterVolume(audio, 0f, _currentSettings.MasterVolume, _volumeTransitionDuration);
                return;
            }

            audio.SetMixerVolumeNormalized_from_0_to_1_ToDb(_currentSettings.MasterVolume, MixerParameter.MasterVolume);
        }

        private void ReportApply(SettingsApplyContext context)
        {
            if (!_logAppliedSettings) return;

            _reportCts?.Cancel();
            _reportCts?.Dispose();
            _reportCts = CancellationTokenSource.CreateLinkedTokenSource(destroyCancellationToken);

            LogAppliedSettingsAsync(context, _reportCts.Token).Forget();
        }

        // Deferred: Screen.width/fullScreenMode update at frame end and exclusive fullscreen takes
        // seconds, so a synchronous log would show the previous state.
        private async UniTaskVoid LogAppliedSettingsAsync(SettingsApplyContext context, CancellationToken token)
        {
            try
            {
                float deadline = Time.realtimeSinceStartup + 5f;
                Vector2Int expected = new(_currentSettings.ResolutionWidth, _currentSettings.ResolutionHeight);

                // Web: no resolution was applied, so there is nothing to wait for.
                while (!DisplayResolutionValidator.BrowserOwnsWindow && Time.realtimeSinceStartup < deadline)
                {
                    await UniTask.Yield(PlayerLoopTiming.Update, token);

                    bool settled = Screen.fullScreenMode == _currentSettings.ScreenMode
                                && Screen.width == expected.x && Screen.height == expected.y;
                    if (settled) break;
                }

                await UniTask.DelayFrame(2, cancellationToken: token);

                // The page may have relaid the canvas since the apply; report (and keep) what it is now.
                if (DisplayResolutionValidator.BrowserOwnsWindow) SyncDisplayFromBrowser();

                string report = SettingsApplyReport.Build(in _currentSettings, in context, out bool hasMismatch);
                if (_logCallStack) report += $"\nCALL STACK:\n{System.Environment.StackTrace}";

                if (hasMismatch) Debug.LogWarning(report, this);
                else Debug.Log(report, this);
            }
            catch (OperationCanceledException)
            {
                // A newer apply superseded this one and will print its own report.
            }
        }
    }
}