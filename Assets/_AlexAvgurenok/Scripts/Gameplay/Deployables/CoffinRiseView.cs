using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Owner-only first-person "getting out of the coffin" after a coffin revive: the eye starts lying in the coffin
    /// looking up, sits up toward the head end, then swings out to the standing eye beside the coffin. Movement is
    /// locked meanwhile. Poses are in the coffin's space, so the moving train carries them.
    /// Remote players see the body appear beside the coffin (no third-person clip yet).
    /// </summary>
    public class CoffinRiseView : MonoBehaviour, ICameraViewOverride
    {
        [Tooltip("The coffin model's frame (head end -Z, lid side +Y): lying or standing, the poses below follow it.")]
        [SerializeField] private Transform _frame;
        [Tooltip("Standing coffin: the 'lying' pose already is standing inside looking out; skip sitting up.")]
        [SerializeField] private bool _skipSit;
        [Tooltip("Lying eye, coffin space (in the lining by the pillow; the head end is -Z).")]
        [SerializeField] private Vector3 _lyingEyeLocal = new(0f, 0.3f, -0.62f);
        [Tooltip("Sitting eye, coffin space (head end, above the rim).")]
        [SerializeField] private Vector3 _sittingEyeLocal = new(0f, 0.95f, -0.4f);
        [SerializeField, Min(0f)] private float _lieSeconds = 0.5f;
        [SerializeField, Min(0.1f)] private float _sitSeconds = 0.8f;
        [SerializeField, Min(0.1f)] private float _stepOutSeconds = 0.7f;

        private PlayerComponentsContainer _player;
        private Vector3 _eyeLocal;
        private float _startedAt;
        private bool _active;

        public bool IsPlaying => _active;

        /// <summary>Owner: start the rise for the local player just placed beside this coffin.</summary>
        public void Owner_Play(PlayerComponentsContainer player, CoffinMount coffin)
        {
            if (player == null || player.CameraController == null) return;
            Stop();
            _player = player;
            Vector3 eye = player.Root.InverseTransformPoint(player.CameraController.CameraRoot.position);
            _eyeLocal = eye.y is > 1f and < 2.2f ? new Vector3(0f, eye.y, 0f) : new Vector3(0f, 1.6f, 0f);
            _startedAt = Time.time;
            _active = true;
            player.CameraController.ViewOverride = this;
            if (player.PlayerController != null) player.PlayerController.LocalMoveLock = true;
        }

        private void Update()
        {
            if (!_active) return;
            if (_player == null || !_player.IsSpawned || _player.Health.IsDead
                || Time.time - _startedAt > _lieSeconds + SitSeconds + _stepOutSeconds)
                Stop();
        }

        private void OnDisable() => Stop();

        private void Stop()
        {
            if (!_active) return;
            _active = false;
            if (_player != null)
            {
                if (_player.CameraController != null && ReferenceEquals(_player.CameraController.ViewOverride, this))
                    _player.CameraController.ViewOverride = null;
                if (_player.PlayerController != null) _player.PlayerController.LocalMoveLock = false;
            }
            _player = null;
        }

        bool ICameraViewOverride.TryGetView(out Pose view, out float pitchDegrees, out float fovDeltaDegrees)
        {
            view = default;
            pitchDegrees = 0f;
            fovDeltaDegrees = 0f;
            if (!_active || _player == null) return false;

            Transform coffin = _frame != null ? _frame : transform;
            Transform root = _player.Root;
            // Model space, head at -Z, lid side +Y. "Inside": back on the lining, looking out through the lid side
            // (lying: up at the sky; standing: straight ahead). Sitting (lying only): looking toward the feet (+Z).
            Quaternion inside = coffin.rotation * Quaternion.LookRotation(Vector3.up, Vector3.back);
            Quaternion sitting = coffin.rotation * Quaternion.LookRotation(Vector3.forward, Vector3.up) * Quaternion.Euler(15f, 0f, 0f);
            Vector3 insidePos = coffin.TransformPoint(_lyingEyeLocal);
            Vector3 sittingPos = coffin.TransformPoint(_sittingEyeLocal);
            Vector3 standPos = root.TransformPoint(_eyeLocal);
            Quaternion standing = Quaternion.Euler(0f, root.eulerAngles.y, 0f);

            float sit = SitSeconds;
            float t = Time.time - _startedAt;
            if (t < _lieSeconds)
            {
                view = new Pose(insidePos, inside);
            }
            else if (t < _lieSeconds + sit)
            {
                float k = Mathf.SmoothStep(0f, 1f, (t - _lieSeconds) / sit);
                view = new Pose(Vector3.Lerp(insidePos, sittingPos, k), Quaternion.Slerp(inside, sitting, k));
            }
            else
            {
                // Out of the coffin: over the side from sitting (lying), a short step over the foot board (standing).
                Vector3 startPos = _skipSit ? insidePos : sittingPos;
                Quaternion start = _skipSit ? inside : sitting;
                float k = Mathf.SmoothStep(0f, 1f, (t - _lieSeconds - sit) / _stepOutSeconds);
                Vector3 arc = Vector3.up * (Mathf.Sin(k * Mathf.PI) * (_skipSit ? 0.06f : 0.25f));
                view = new Pose(Vector3.Lerp(startPos, standPos, k) + arc, Quaternion.Slerp(start, standing, k));
            }
            pitchDegrees = PitchOf(view.rotation);
            return true;
        }

        private float SitSeconds => _skipSit ? 0f : _sitSeconds;

        /// <summary>Camera pitch, positive down (PlayerCameraController convention).</summary>
        private static float PitchOf(Quaternion rotation)
        {
            Vector3 forward = rotation * Vector3.forward;
            return -Mathf.Asin(Mathf.Clamp(forward.y, -1f, 1f)) * Mathf.Rad2Deg;
        }
    }
}
