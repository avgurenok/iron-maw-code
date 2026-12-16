using Avgurenok.API;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Default impact sound for every free item. Detected by the OWNER (the only one with a real Rigidbody)
    /// and relayed via a NotMe RPC. Meat overrides <see cref="OnOwnerImpact"/> with its own landing.
    /// </summary>
    public abstract partial class HeldItemBase
    {
        [Header("Fall sound")]
        [Tooltip("Played when the item hits the floor, ground or another item. None = silent.")]
        [SerializeField] private SFXType _fallSfx = SFXType.DefaultItemFall0;
        [Tooltip("Minimum impact speed (m/s) for a landing to make sound.")]
        [SerializeField, Min(0f)] private float _fallMinImpactSpeed = 1.5f;
        [Tooltip("Cooldown between landings (s) so bounces and rolls don't spam the sound.")]
        [SerializeField, Min(0f)] private float _fallCooldown = 0.5f;
        // Fall volume/reach: AudioTuning -> HeldItems.fall (this prefab's _sfxOverride can replace it).

        private readonly System.Lazy<IAudioWriteService> _fallAudio = new(() => ServiceLocator.Resolve<IAudioWriteService>());
        private float _nextFallAt;

        private void OnCollisionEnter(Collision collision)
        {
            if (!IsSpawned || !IsOwner || IsHeld.Value || IsSwallowedLocally) return;
            OnOwnerImpact(collision);
        }

        /// <summary>Owner-only, the item is free and spawned. Override to replace the default fall sound.</summary>
        protected virtual void OnOwnerImpact(Collision collision)
        {
            if (_fallSfx == SFXType.None) return;
            if (Time.time < _nextFallAt || collision.relativeVelocity.magnitude < _fallMinImpactSpeed) return;
            _nextFallAt = Time.time + _fallCooldown;

            Vector3 at = collision.contactCount > 0 ? collision.GetContact(0).point : transform.position;
            PlayFallSfx(at);
            FallRpc(at);
        }

        [Rpc(SendTo.NotMe, InvokePermission = RpcInvokePermission.Owner)]
        private void FallRpc(Vector3 at) => PlayFallSfx(at);

        private void PlayFallSfx(Vector3 at)
        {
            SfxTune tune = Tune(AudioTuningSO.Instance.HeldItems.fall, _trim.fall);
            _fallAudio.Value.PlaySFX(_fallSfx, at, tune.volume, tune.Rolloff());
        }
    }
}
