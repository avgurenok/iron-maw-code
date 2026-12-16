using Avgurenok.API;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Footstep SFX + snow prints (SnowPrints, real snow only) for the hunter. Server decides steps by distance travelled
    /// (frequency roughly tracks speed), every client plays and prints locally with its own
    /// occlusion. Routed to SFXBus.Monster: steps must stay audible when the player is far from
    /// the train and the world bus is ducked: the step IS the warning.
    /// </summary>
    public class TrailHunterFootsteps : NetworkBehaviour
    {
        [Header("Cadence")]
        [Tooltip("Meters between steps. Longer than the player's: a heavy, sparse tread.")]
        [SerializeField, Min(0.2f)] private float _strideMeters = 1.2f;

        // Clips, volume, pitch and reach: AudioTuning -> Hunter.step*.

        [Header("Occlusion")]
        [SerializeField] private MonsterAudioOcclusion _occlusion = new();

        [Header("Prints")]
        [Tooltip("Seconds a print stays, including the fade.")]
        [SerializeField] private float _decalLifetimeSeconds = 300f;
        [Tooltip("Dither dissolve at the end of the lifetime, s.")]
        [SerializeField] private float _decalFadeSeconds = 8f;
        [Tooltip("Print quad side range, m: bigger than a player's.")]
        [SerializeField] private Vector2 _decalSizeRange = new(0.55f, 0.68f);
        [Tooltip("Feet apart from the body axis, m.")]
        [SerializeField] private float _lateralStrideOffset = 0.18f;
        [Tooltip("Every Nth print is skipped while the sound still plays. Deliberately unexplained. 0 = disabled.")]
        [SerializeField, Min(0)] private int _skipEveryNthPrint = 4;

        /// <summary>Every step on every client. TrailHunterBody flashes the body for a fraction of a second.</summary>
        public event System.Action OnStep;

        private float _distanceSinceLastStep;
        private bool _isRightFoot;
        private int _stepIndex;
        private SnowPrints _prints;
        private System.IDisposable _printsSubscription;

        private readonly System.Lazy<IAudioWriteService> _audio =
            new(() => ServiceLocator.Resolve<IAudioWriteService>());

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            _occlusion.Bind();
            _printsSubscription = ServiceLocator.Resolve<IRuntimeRegistry>().Slot<SnowPrints>()
                .Bind(prints => { _prints = prints; return () => _prints = null; });
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            _occlusion.Unbind();
            _printsSubscription?.Dispose();
            _printsSubscription = null;
        }

        /// <summary>Server-only. Called by TrailHunter every frame it actually moved.</summary>
        public void Server_NotifyMoved(float distanceDelta, Vector3 forward)
        {
            if (!IsServer) return;

            _distanceSinceLastStep += distanceDelta;
            if (_distanceSinceLastStep < _strideMeters) return;

            _distanceSinceLastStep = 0f;
            _isRightFoot = !_isRightFoot;
            _stepIndex++;

            // Server decides, not each client: a late-joining peer would start its own counter
            // from zero and print a different trail than everyone else.
            bool printDecal = _skipEveryNthPrint <= 0 || _stepIndex % _skipEveryNthPrint != 0;

            AudioTuningSO.HunterSection fx = AudioTuningSO.Instance.Hunter;
            SFXType clip = fx.stepPool.GetRandomClipNoRepeat();
            float volume = Mathf.Clamp01(fx.step.volume + Random.Range(-fx.stepVolumeVariance, fx.stepVolumeVariance));
            float pitch = Random.Range(fx.stepPitch.x, fx.stepPitch.y);
            float size = Random.Range(_decalSizeRange.x, _decalSizeRange.y);

            // Net rule: world positions travel in the shared (floating-origin) frame.
            PlayStepRpc(WorldOrigin.ToShared(transform.position), forward, clip, volume, pitch, size, _isRightFoot, printDecal);
        }

        // Server-only invoke: default InvokePermission is Everyone, which would let any
        // client conjure hunter footstep SFX/decals out of thin air at any position.
        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void PlayStepRpc(Vector3 sharedPosition, Vector3 forward, SFXType clip,
            float baseVolume, float pitch, float decalSize, bool isRightFoot, bool printDecal)
        {
            Vector3 position = WorldOrigin.FromShared(sharedPosition);
            OnStep?.Invoke();
            if (clip != SFXType.None) PlayStepAudio(position, clip, baseVolume, pitch);
            if (printDecal) SpawnStepPrint(position, forward, decalSize, isRightFoot);
        }

        private void PlayStepAudio(Vector3 position, SFXType clip, float baseVolume, float pitch)
        {
            (float volume, SFXRolloff rolloff) =
                _occlusion.Resolve(position, baseVolume, AudioTuningSO.Instance.Hunter.step, pitch);

            _audio.Value.PlaySFX(clip, SFXBus.Monster, position, volume, rolloff);
        }

        // SnowPrints raycasts the ground itself and skips anything that is not real snow.
        private void SpawnStepPrint(Vector3 position, Vector3 forward, float size, bool isRightFoot)
        {
            if (_prints == null) return;

            Vector3 lateral = Vector3.Cross(Vector3.up, forward).normalized *
                              (isRightFoot ? _lateralStrideOffset : -_lateralStrideOffset);
            _prints.TrySpawn(position + lateral, forward, size, _decalLifetimeSeconds, _decalFadeSeconds);
        }
    }
}