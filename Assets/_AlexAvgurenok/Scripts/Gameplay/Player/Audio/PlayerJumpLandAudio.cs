using Avgurenok.API;
using System;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Drives jump-takeoff (fabric friction) and landing-impact SFX for THIS player,
    /// for every client in the session.
    ///
    /// The OWNER decides *when* by listening to PlayerController's OnJumpStart/OnLanded —
    /// the same authoritative signals PlayerController itself uses for movement, so this
    /// never drifts from what actually happened physically (no sound on a queued jump that
    /// got redirected into a stand-up, no sound on every button press).
    ///
    /// Surface clips (jump push-off layer, landing) come from GroundSurfaceSoundsSO via PlayerGroundSurface.
    /// Each listener applies its OWN occlusion, same pattern as PlayerFootstepAudio.
    ///
    /// Attach to the same GameObject as PlayerController.
    /// </summary>
    public class PlayerJumpLandAudio : NetworkBehaviour
    {
        [Header("Jump SFX")]
        [Tooltip("Shared clothing friction pool; the same asset HeldItemBase uses for the item throw sound.")]
        [SerializeField, RequiredValue] private FrictionSFXLibrarySO _frictionLibrary;
        [SerializeField, Range(0f, 1f)] private float _jumpVolume = 0.7f;

        [Header("Surface SFX")]
        [Tooltip("Jump push-off and landing clips per surface; shared with PlayerFootstepAudio.")]
        [SerializeField, RequiredValue] private GroundSurfaceSoundsSO _sounds;

        [Header("Landing Impact Thresholds")]
        [Tooltip("Below this fall speed (m/s) no landing sound plays; it counts as a soft step down, not an impact.")]
        [SerializeField] private float _minImpactSpeed = 4.5f;
        [Tooltip("Fall speed (m/s) at which landing volume reaches its maximum.")]
        [SerializeField] private float _maxImpactSpeed = 12f;

        [Header("Landing Volume")]
        [SerializeField, Range(0f, 1f)] private float _minLandVolume = 0.4f;
        [SerializeField, Range(0f, 1f)] private float _maxLandVolume = 1f;

        [Header("Variance")]
        [SerializeField, Range(0f, 0.3f)] private float _volumeVariance = 0.08f;

        [Header("Occlusion")]
        [Tooltip("Volume multiplier when the listener and the source are on opposite sides of the hull.")]
        [SerializeField, Range(0f, 1f)] private float _occludedVolumeMultiplier = 0.35f;
        [Tooltip("Low-pass cutoff when the sound is behind a wall; same as voice and footsteps.")]
        [SerializeField] private float _occludedLowPassCutoffHz = 1300f;

        [Header("Distance Falloff")]
        [SerializeField] private float _minDistance = 3f;
        [SerializeField] private float _maxDistance = 18f;

        private PlayerController _playerController;
        private PlayerGroundSurface _ground;
        private VoiceProximityController _proximity;

        private readonly Lazy<IRuntimeRegistry> _registry =
            new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        private readonly Lazy<IAudioWriteService> _audio =
            new(() => ServiceLocator.Resolve<IAudioWriteService>());

        private IDisposable _proximitySubscription;

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();

            _proximitySubscription = _registry.Value.Slot<VoiceProximityController>().Bind(proximity => { _proximity = proximity; return () => _proximity = null; });

            // Only the OWNER reacts to jump/land signals — everyone else just plays what's told.
            if (!IsOwner || !IsLocalPlayer) return;

            var player = PlayerComponentsContainer.Of(this);
            _playerController = player.PlayerController;
            _ground = player.GroundSurface;
            _playerController.OnJumpStart += RequestJump;
            _playerController.OnLanded += RequestLand;
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();

            _proximitySubscription?.Dispose();

            if (!IsOwner || !IsLocalPlayer) return;

            if (_playerController != null)
            {
                _playerController.OnJumpStart -= RequestJump;
                _playerController.OnLanded -= RequestLand;
            }
        }

        private void RequestJump()
        {
            if (PlayerGhost.LocalIsGhost) return; // a ghost makes no sound
            SFXType clip = _frictionLibrary.GetRandomClip();
            float volume = ApplyVariance(_jumpVolume);

            PlayLocal(clip, transform.position, volume);
            PlayJumpRpc(clip, transform.position, volume);

            if (!_sounds.TryGetJump(CurrentSurface(), out SFXType pushOff, out float pushOffVolume)) return;
            pushOffVolume = ApplyVariance(pushOffVolume);
            PlayLocal(pushOff, transform.position, pushOffVolume);
            PlayJumpRpc(pushOff, transform.position, pushOffVolume);
        }

        private GroundSurface CurrentSurface() => _ground != null ? _ground.Current : GroundSurface.Snow;

        [Rpc(SendTo.NotMe, InvokePermission = RpcInvokePermission.Owner)]
        private void PlayJumpRpc(SFXType clip, Vector3 worldPosition, float baseVolume)
        {
            PlayLocal(clip, worldPosition, baseVolume);
        }

        private void RequestLand(float impactSpeed)
        {
            if (PlayerGhost.LocalIsGhost) return;
            if (impactSpeed < _minImpactSpeed) return; // too soft to count as an impact — skip entirely

            if (!_sounds.TryGetLand(CurrentSurface(), out SFXType clip, out float gain)) return;

            float impactVolume = ResolveImpactVolume(impactSpeed) * gain;
            float volume = ApplyVariance(impactVolume);

            PlayLocal(clip, transform.position, volume);
            PlayLandRpc(clip, transform.position, volume);

            // Owner only (OnLanded is owner-driven); harder falls hit harder.
            float impact01 = Mathf.InverseLerp(_minImpactSpeed, _maxImpactSpeed, impactSpeed);
            CameraShake.Local(Mathf.Lerp(CameraShake.Strength.Light, CameraShake.Strength.Heavy * 1.5f, impact01), 0.4f);
        }

        [Rpc(SendTo.NotMe, InvokePermission = RpcInvokePermission.Owner)]
        private void PlayLandRpc(SFXType clip, Vector3 worldPosition, float baseVolume)
        {
            PlayLocal(clip, worldPosition, baseVolume);
        }

        private float ResolveImpactVolume(float impactSpeed)
        {
            float t = Mathf.InverseLerp(_minImpactSpeed, _maxImpactSpeed, impactSpeed);
            return Mathf.Lerp(_minLandVolume, _maxLandVolume, t);
        }

        private float ApplyVariance(float baseVolume)
        {
            float volume = baseVolume + UnityEngine.Random.Range(-_volumeVariance, _volumeVariance);
            return Mathf.Clamp01(volume);
        }

        private void PlayLocal(SFXType clip, Vector3 worldPosition, float baseVolume)
        {
            (float volume, float? lowPassCutoffHz) = ResolveOcclusion(worldPosition, baseVolume);
            var rolloff = new SFXRolloff(_minDistance, _maxDistance, AudioRolloffMode.Linear, lowPassCutoffHz);
            _audio.Value.PlaySFX(clip, worldPosition, volume, rolloff);
        }

        // Same single-source-of-truth pattern as PlayerFootstepAudio.
        private (float volume, float? lowPassCutoffHz) ResolveOcclusion(Vector3 sourceWorldPosition, float baseVolume)
        {
            if (_proximity == null) return (baseVolume, null);
            if (!_proximity.TryGetSpatialState(sourceWorldPosition, out var state)) return (baseVolume, null);
            if (!state.IsOccluded) return (baseVolume, null);

            return (baseVolume * _occludedVolumeMultiplier, _occludedLowPassCutoffHz);
        }
    }
}