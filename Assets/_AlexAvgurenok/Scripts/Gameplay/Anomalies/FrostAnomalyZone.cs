using Avgurenok.API;
using Unity.Scripting.LifecycleManagement;
using System;
using System.Collections.Generic;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Frost anomaly zone. Players inside lose warmth faster (OnTriggerStay -> Server_MarkInFrostAnomaly);
    /// entering only plays a VFX burst. Items dropped into the zone freeze but stay pickable.
    ///
    /// The scene has ~181 of these, so the zone is a plain MonoBehaviour (no NetworkObject: nothing to
    /// replicate), owns no AudioSource (sound goes through FreezeBurstDirector/AudioManager), and its
    /// ambient particles and trigger are proximity-gated by WorldItemActivationDirector.
    /// OnTriggerEnter runs on every machine; only the server branch acts.
    ///
    /// ⚠️ The activation radius must be noticeably larger than the zone, or a player could end up
    /// inside a disabled trigger and never get OnTriggerEnter. See ActivationRadius.
    ///
    /// ⚠️ Dormant world items (HeldItemBase in WorldItemActivity.AuthoredRest) are deliberately NOT
    /// frozen: their collisions are off. Freezing is a reaction to a player throwing something in;
    /// freezing untouched props would cost network and physics for no visible difference.
    /// </summary>
    [RequireComponent(typeof(Collider))]
    public partial class FrostAnomalyZone : MonoBehaviour, IProximityActivated
    {
        [Header("Zone")]
        [SerializeField, RequiredValue] private Collider _trigger;

        [Header("VFX — Ambient")]
        [Tooltip("Subtle ambient particles. Simulated ONLY when a player is nearby.")]
        [SerializeField] private ParticleSystem _ambientVFX;

        [Header("Proximity")]
        [Tooltip("Margin over the zone size (m). The trigger turns on at 'zone radius + margin' " +
                 "so a player can never walk into a disabled trigger.")]
        [SerializeField, Min(5f)] private float _activationMargin = 35f;

        private readonly Lazy<IRuntimeRegistry> _runtimeRegistry =
            new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        private WorldItemActivationDirector _director;
        private FreezeBurstDirector _burstDirector;

        private float _activationRadius;
        private bool _registered;

        // Not cached on purpose: the host may start after this scene loads.
        private static bool IsServer =>
            NetworkManager.Singleton != null && NetworkManager.Singleton.IsServer;

        // The zone is not a NetworkBehaviour, so borrow the RpcTarget from NetworkManager.
        private static RpcTarget Targets => NetworkManager.Singleton.RpcTarget;

        Vector3 IProximityActivated.ActivationPosition => Center;
        float IProximityActivated.ActivationRadius => _activationRadius;
        bool IProximityActivated.WantsProximityGating => true;

        void IProximityActivated.SetProximityActive(bool active)
        {
            if (_trigger != null) _trigger.enabled = active;

            // SetActive rather than Stop: a stopped ParticleSystem still costs engine iteration.
            if (_ambientVFX != null && _ambientVFX.gameObject.activeSelf != active)
            {
                _ambientVFX.gameObject.SetActive(active);
                if (active) _ambientVFX.Play();
            }
        }

        private void Awake()
        {
            if (_trigger == null) _trigger = GetComponent<Collider>();
            if (_trigger != null) _trigger.isTrigger = true;

            UpdateActivationRadius();
        }

        /// <summary>Planar zone radius, m (sphere: world radius; else the bounds' horizontal half diagonal).</summary>
        public float PlanarRadius
        {
            get
            {
                if (_trigger is SphereCollider sphere)
                {
                    Vector3 s = sphere.transform.lossyScale;
                    return sphere.radius * Mathf.Max(Mathf.Abs(s.x), Mathf.Abs(s.z));
                }
                if (_trigger == null) return 0f;
                Vector3 e = _trigger.bounds.extents;
                return new Vector2(e.x, e.z).magnitude;
            }
        }

        /// <summary>
        /// Procedural fields (FrostFieldBuilder): resize the trigger and spread the ambient particles over the ice,
        /// emission scaled with the area (capped) so a big field does not read empty.
        /// </summary>
        public void Configure(float radius)
        {
            if (_trigger is SphereCollider sphere)
            {
                float scale = Mathf.Max(0.001f, Mathf.Max(Mathf.Abs(sphere.transform.lossyScale.x), Mathf.Abs(sphere.transform.lossyScale.z)));
                float baseRadius = sphere.radius * scale;
                sphere.radius = radius / scale;
                if (_ambientVFX != null && baseRadius > 0.01f)
                {
                    float grow = radius / baseRadius;
                    ParticleSystem.ShapeModule shape = _ambientVFX.shape;
                    // The cone base covers most of the ice. Shape.scale multiplies the radius (the prefab has ~2.24):
                    // ignoring it spread the 200 particles over ~1.9x the field radius, mostly off the ice.
                    float shapeScale = Mathf.Max(0.001f, Mathf.Max(Mathf.Abs(shape.scale.x), Mathf.Abs(shape.scale.y)));
                    shape.radius = radius * AmbientSpread / shapeScale;
                    shape.angle = Mathf.Min(shape.angle, MaxAmbientConeAngle); // a wide cone fans edge particles off the ice
                    ParticleSystem.EmissionModule emission = _ambientVFX.emission;
                    emission.rateOverTimeMultiplier *= Mathf.Min(grow * grow, MaxEmissionGrowth);
                    ParticleSystem.MainModule main = _ambientVFX.main;
                    main.maxParticles = Mathf.Min(main.maxParticles, MaxAmbientParticles); // hard cap, the prefab says 1000
                }
            }
            else Debug.LogWarning($"[{nameof(FrostAnomalyZone)}] '{name}': Configure needs a SphereCollider trigger.", this);
            UpdateActivationRadius();
        }

        private const float MaxEmissionGrowth = 3f;
        private const int MaxAmbientParticles = 200;
        private const float AmbientSpread = 0.85f;
        private const float MaxAmbientConeAngle = 15f;

        // Planar radius, not bounds magnitude: a tall sphere would add ~70 % for nothing.
        private void UpdateActivationRadius() => _activationRadius = PlanarRadius + _activationMargin;

        private void Start()
        {
            // Start, not Awake: Awake order between scene objects is not reliable despite the director's execution order.
            if (_runtimeRegistry.Value.TryGetFirst(out _director))
            {
                _director.Register(this);
                _registered = true;
            }
            else
            {
                // Degrade gracefully: without the director the zone just stays always on.
                Debug.LogWarning(
                    $"[FrostAnomalyZone] '{name}': {nameof(WorldItemActivationDirector)} not found in the scene; " +
                    "the zone will stay active permanently. Add the director to the Game scene.", this);
                ((IProximityActivated)this).SetProximityActive(true);
            }
        }

        private void OnDestroy()
        {
            if (_registered && _director != null) _director.Unregister(this);
        }

        [AutoStaticsCleanup]
        private static readonly List<FrostAnomalyZone> ActiveZones = new();

        /// <summary>
        /// All zones on this machine. Creatures (MeatDog) test them geometrically, not via the trigger,
        /// because the trigger is proximity-gated off far from players and calm dogs need to avoid zones in advance.
        /// </summary>
        public static IReadOnlyList<FrostAnomalyZone> All => ActiveZones;

        /// <summary>Zone center on the ground.</summary>
        public Vector3 Center => _trigger is SphereCollider sphere ? sphere.transform.TransformPoint(sphere.center)
            : _trigger != null ? _trigger.bounds.center : transform.position; // sphere: no stale bounds (autoSyncTransforms off)

        /// <summary>
        /// Whether the point is inside the zone horizontally (height ignored).
        /// A positive <paramref name="margin"/> grows the zone, for keeping a distance.
        /// </summary>
        public bool ContainsPlanar(Vector3 point, float margin = 0f)
        {
            if (_trigger is SphereCollider sphere)
            {
                Vector3 s = sphere.transform.lossyScale;
                float radius = sphere.radius * Mathf.Max(Mathf.Abs(s.x), Mathf.Abs(s.z)) + margin;
                Vector3 d = point - sphere.transform.TransformPoint(sphere.center);
                return d.x * d.x + d.z * d.z <= radius * radius;
            }

            Bounds b = _trigger != null ? _trigger.bounds : new Bounds(transform.position, Vector3.zero);
            return point.x >= b.min.x - margin && point.x <= b.max.x + margin
                && point.z >= b.min.z - margin && point.z <= b.max.z + margin;
        }

        private void OnEnable() => ActiveZones.Add(this);
        private void OnDisable() => ActiveZones.Remove(this);

        private void OnTriggerEnter(Collider other)
        {
            if (!IsServer) return;
            TryChillPlayer(other, burst: true);
            TryFreezeItem(other);
        }

        private void OnTriggerStay(Collider other)
        {
            if (!IsServer) return;
            TryChillPlayer(other, burst: false);
        }

        /// <summary>
        /// Warmth drains faster while inside; leaving just stops the Mark calls (the mark lives a quarter
        /// second), which also covers the trigger being proximity-gated off without OnTriggerExit.
        /// </summary>
        private void TryChillPlayer(Collider other, bool burst)
        {
            var player = PlayerComponentsContainer.Of(other);
            var warmth = player != null ? player.Warmth : null;
            if (warmth == null || player.Health.IsDead) return;

            warmth.Server_MarkInFrostAnomaly();
            if (burst) PlayBurst(warmth.NetworkObjectId);
        }

        private void TryFreezeItem(Collider other)
        {
            var frozenItem = other.GetComponentInParent<FrozenItemState>();
            if (frozenItem == null || frozenItem.IsFreezingOrFrozen) return;

            var heldItem = frozenItem.GetComponent<HeldItemBase>();
            if (heldItem != null)
            {
                if (heldItem.IsHeld.Value) return;

                // Dormant items are never frozen (see class doc); guards the one-frame window after waking.
                if (heldItem.IsDormant) return;
            }

            var netObj = frozenItem.GetComponent<NetworkObject>();
            if (netObj == null) return;

            PlayBurst(netObj.NetworkObjectId);
            frozenItem.FreezeInWorldSpaceRpc(Targets.Single(netObj.OwnerClientId, RpcTargetUse.Temp));
        }

        private void PlayBurst(ulong victimNetworkObjectId)
        {
            if (_burstDirector == null) FreezeBurstDirector.TryResolve(_runtimeRegistry.Value, out _burstDirector);
            if (_burstDirector != null) _burstDirector.Server_PlayBurst(victimNetworkObjectId);
        }
    }
}
