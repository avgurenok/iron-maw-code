using Avgurenok.API;
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Owner side of the ghost's spectate mode (U): the local camera sits behind a living contributor's eyes, A/D switch
    /// between the living. The pose and the screen grade come from the target's <see cref="PlayerSpectateView"/> (relative
    /// to its root, smoothed here); the audio listener rides on the camera, so world sounds follow too. The target's body is
    /// drawn as shadows only, the way its owner sees it; what it holds hangs from its eye pivot and stays visible.
    /// Created by PlayerGhost on entering the mode, destroyed on leaving; the ghost's own body waits where it was.
    /// </summary>
    [DefaultExecutionOrder(10000)] // after remote roots, train carry and the camera controller have moved this frame
    public class GhostSpectator : MonoBehaviour, IGhostVolumeEffectSource
    {
        private const float SwitchPressThreshold = 0.5f;
        private const float SwitchReleaseThreshold = 0.2f;
        private const float BodyRescanSeconds = 0.25f;
        private const float FallbackEyeHeight = 1.6f;
        private const int NameMaxLength = 12;

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private readonly Lazy<IInputReadService> _input = new(() => ServiceLocator.Resolve<IInputReadService>());

        private PlayerComponentsContainer _self;
        private PlayerCameraController _view;
        private GlobalVolumeCompositor _compositor;
        private GhostSpectateCaption _caption;
        private PaperFontSO _font;
        private float _poseSharpness;
        private float _gradingSharpness;
        private Action _onNobodyLeft;

        private PlayerComponentsContainer _target;
        private Vector3 _localPosition;
        private Quaternion _localRotation = Quaternion.identity;
        private float _fov;
        private VolumeGrading _grading = VolumeGrading.Neutral;
        private bool _snap = true;
        private bool _switchArmed = true;
        private string _captionText;

        private readonly SpectateBodyHider _hider = new();
        private float _nextBodyScanAt;
        private readonly List<PlayerComponentsContainer> _living = new();

        /// <summary>The contributor being watched (null only for the frame the mode ends).</summary>
        public PlayerComponentsContainer Target => _target;

        /// <summary>The watched contributor changed (local machine; null when the mode ends).</summary>
        public event Action<PlayerComponentsContainer> TargetChanged;

        public static GhostSpectator Create(PlayerComponentsContainer self, PlayerComponentsContainer firstTarget, PaperFontSO font,
            Color captionInk, Color captionShadow, float poseSharpness, float gradingSharpness, Action onNobodyLeft)
        {
            var go = new GameObject("[GhostSpectator]");
            var spectator = go.AddComponent<GhostSpectator>();
            spectator._self = self;
            spectator._view = self.CameraController;
            spectator._font = font;
            spectator._poseSharpness = poseSharpness;
            spectator._gradingSharpness = gradingSharpness;
            spectator._onNobodyLeft = onNobodyLeft;

            spectator._compositor = self.GetComponentInChildren<GlobalVolumeCompositor>(true);
            if (spectator._compositor != null) spectator._compositor.Register(spectator);
            else Debug.LogError($"[{nameof(GhostSpectator)}] No GlobalVolumeCompositor on the player: the watched grade is lost.", self);

            if (spectator._view != null)
            {
                spectator._view.ExternallyDriven = true;
                if (font != null)
                    spectator._caption = ContributorNotice.Create<GhostSpectateCaption>(spectator._view.Camera, font, captionInk, captionShadow, 0f, 0.2f, 0.2f, HudOrder.GhostCaption);
            }
            spectator.SetTarget(firstTarget);
            return spectator;
        }

        /// <summary>Ends the mode at once (camera, grade, body, announcement), then removes the object. Idempotent.</summary>
        public void Stop()
        {
            if (_stopped) return;
            Cleanup();
            Destroy(gameObject);
        }

        private bool _stopped;

        private void OnDestroy() => Cleanup();

        private void Cleanup()
        {
            if (_stopped) return;
            _stopped = true;
            _hider.Restore();
            if (_compositor != null) _compositor.Unregister(this);
            if (_caption != null) Destroy(_caption.gameObject);
            if (_view != null) _view.ExternallyDriven = false;
            if (_self != null && _self.SpectateView != null) _self.SpectateView.Owner_SetWatched(PlayerSpectateView.NobodyWatched);
        }

        // ─── Targets ──────────────────────────────────────────────────────────

        /// <summary>The living contributors other than the local one, in a stable order (client id).</summary>
        public static void CollectLiving(IRuntimeRegistry registry, PlayerComponentsContainer self, List<PlayerComponentsContainer> into)
        {
            into.Clear();
            foreach (PlayerComponentsContainer player in registry.GetAll<PlayerComponentsContainer>())
                if (IsWatchable(player) && player != self) into.Add(player);
            into.Sort((a, b) => a.Health.OwnerClientId.CompareTo(b.Health.OwnerClientId));
        }

        private static bool IsWatchable(PlayerComponentsContainer player) =>
            player != null && player.Health != null && player.Health.IsSpawned && !player.Health.IsDead;

        private void SetTarget(PlayerComponentsContainer target)
        {
            if (_target == target) return;
            _hider.Restore();
            _target = target;
            _snap = true;
            _nextBodyScanAt = 0f;
            _captionText = null;
            if (_self.SpectateView != null)
                _self.SpectateView.Owner_SetWatched(target != null ? target.Health.OwnerClientId : PlayerSpectateView.NobodyWatched);
            TargetChanged?.Invoke(target);
        }

        private void Step(int direction)
        {
            CollectLiving(_registry.Value, _self, _living);
            if (_living.Count == 0) return;
            int index = _living.IndexOf(_target);
            index = index < 0 ? 0 : (index + direction + _living.Count) % _living.Count;
            SetTarget(_living[index]);
        }

        // ─── Frame ────────────────────────────────────────────────────────────

        private void LateUpdate()
        {
            if (_stopped || _self == null || _view == null) return;

            if (!IsWatchable(_target))
            {
                Step(+1);
                if (!IsWatchable(_target))
                {
                    SetTarget(null);
                    _onNobodyLeft?.Invoke();
                    return;
                }
            }

            TickSwitchInput();
            TickPose(Time.unscaledDeltaTime);
            TickBody();
            TickCaption();
        }

        private void TickSwitchInput()
        {
            float x = _input.Value.PlayerMoveValue.x;
            if (Mathf.Abs(x) < SwitchReleaseThreshold) _switchArmed = true;
            if (!_switchArmed || Mathf.Abs(x) < SwitchPressThreshold) return;
            _switchArmed = false;
            Step(x > 0f ? +1 : -1);
        }

        private void TickPose(float dt)
        {
            PlayerSpectateView source = _target.SpectateView;
            SpectateViewPose pose = source != null ? source.Pose : default;
            Vector3 position = pose.IsValid ? pose.LocalPosition : Vector3.up * FallbackEyeHeight;
            Quaternion rotation = pose.IsValid ? pose.LocalRotation : Quaternion.identity;
            float fov = pose.IsValid ? pose.HorizontalFov : _view.HorizontalFov;
            VolumeGrading grading = source != null ? source.Grading : VolumeGrading.Neutral;

            if (_snap)
            {
                _snap = false;
                _localPosition = position;
                _localRotation = rotation;
                _fov = fov;
                _grading = grading;
            }
            else
            {
                float k = 1f - Mathf.Exp(-_poseSharpness * dt);
                _localPosition = Vector3.Lerp(_localPosition, position, k);
                _localRotation = Quaternion.Slerp(_localRotation, rotation, k);
                _fov = Mathf.Lerp(_fov, fov, k);
                _grading = VolumeGrading.Lerp(_grading, grading, 1f - Mathf.Exp(-_gradingSharpness * dt));
            }

            Transform root = _target.Root;
            _view.Owner_ApplyExternalView(root.TransformPoint(_localPosition), root.rotation * _localRotation, _fov);
        }

        // Items swap in and out of the hand while we watch: rescan now and then.
        private void TickBody()
        {
            if (Time.unscaledTime < _nextBodyScanAt) return;
            _nextBodyScanAt = Time.unscaledTime + BodyRescanSeconds;
            Transform eye = _target.CameraController != null ? _target.CameraController.CameraRoot : null;
            _hider.Hide(_target.Root, eye);
        }

        private void TickCaption()
        {
            // The note desk covers the screen: the line fades out under it instead of peeking through.
            if (_caption == null || (_self.Ghost != null && _self.Ghost.IsWritingNote)) return;
            // Always the keys, even with one contributor to watch: the line teaches them. No words, nothing to translate.
            if (_captionText == null) _captionText = $"A  <  {NameOf(_target)}  >  D";
            _caption.Show(_captionText);
        }

        private string NameOf(PlayerComponentsContainer player)
        {
            string name = null;
            if (_registry.Value.TryGetFirst(out IPlayerRegistry players) && players.TryResolve(player.LobbyPlayerId ?? "", out PlayerInfo info))
                name = info.Nickname.ToString();
            if (string.IsNullOrWhiteSpace(name)) name = Loc.F("CONTRIBUTOR {0}", player.Health.OwnerClientId);

            name = name.Trim().ToUpperInvariant();
            if (name.Length > NameMaxLength) name = name.Substring(0, NameMaxLength);
            if (_font == null) return name;
            var chars = name.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
                if (chars[i] != ' ' && !_font.Has(chars[i])) chars[i] = '?';
            return new string(chars);
        }

        // ─── Watched screen grade (IGhostVolumeEffectSource) ──────────────────

        public float ExposureEvDelta => _grading.Exposure;
        public float LensDistortionDelta => _grading.LensDistortion;
        public float TemperatureDelta => _grading.Temperature;
        public float TintDelta => _grading.Tint;
        public float SaturationDelta => _grading.Saturation;
        public float ContrastDelta => _grading.Contrast;
        public float FogAttenuationMultiplier => Mathf.Max(0.05f, _grading.FogAttenuation);
        public float VignetteIntensity => _grading.VignetteIntensity;
        public Color VignetteColor => _grading.VignetteColor;
    }

    /// <summary>
    /// Draws a watched body as shadows only (like its owner sees it), except what hangs from the eye pivot (held items).
    /// Remembers every renderer it touched and puts each back as it was.
    /// </summary>
    internal sealed class SpectateBodyHider
    {
        // A renderer that cast no shadow is switched off instead: ShadowsOnly would give it one.
        private readonly Dictionary<Renderer, (ShadowCastingMode mode, bool forcedOff)> _changed = new();
        private readonly List<Renderer> _scratch = new();
        private readonly List<Renderer> _gone = new();

        public void Hide(Transform root, Transform keepUnder)
        {
            root.GetComponentsInChildren(true, _scratch);
            // An item dropped since the last scan is no longer under the root: give it its shadows back.
            _gone.Clear();
            foreach (var pair in _changed)
                if (pair.Key == null || !pair.Key.transform.IsChildOf(root) || (keepUnder != null && pair.Key.transform.IsChildOf(keepUnder)))
                    _gone.Add(pair.Key);
            foreach (Renderer r in _gone)
            {
                Put(r, _changed[r]);
                _changed.Remove(r);
            }

            foreach (Renderer r in _scratch)
            {
                if (r == null || _changed.ContainsKey(r)) continue;
                if (keepUnder != null && r.transform.IsChildOf(keepUnder)) continue;
                if (r.shadowCastingMode == ShadowCastingMode.ShadowsOnly || r.forceRenderingOff) continue;
                _changed[r] = (r.shadowCastingMode, r.shadowCastingMode == ShadowCastingMode.Off);
                if (r.shadowCastingMode == ShadowCastingMode.Off) r.forceRenderingOff = true;
                else r.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
            }
        }

        public void Restore()
        {
            foreach (var pair in _changed) Put(pair.Key, pair.Value);
            _changed.Clear();
        }

        private static void Put(Renderer r, (ShadowCastingMode mode, bool forcedOff) was)
        {
            if (r == null) return;
            if (was.forcedOff) r.forceRenderingOff = false;
            else r.shadowCastingMode = was.mode;
        }
    }
}
