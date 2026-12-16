using Avgurenok.API;
using Cysharp.Threading.Tasks;
using System.Threading;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// A meat piece: Small item and furnace fuel, slightly weaker than coal (its FuelPressure, per piece; Fuel Catalog).
    /// Meat cut from bodies is spawned by the server only (<see cref="Server_Spawn"/>): it flies out spinning and
    /// "grows" on every machine in retro steps 10 → 100 % over _growDuration. Only the visual mesh grows; the
    /// collider is full size immediately.
    /// Landing impacts are detected by the OWNER (the only one with a real Rigidbody) and relayed via a NotMe RPC;
    /// each machine places its own blood pools.
    /// </summary>
    public class Meat : HeldItemBase, IPersecutorFood
    {
        private static readonly float[] GrowSteps = { 0.1f, 0.25f, 0.5f, 0.75f, 1f };

        [Header("Spawn")]
        [Tooltip("Time to grow from 10 % to 100 % (s), in steps.")]
        [SerializeField, Min(0.05f)] private float _growDuration = 0.5f;
        [Tooltip("Launch speed out of the body (m/s), along the outward direction.")]
        [SerializeField, Min(0f)] private float _spawnOutwardSpeed = 1.2f;
        [Tooltip("Upward toss on spawn (m/s).")]
        [SerializeField, Min(0f)] private float _spawnUpSpeed = 1.6f;
        [Tooltip("Angular speed on spawn (rad/s) so the piece tumbles.")]
        [SerializeField, Min(0f)] private float _spawnSpin = 9f;

        [Header("Landing")]
        // MeatFall volume/reach: AudioTuning -> HeldItems.meatLand.
        [Tooltip("Minimum impact speed (m/s) for a landing to make sound and leave blood.")]
        [SerializeField, Min(0f)] private float _landMinImpactSpeed = 1.5f;
        [Tooltip("Cooldown between landings (s) so bounces and rolls don't spam pools.")]
        [SerializeField, Min(0f)] private float _landCooldown = 1.2f;
        [Tooltip("Number of blood pools under a landed piece.")]
        [SerializeField] private Vector2Int _landPools = new(1, 2);
        [Tooltip("Horizontal spread of pools around the piece (m).")]
        [SerializeField] private Vector2 _landPoolRadius = new(0.05f, 0.35f);
        [Tooltip("Extra blood droplets on landing, on top of the pools' own burst (multiplier of the BloodDecals count).")]
        [SerializeField, Min(0f)] private float _landSplatterAmount = 2f;

        private readonly System.Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private readonly System.Lazy<IAudioWriteService> _audio = new(() => ServiceLocator.Resolve<IAudioWriteService>());
        private float _nextLandAt;

        /// <summary>Server time the piece was cut from a body; 0 means authored prop, no grow animation.</summary>
        private readonly NetworkVariable<double> _bornAt = new(
            0d, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        // Written into the NetworkVariable in OnNetworkSpawn so it lands in the spawn packet (NGO dislikes writes before Spawn).
        private double _pendingBornAt;

        // Late joiners shouldn't watch a long-lying piece "grow" in front of them.
        private const double GrowReplayWindowSeconds = 1.0;

        public int MeatPieces => 1;

        HeldItemBase IPersecutorFood.FoodItem => this;
        bool IPersecutorFood.IsWholeBody => false;

        /// <summary>Highlighted from afar: fuel worth leaving the train for, like coal.</summary>

        /// <summary>
        /// Server-only. Spawns a meat piece at <paramref name="position"/> flying toward <paramref name="outward"/>
        /// (horizontal is enough; upward toss is added).
        /// </summary>
        public static Meat Server_Spawn(NetworkObject prefab, Vector3 position, Vector3 outward, ItemOrigin origin = ItemOrigin.None)
        {
            if (prefab == null) return null;
            NetworkManager network = NetworkManager.Singleton;
            if (network == null || !network.IsServer) return null;

            NetworkObject instance = Instantiate(prefab, position, Random.rotationUniform);
            var meat = instance.GetComponent<Meat>();
            if (meat == null)
            {
                Debug.LogError($"[{nameof(Meat)}] Prefab '{prefab.name}' has no Meat component.", prefab);
                Destroy(instance.gameObject);
                return null;
            }

            meat._pendingBornAt = network.ServerTime.Time;
            if (origin != ItemOrigin.None) meat.Server_SetOrigin(origin, -1);
            instance.Spawn(destroyWithScene: true);

            Vector3 flat = Vector3.ProjectOnPlane(outward, Vector3.up);
            Vector3 velocity = (flat.sqrMagnitude > 0.0001f ? flat.normalized : Random.insideUnitSphere) * meat._spawnOutwardSpeed
                               + Vector3.up * meat._spawnUpSpeed;
            meat.Server_ReleaseAsFreshSpawn(velocity, Random.onUnitSphere * meat._spawnSpin);
            meat.IgnoreThrowerBriefly(0.6f); // spawns right against the body; don't shove player capsules
            return meat;
        }

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            _registry.Value.Register<IPersecutorFood>(this);
            if (IsServer && _pendingBornAt > 0d) _bornAt.Value = _pendingBornAt;
            if (_bornAt.Value <= 0d) return;
            if (NetworkManager.ServerTime.Time - _bornAt.Value > GrowReplayWindowSeconds) return;

            // Same random source as the landing sound, so spawn and landing never play the same variant back to back.
            PlayFallSfx(transform.position);

            // UniTask rather than Update: on clients the piece may arrive asleep (enabled = false), but growth must still play.
            GrowAsync(destroyCancellationToken).Forget();
        }

        public override void OnNetworkDespawn()
        {
            if (_registry.IsValueCreated) _registry.Value.Unregister<IPersecutorFood>(this);
            base.OnNetworkDespawn();
        }

        protected override void OnOwnerImpact(Collision collision)
        {
            if (Time.time < _nextLandAt || collision.relativeVelocity.magnitude < _landMinImpactSpeed) return;
            _nextLandAt = Time.time + _landCooldown;

            Vector3 at = transform.position, outward = Vector3.up;
            if (collision.contactCount > 0)
            {
                ContactPoint contact = collision.GetContact(0);
                at = contact.point;
                // Contact normal sign depends on which body reports; orient it toward the piece.
                outward = Vector3.Dot(contact.normal, transform.position - at) >= 0f ? contact.normal : -contact.normal;
            }
            PlayLanding(at, outward);
            LandRpc(at, outward);
        }

        [Rpc(SendTo.NotMe, InvokePermission = RpcInvokePermission.Owner)]
        private void LandRpc(Vector3 at, Vector3 outward) => PlayLanding(at, outward);

        private void PlayLanding(Vector3 at, Vector3 outward)
        {
            // Wall or ceiling hit: stain where it struck (floors are skipped inside, pools cover them).
            BloodDecals.TrySpawnOnImpact(at, outward);
            // Pool rays cast downward, so start slightly above the contact and off the struck wall.
            Vector3 off = new Vector3(outward.x, 0f, outward.z) * 0.15f;
            BloodDecals.TrySpawnPoolsAround(at + off + Vector3.up * 0.4f, _landPools, _landPoolRadius);
            if (_landSplatterAmount > 0f) BloodDecals.TryEmitSplatter(at + Vector3.up * 0.05f, _landSplatterAmount);
            PlayFallSfx(at);
        }

        private void PlayFallSfx(Vector3 at)
        {
            SfxTune tune = Tune(AudioTuningSO.Instance.HeldItems.meatLand);
            _audio.Value.PlaySFX(MeatFallSfx.Next(), at, tune.volume, tune.Rolloff());
        }

        private async UniTaskVoid GrowAsync(CancellationToken token)
        {
            Transform visual = VisualRoot;
            if (visual == null) return;

            Vector3 fullScale = visual.localScale;
            float stepSeconds = _growDuration / GrowSteps.Length;
            foreach (float step in GrowSteps)
            {
                visual.localScale = fullScale * step;
                bool canceled = await UniTask.Delay(System.TimeSpan.FromSeconds(stepSeconds), cancellationToken: token)
                    .SuppressCancellationThrow();
                if (canceled || visual == null) return;
            }
            visual.localScale = fullScale;
        }
    }
}
