using Avgurenok.API;
using System;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>Combined global-volume deltas of one machine (GlobalVolumeCompositor.LastGrading), as a network value.</summary>
    [Serializable]
    public struct VolumeGrading : INetworkSerializable, IEquatable<VolumeGrading>
    {
        public float Exposure;
        public float LensDistortion;
        public float Temperature;
        public float Tint;
        public float Saturation;
        public float Contrast;
        public float FogAttenuation;
        /// <summary>Absolute vignette a source requested above the profile base; 0 = none.</summary>
        public float VignetteIntensity;
        public Color VignetteColor;

        public static VolumeGrading Neutral => new() { FogAttenuation = 1f, VignetteColor = Color.black };

        public static VolumeGrading Lerp(VolumeGrading a, VolumeGrading b, float t) => new()
        {
            Exposure = Mathf.Lerp(a.Exposure, b.Exposure, t),
            LensDistortion = Mathf.Lerp(a.LensDistortion, b.LensDistortion, t),
            Temperature = Mathf.Lerp(a.Temperature, b.Temperature, t),
            Tint = Mathf.Lerp(a.Tint, b.Tint, t),
            Saturation = Mathf.Lerp(a.Saturation, b.Saturation, t),
            Contrast = Mathf.Lerp(a.Contrast, b.Contrast, t),
            FogAttenuation = Mathf.Lerp(a.FogAttenuation, b.FogAttenuation, t),
            VignetteIntensity = Mathf.Lerp(a.VignetteIntensity, b.VignetteIntensity, t),
            VignetteColor = Color.Lerp(a.VignetteColor, b.VignetteColor, t),
        };

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref Exposure);
            serializer.SerializeValue(ref LensDistortion);
            serializer.SerializeValue(ref Temperature);
            serializer.SerializeValue(ref Tint);
            serializer.SerializeValue(ref Saturation);
            serializer.SerializeValue(ref Contrast);
            serializer.SerializeValue(ref FogAttenuation);
            serializer.SerializeValue(ref VignetteIntensity);
            serializer.SerializeValue(ref VignetteColor);
        }

        public bool Equals(VolumeGrading o) =>
            Exposure == o.Exposure && LensDistortion == o.LensDistortion && Temperature == o.Temperature && Tint == o.Tint
            && Saturation == o.Saturation && Contrast == o.Contrast && FogAttenuation == o.FogAttenuation
            && VignetteIntensity == o.VignetteIntensity && VignetteColor == o.VignetteColor;

        public override bool Equals(object obj) => obj is VolumeGrading o && Equals(o);
        public override int GetHashCode() => HashCode.Combine(Exposure, Saturation, Temperature, VignetteIntensity);
    }

    /// <summary>The eye of a living contributor relative to its own root, plus its horizontal FOV.</summary>
    public struct SpectateViewPose : INetworkSerializable, IEquatable<SpectateViewPose>
    {
        public Vector3 LocalPosition;
        public Quaternion LocalRotation;
        /// <summary>Horizontal degrees; 0 = never sent.</summary>
        public float HorizontalFov;

        public bool IsValid => HorizontalFov > 0f;

        public void NetworkSerialize<T>(BufferSerializer<T> serializer) where T : IReaderWriter
        {
            serializer.SerializeValue(ref LocalPosition);
            serializer.SerializeValue(ref LocalRotation);
            serializer.SerializeValue(ref HorizontalFov);
        }

        public bool Equals(SpectateViewPose o) =>
            LocalPosition == o.LocalPosition && LocalRotation == o.LocalRotation && HorizontalFov == o.HorizontalFov;

        public override bool Equals(object obj) => obj is SpectateViewPose o && Equals(o);
        public override int GetHashCode() => HashCode.Combine(LocalPosition, LocalRotation, HorizontalFov);
    }

    /// <summary>
    /// Network side of the ghost's spectate mode, on every player. A ghost's owner announces whom it watches
    /// (<see cref="WatchedClientId"/>); a living owner that is being watched sends its eye pose (relative to its root, so
    /// the remote root's own interpolation and train carry keep it smooth) and its combined screen grade. Nothing is sent
    /// while nobody watches.
    /// Built onto the Player prefab by IRON MAW/Player/Setup Ghost.
    /// </summary>
    [DefaultExecutionOrder(1000)] // after PlayerCameraController (-2000) has placed the owner's eye this frame
    public class PlayerSpectateView : NetworkBehaviour
    {
        public const ulong NobodyWatched = ulong.MaxValue;

        [Tooltip("Eye pose updates per second while watched.")]
        [SerializeField, Min(1f)] private float _poseSendRate = 20f;
        [Tooltip("Screen grade updates per second while watched (the spectator smooths between them).")]
        [SerializeField, Min(0.5f)] private float _gradingSendRate = 5f;
        [Tooltip("Smaller eye moves (m) are not worth a packet.")]
        [SerializeField, Min(0f)] private float _positionEpsilon = 0.004f;
        [Tooltip("Smaller eye turns (deg) are not worth a packet.")]
        [SerializeField, Min(0f)] private float _angleEpsilon = 0.15f;
        [Tooltip("How often (s) a living owner checks whether any ghost watches it.")]
        [SerializeField, Min(0.05f)] private float _watcherScanInterval = 0.25f;

        private readonly NetworkVariable<ulong> _watchedClientId = new(
            NobodyWatched, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

        private readonly NetworkVariable<SpectateViewPose> _pose = new(
            default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

        private readonly NetworkVariable<VolumeGrading> _grading = new(
            VolumeGrading.Neutral, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

        // PlayerWarmth's own value is owner-read only; the watched frost overlay needs it on the spectator.
        private readonly NetworkVariable<float> _warmth = new(
            PlayerWarmth.Max, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Owner);

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        private PlayerComponentsContainer _player;
        private GlobalVolumeCompositor _compositor;
        private float _nextPoseAt;
        private float _nextGradingAt;
        private float _nextScanAt;
        private bool _watched;

        /// <summary>OwnerClientId of the contributor this player's ghost watches; <see cref="NobodyWatched"/> when none.</summary>
        public ulong WatchedClientId => _watchedClientId.Value;

        public SpectateViewPose Pose => _pose.Value;
        public VolumeGrading Grading => _grading.Value;

        /// <summary>The watched owner's warmth (sent with the grade), for the spectator's heat-loss overlay.</summary>
        public float Warmth => _warmth.Value;

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            _player = PlayerComponentsContainer.Of(this);
            if (IsOwner) _watchedClientId.Value = NobodyWatched;
        }

        /// <summary>Owner: announces whom the local ghost watches (<see cref="NobodyWatched"/> to stop).</summary>
        public void Owner_SetWatched(ulong clientId)
        {
            if (!IsSpawned || !IsOwner) return;
            if (_watchedClientId.Value != clientId) _watchedClientId.Value = clientId;
        }

        private void LateUpdate()
        {
            if (!IsSpawned || !IsOwner || _player == null) return;
            float now = Time.unscaledTime;
            if (now >= _nextScanAt)
            {
                _nextScanAt = now + _watcherScanInterval;
                bool watched = !_player.Health.IsDead && IsWatchedByAnyone();
                if (watched && !_watched) _nextPoseAt = _nextGradingAt = 0f; // a fresh watcher gets a pose at once
                _watched = watched;
            }
            if (!_watched) return;

            PlayerCameraController view = _player.CameraController;
            if (view == null) return;
            if (now >= _nextPoseAt)
            {
                _nextPoseAt = now + 1f / _poseSendRate;
                SendPose(view);
            }
            if (now >= _nextGradingAt)
            {
                _nextGradingAt = now + 1f / _gradingSendRate;
                SendGrading();
            }
        }

        private bool IsWatchedByAnyone()
        {
            foreach (PlayerComponentsContainer other in _registry.Value.GetAll<PlayerComponentsContainer>())
            {
                if (other == null || other == _player) continue;
                PlayerSpectateView spectate = other.SpectateView;
                if (spectate != null && spectate.IsSpawned && spectate.WatchedClientId == OwnerClientId) return true;
            }
            return false;
        }

        private void SendPose(PlayerCameraController view)
        {
            Transform root = _player.Root;
            Transform eye = view.CameraRoot;
            var pose = new SpectateViewPose
            {
                LocalPosition = root.InverseTransformPoint(eye.position),
                LocalRotation = Quaternion.Inverse(root.rotation) * eye.rotation,
                HorizontalFov = view.HorizontalFov,
            };
            SpectateViewPose last = _pose.Value;
            bool moved = !last.IsValid
                         || (pose.LocalPosition - last.LocalPosition).sqrMagnitude > _positionEpsilon * _positionEpsilon
                         || Quaternion.Angle(pose.LocalRotation, last.LocalRotation) > _angleEpsilon
                         || Mathf.Abs(pose.HorizontalFov - last.HorizontalFov) > 0.2f;
            if (moved) _pose.Value = pose;
        }

        private void SendGrading()
        {
            if (_compositor == null) _compositor = _player.GetComponentInChildren<GlobalVolumeCompositor>(true);
            if (_compositor == null) return;
            VolumeGrading grading = _compositor.LastGrading;
            if (!grading.Equals(_grading.Value)) _grading.Value = grading;
            PlayerWarmth warmth = _player.Warmth;
            if (warmth != null && Mathf.Abs(warmth.Value - _warmth.Value) > 0.25f) _warmth.Value = warmth.Value;
        }
    }
}
