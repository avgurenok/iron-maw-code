using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// The player as a harpoon catch. Only the owner drives (the player's transform is owner-authoritative): while
    /// reeled the CharacterController is off like on a ladder, the root follows the harpoon, and on landing the body
    /// is put down with no momentum. Ladder and device operation are dropped first. Lives on Player [Interaction].
    /// </summary>
    public class PlayerHarpoonTether : MonoBehaviour, IHarpoonTarget
    {
        private PlayerComponentsContainer _player;
        private bool _dragging;

        public bool IsDragged => _dragging;

        private void Awake() => _player = PlayerComponentsContainer.Of(this);

        private void OnDisable()
        {
            if (_dragging) Restore();
        }

        public Transform HarpoonBody => _player.Root;

        public bool CanBeDragged => _player != null && _player.IsSpawned && !_player.Health.IsDead;

        public float HarpoonLyingRadius => 0f;

        public bool IsHarpoonDriver => _player != null && _player.IsSpawned && _player.IsOwner;

        public void Harpoon_BeginDrag()
        {
            if (_dragging || !IsHarpoonDriver) return;
            if (_player.StationOperator != null && _player.StationOperator.IsOperating) _player.StationOperator.Owner_Exit();
            if (_player.LadderClimb != null && _player.LadderClimb.IsClimbing) _player.LadderClimb.Owner_TearOffLadder();
            _player.CharacterController.enabled = false;
            _dragging = true;
        }

        public void Harpoon_DragTo(Vector3 rootPosition)
        {
            if (!_dragging) Harpoon_BeginDrag();
            if (_dragging) _player.Root.position = rootPosition;
        }

        public void Harpoon_EndDrag(Vector3 rootPosition)
        {
            if (!_dragging) return;
            _player.Root.position = rootPosition;
            Restore();
        }

        public void Harpoon_AbortDrag()
        {
            if (_dragging) Restore();
        }

        // Same exit as a ladder: the void may own the body, the train zone may have changed under it.
        private void Restore()
        {
            _dragging = false;
            if (_player == null || _player.CharacterController == null || _player.PlayerController == null) return;

            bool bodyClaimedByVoid = _player.VoidExposure != null && _player.VoidExposure.IsBodyClaimed;
            _player.CharacterController.enabled = !bodyClaimedByVoid;
            Physics.SyncTransforms();

            // Disembark BEFORE zeroing: leaving the train hands the body the train's velocity (OnDisembarked), and a
            // catch pulled off a moving train must land still, not shoot off at train speed.
            TrainPassenger passenger = _player.TrainPassenger;
            if (passenger != null && passenger.IsOnTrain.Value && !passenger.IsStillInsideCurrentTrainZones(_player.Root.position))
                passenger.Disembark();
            _player.PlayerController.ResetVelocities();
        }
    }
}
