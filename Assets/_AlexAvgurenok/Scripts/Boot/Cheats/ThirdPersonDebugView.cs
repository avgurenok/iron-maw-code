using Avgurenok.Gameplay;
using UnityEngine;

namespace Avgurenok.Boot.Cheats
{
    /// <summary>
    /// Dev only (cheat fpbody.third): the local camera orbits the own player and the networked body is drawn, so poses
    /// other players see (device grips, held items, carry) can be checked from one machine. Removing it restores the view.
    /// </summary>
    [DefaultExecutionOrder(1000)]
    public class ThirdPersonDebugView : MonoBehaviour
    {
        public float Yaw = 150f;
        public float Pitch = 15f;
        public float Distance = 2.2f;
        public float TargetHeight = 1.25f;

        private PlayerComponentsContainer _player;

        public void Bind(PlayerComponentsContainer player)
        {
            _player = player;
            if (player.BodyAnimator != null) player.BodyAnimator.SetOwnBodyDrawn(true);
            if (player.CameraController != null) player.CameraController.ExternallyDriven = true;
        }

        private void LateUpdate()
        {
            PlayerCameraController cam = _player != null ? _player.CameraController : null;
            if (cam == null) return;
            Transform root = _player.transform;
            Vector3 target = root.position + Vector3.up * TargetHeight;
            Quaternion orbit = Quaternion.Euler(Pitch, root.eulerAngles.y + Yaw, 0f);
            Vector3 eye = target - orbit * Vector3.forward * Distance;
            cam.Owner_ApplyExternalView(eye, Quaternion.LookRotation(target - eye), cam.HorizontalFov);
        }

        private void OnDestroy()
        {
            if (_player == null) return;
            if (_player.BodyAnimator != null) _player.BodyAnimator.SetOwnBodyDrawn(false);
            if (_player.CameraController != null) _player.CameraController.ExternallyDriven = false;
        }
    }
}
