using Avgurenok.API;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Networked voice of the hunter: a random pool that thickens as it closes on its target,
    /// plus the catch sting. Server picks timing and clip, every client plays it locally with
    /// its own occlusion. Everything goes to SFXBus.Monster so the world bus being ducked far
    /// from the train never silences the one thing the player must hear.
    /// </summary>
    [RequireComponent(typeof(TrailHunter))]
    public class TrailHunterVoice : NetworkBehaviour
    {
        // Clips, volumes, pitch and reach: AudioTuning -> Hunter.
        [Header("Random Pool")]
        [Tooltip("Interval between sounds when the monster is far from its target.")]
        [SerializeField] private Vector2 _intervalFarRange = new(11f, 20f);
        [Tooltip("Interval when the monster is close. Thickening is the only 'it's near' signal for an invisible entity.")]
        [SerializeField] private Vector2 _intervalNearRange = new(3.5f, 6f);
        [Tooltip("Distance to target at which the interval is fully 'near'.")]
        [SerializeField] private float _nearDistance = 12f;
        [Tooltip("Distance at which the interval is still fully 'far'.")]
        [SerializeField] private float _farDistance = 45f;

        [Header("Catch")]
        [Tooltip("Plays in 2D for the victim: it should be inside their head, not 'somewhere out there'.")]
        [SerializeField] private bool _twoDForVictim = true;

        [Header("Occlusion")]
        [SerializeField] private MonsterAudioOcclusion _occlusion = new();

        private TrailHunter _hunter;
        private float _nextSoundAt;

        private readonly System.Lazy<IAudioWriteService> _audio =
            new(() => ServiceLocator.Resolve<IAudioWriteService>());

        private void Awake() => _hunter = GetComponent<TrailHunter>();

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            _occlusion.Bind();
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            _occlusion.Unbind();
        }

        private void Update()
        {
            if (!IsServer || !IsSpawned) return;
            Server_TickRandomPool();
        }

        // Silence during the lunge is deliberate: the pool cutting out is the "it's on you NOW"
        // warning, and it costs nothing. Absence reads louder than a sting.
        private void Server_TickRandomPool()
        {
            if (_hunter.IsLunging) return;
            if (Time.time < _nextSoundAt) return;

            AudioTuningSO.HunterSection fx = AudioTuningSO.Instance.Hunter;
            SFXType clip = fx.barkPool.GetRandomClipNoRepeat();
            float volume = Mathf.Clamp01(fx.bark.volume + Random.Range(-fx.barkVolumeVariance, fx.barkVolumeVariance));
            float pitch = Random.Range(fx.barkPitch.x, fx.barkPitch.y);

            PlayPositionalRpc(clip, transform.position, volume, pitch);
            ScheduleNext();
        }

        private void ScheduleNext()
        {
            float distance = _hunter.Server_DistanceToTarget;
            float t = distance < 0f
                ? 0f
                : 1f - Mathf.Clamp01(Mathf.InverseLerp(_nearDistance, _farDistance, distance));

            Vector2 range = Vector2.Lerp(_intervalFarRange, _intervalNearRange, t);
            _nextSoundAt = Time.time + Random.Range(range.x, range.y);
        }

        /// <summary>Server-only. TrailHunter calls this the instant it strikes its target.</summary>
        public void Server_PlayCaught(ulong victimClientId)
        {
            if (!IsServer || !IsSpawned) return;
            PlayCaughtRpc(transform.position, victimClientId);
        }

        /// <summary>Server-only. Called by TrailHunter right after NetworkObject.Spawn().</summary>
        public void Server_PlaySpawnCue()
        {
            if (!IsServer || !IsSpawned) return;

            PlaySpawnCueRpc(transform.position);
            ScheduleNext();
        }

        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void PlaySpawnCueRpc(Vector3 position)
        {
            SfxCue cue = AudioTuningSO.Instance.Hunter.spawnCue;
            if (!cue.IsSet) return;

            (float volume, SFXRolloff rolloff) = _occlusion.Resolve(position, cue.tune.volume, cue.tune);

            _audio.Value.PlaySFXProtected(cue.sfx, SFXBus.Monster, position, volume, rolloff);
        }

        // Server-only invoke: default InvokePermission is Everyone, which would let any
        // client conjure hunter voice barks out of thin air at any position.
        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void PlayPositionalRpc(SFXType clip, Vector3 position, float volume, float pitch)
        {
            if (clip == SFXType.None) return;

            (float finalVolume, SFXRolloff rolloff) =
                _occlusion.Resolve(position, volume, AudioTuningSO.Instance.Hunter.bark, pitch);

            _audio.Value.PlaySFX(clip, SFXBus.Monster, position, finalVolume, rolloff);
        }

        // Protected pool: the catch sting must never be stolen mid-playback by the next footstep; it's the moment the whole team learns someone is gone.
        // InvokePermission = Server also stops any client from faking a "you got caught" sting
        // (and the 2D victim-only branch) against an arbitrary clientId.
        [Rpc(SendTo.Everyone, InvokePermission = RpcInvokePermission.Server)]
        private void PlayCaughtRpc(Vector3 position, ulong victimClientId)
        {
            SfxCue caught = AudioTuningSO.Instance.Hunter.caught;
            if (!caught.IsSet) return;
            bool isVictim = _twoDForVictim && NetworkManager.Singleton != null &&
                            NetworkManager.Singleton.LocalClientId == victimClientId;

            if (isVictim)
            {
                _audio.Value.PlaySFXProtected(caught.sfx, SFXBus.Monster, position, caught.tune.volume, SFXRolloff.TwoD);
                return;
            }

            (float volume, SFXRolloff rolloff) =
                _occlusion.Resolve(position, caught.tune.volume, caught.tune);

            _audio.Value.PlaySFXProtected(caught.sfx, SFXBus.Monster, position, volume, rolloff);
        }
    }
}