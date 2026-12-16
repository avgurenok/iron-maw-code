using Avgurenok.API;
using System.Collections.Generic;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// One-time, purely local scare: the first moment the player has the walking Persecutor entirely in clear view,
    /// the camera is taken over, turns smoothly onto it and zooms in while a typewriter warning appears
    /// ("DO NOT LET IT REACH THE TRAIN."), then control is given back and the view eases to where it was.
    /// On the train the body is also held still; off the train WASD and jumping keep working, only the view is
    /// locked on the monster. Never networked: every client plays its own, once per session (this component's life).
    /// "Clear view" = every probe point of the pyramid is inside the screen and a physics ray from the eye reaches it
    /// without touching anything but the monster (walls, trees, train, other players all block). Physics, not the
    /// depth buffer, because geometry past the draw radius is no longer rendered but still stands there.
    /// The held item is hidden for the duration. Built by PlayerInteractor for the local owner.
    /// </summary>
    public class MonsterSightingEvent : MonoBehaviour, ICameraViewOverride
    {
        private enum Phase { Watching, Turning, Holding, Returning, Lingering, Done }

        private const string Message = "DO NOT HESITATE.\nDO NOT LET {IT} REACH THE TRAIN.";
        private const float CheckInterval = 0.1f;
        private const float RequiredClearSeconds = 0.5f; // must stay in clear view this long
        private const float ProbeRayRadius = 0.3f; // thin trunks and poles block too
        private const float MinDistance = 8f;
        private const float ViewportMargin = 0.1f;
        private const float ZoomDegrees = -75f; // 95 -> 20 deg horizontal, ~6x magnification
        private const float TurnRate = 10f;
        private const float ReturnRate = 8f;
        private const float HoldAfterTypingSeconds = 0.7f;
        private const float ShieldGraceSeconds = 4f;
        private const float MinTurnSeconds = 0.45f;
        private const float FadeSeconds = 0.3f;
        private const float CaptionLingerSeconds = 3f; // warning stays after the camera is given back
        private const float CaptionOffsetY = -92f;

        private static readonly Vector2[] ProbeOffsets =
        {
            new(0f, 0f), new(0f, 0.8f), new(0f, -0.8f), new(0.55f, -0.8f), new(-0.55f, -0.8f),
            new(0f, 0.4f), new(0f, -0.4f), new(0.3f, -0.4f), new(-0.3f, -0.4f),
        };

        private readonly RaycastHit[] _hits = new RaycastHit[24];
        private readonly List<(Renderer renderer, bool wasEnabled)> _hiddenItem = new();

        private PlayerComponentsContainer _player;
        private PlayerCameraController _cameraController;
        private PlayerController _controller;
        private SightingCaption _caption;
        private Camera _camera;

        private Phase _phase = Phase.Watching;
        private float _nextCheck;
        private float _clearSince = -1f;
        private float _phaseStart;
        private Vector3 _localEye;
        private Quaternion _rotation;
        private float _startPitch;
        private float _zoomWeight;
        private Vector3 _aimPoint;
        private bool _onTrain;
        private bool _shieldHeld;
        private bool _captionFading;

        public static MonsterSightingEvent Create(PlayerComponentsContainer player, PaperFontSO font, Color shadow)
        {
            if (player == null || player.CameraController == null || player.CameraController.Camera == null || font == null) return null;
            var sighting = player.gameObject.AddComponent<MonsterSightingEvent>();
            sighting._player = player;
            sighting._cameraController = player.CameraController;
            sighting._controller = player.PlayerController;
            sighting._camera = player.CameraController.Camera;
            sighting._caption = SightingCaption.Create(sighting._camera, font, shadow, CaptionOffsetY);
            return sighting;
        }

        private void OnDisable() => Abort();

        private void Update()
        {
            switch (_phase)
            {
                case Phase.Watching: TickWatching(); break;
                case Phase.Turning: TickTurning(); break;
                case Phase.Holding: TickHolding(); break;
                case Phase.Returning: TickReturning(); break;
                case Phase.Lingering: TickLingering(); break;
            }
        }

        // ── Trigger ─────────────────────────────────────────────────────────────────────────────

        private void TickWatching()
        {
            if (Time.unscaledTime < _nextCheck) return;
            _nextCheck = Time.unscaledTime + CheckInterval;

            if (!ServiceLocator.TryResolve(out IRuntimeRegistry registry)) return;
            if (!registry.TryGetFirst(out PersecutorMonster monster)) return;
            // Only once it has landed on the rails and started walking toward the train.
            if (monster.State is not (PersecutorState.Pursue or PersecutorState.Ponder or PersecutorState.Surge)) return;
            if (!CanTakeCamera()) { _clearSince = -1f; return; }
            if (!BlackHoleMarkers.TryGetFirst(out Vector3 centre, out float radius)) { _clearSince = -1f; return; }
            if (!IsFullyVisible(monster, centre, radius)) { _clearSince = -1f; return; }

            if (_clearSince < 0f) _clearSince = Time.unscaledTime;
            if (Time.unscaledTime - _clearSince < RequiredClearSeconds) return;
            Begin(registry, centre);
        }

        private bool CanTakeCamera()
        {
            if (_cameraController.ViewOverride != null || _cameraController.LookLockTarget != null) return false;
            if (_player.Health != null && _player.Health.IsDead) return false;
            if (PlayerDeathCamera.IsActive) return false;
            if (_player.LadderClimb != null && _player.LadderClimb.IsClimbing) return false;
            if (_player.DraggableController != null && _player.DraggableController.IsHolding) return false;
            return _camera.isActiveAndEnabled;
        }

        private bool IsFullyVisible(PersecutorMonster monster, Vector3 centre, float radius)
        {
            Transform eye = _camera.transform;
            float distance = Vector3.Distance(eye.position, centre);
            if (distance < MinDistance) return false;
            // The real mesh must be drawn this frame: not culled and not walled off.
            if (!BlackHoleMarkers.IsVisibleMesh(BlackHoleMarkers.First())) return false;

            foreach (Vector2 offset in ProbeOffsets)
            {
                Vector3 point = centre + eye.right * (offset.x * radius) + eye.up * (offset.y * radius);
                Vector3 viewport = _camera.WorldToViewportPoint(point);
                if (viewport.z <= 0f
                    || viewport.x < ViewportMargin || viewport.x > 1f - ViewportMargin
                    || viewport.y < ViewportMargin || viewport.y > 1f - ViewportMargin) return false;
                if (IsBlocked(eye.position, point, monster.transform)) return false;
            }
            return true;
        }

        private bool IsBlocked(Vector3 from, Vector3 to, Transform monsterRoot)
        {
            Vector3 delta = to - from;
            float distance = delta.magnitude;
            int count = Physics.SphereCastNonAlloc(from, ProbeRayRadius, delta / distance, _hits, distance, Physics.DefaultRaycastLayers,
                QueryTriggerInteraction.Ignore);
            for (int i = 0; i < count; i++)
            {
                Transform hit = _hits[i].collider.transform;
                if (hit.IsChildOf(monsterRoot) || hit.IsChildOf(_player.Root)) continue;
                return true;
            }
            return false;
        }

        // ── Sequence ────────────────────────────────────────────────────────────────────────────

        /// <summary>Starts the scene now, whatever the conditions (dev testing). Does nothing once played.</summary>
        public void Debug_Begin()
        {
            if (_phase != Phase.Watching || !ServiceLocator.TryResolve(out IRuntimeRegistry registry)) return;
            if (BlackHoleMarkers.TryGetFirst(out Vector3 centre, out _)) Begin(registry, centre);
        }

        private void Begin(IRuntimeRegistry registry, Vector3 centre)
        {
            Transform eye = _camera.transform;
            _onTrain = registry.TryGetFirst(out TrainAuthority train) && train.IsInsideAnyBoardingZone(_player.Root.position);
            _localEye = _player.Root.InverseTransformPoint(eye.position);
            _rotation = eye.rotation;
            _startPitch = NormalizePitch(eye.eulerAngles.x);
            _aimPoint = centre;
            _zoomWeight = 0f;

            if (_onTrain && _controller != null) _controller.LocalMoveLock = true;
            HideHeldItem();
            if (_player.Health != null) { _player.Health.HoldShield(); _shieldHeld = true; }
            _cameraController.ViewOverride = this;
            _caption.Play(Loc.T(Message), 0.025f, 0.25f, 0.275f);

            _phase = Phase.Turning;
            _phaseStart = Time.unscaledTime;
        }

        private void TickTurning()
        {
            UpdateAimPoint();
            _zoomWeight = Mathf.MoveTowards(_zoomWeight, 1f, Time.unscaledDeltaTime / 0.5f);
            if (Time.unscaledTime - _phaseStart >= MinTurnSeconds) { _phase = Phase.Holding; }
        }

        private void TickHolding()
        {
            UpdateAimPoint();
            float typed = Time.unscaledTime - _phaseStart - MinTurnSeconds;
            if (typed < _caption.TypingSeconds + HoldAfterTypingSeconds) return;

            if (_controller != null) _controller.LocalMoveLock = false;
            _phase = Phase.Returning;
            _phaseStart = Time.unscaledTime;
        }

        private void TickReturning()
        {
            _zoomWeight = Mathf.MoveTowards(_zoomWeight, 0f, Time.unscaledDeltaTime / 0.45f);
            Quaternion rest = Quaternion.Euler(_startPitch, _player.Root.eulerAngles.y, 0f);
            if (_zoomWeight > 0f || Quaternion.Angle(_rotation, rest) > 0.6f) return;
            Finish();
        }

        private void UpdateAimPoint()
        {
            if (BlackHoleMarkers.TryGetFirst(out Vector3 centre, out _)) _aimPoint = centre;
        }

        private void Finish()
        {
            ReleaseControl();
            _phase = Phase.Lingering;
            _phaseStart = Time.unscaledTime;
        }

        private void TickLingering()
        {
            float t = Time.unscaledTime - _phaseStart;
            if (t < CaptionLingerSeconds) return;
            if (!_captionFading) { _caption.FadeOut(FadeSeconds); _captionFading = true; }
            if (t < CaptionLingerSeconds + FadeSeconds) return;
            if (_caption != null) _caption.Hide();
            _phase = Phase.Done;
            enabled = false;
        }

        /// <summary>Gives everything back: camera, movement, held item.</summary>
        private void Abort()
        {
            ReleaseControl();
            if (_caption != null) _caption.Hide();
        }

        /// <summary>Camera, movement, held item and shield back; the caption is left alone.</summary>
        private void ReleaseControl()
        {
            if (_cameraController != null && ReferenceEquals(_cameraController.ViewOverride, this)) _cameraController.ViewOverride = null;
            if (_controller != null) _controller.LocalMoveLock = false;
            RestoreHeldItem();
            if (_shieldHeld && _player != null && _player.Health != null) _player.Health.ReleaseShield(ShieldGraceSeconds);
            _shieldHeld = false;
        }

        // ── ICameraViewOverride ─────────────────────────────────────────────────────────────────

        public bool TryGetView(out Pose view, out float pitchDegrees, out float fovDeltaDegrees)
        {
            Vector3 position = _player.Root.TransformPoint(_localEye);
            Quaternion target = _phase == Phase.Returning
                ? Quaternion.Euler(_startPitch, _player.Root.eulerAngles.y, 0f)
                : Quaternion.LookRotation(_aimPoint - position, Vector3.up);
            float rate = _phase == Phase.Returning ? ReturnRate : TurnRate;
            _rotation = Quaternion.Slerp(_rotation, target, 1f - Mathf.Exp(-rate * Time.unscaledDeltaTime));

            view = new Pose(position, _rotation);
            pitchDegrees = NormalizePitch(_rotation.eulerAngles.x);
            float eased = _zoomWeight * _zoomWeight * (3f - 2f * _zoomWeight);
            fovDeltaDegrees = ZoomDegrees * eased;
            return true;
        }

        private static float NormalizePitch(float degrees) => degrees > 180f ? degrees - 360f : degrees;

        // ── Held item ───────────────────────────────────────────────────────────────────────────

        private void HideHeldItem()
        {
            HeldItemBase item = _player.HeldItems != null ? _player.HeldItems.HandItem : null;
            if (item == null) return;
            foreach (Renderer r in item.GetComponentsInChildren<Renderer>(true))
            {
                _hiddenItem.Add((r, r.enabled));
                r.enabled = false;
            }
        }

        private void RestoreHeldItem()
        {
            foreach ((Renderer renderer, bool wasEnabled) in _hiddenItem)
                if (renderer != null) renderer.enabled = wasEnabled;
            _hiddenItem.Clear();
        }
    }
}
