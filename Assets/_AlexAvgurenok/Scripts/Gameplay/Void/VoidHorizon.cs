using Avgurenok.API;
using System;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// The black hole's gameplay centre — a point with radii that pulls players in and kills at
    /// the event horizon. It no longer moves on its own: it lives on the Persecutor
    /// (Monster_Persecutor) and sits on the pyramid's Void bone, so it walks, climbs, falls and
    /// stops wherever the monster does. Movement, schedule and mood are PersecutorMonster's job.
    ///
    /// Lifetime:
    /// One monster per leg: StationDirector spawns it behind the station the train just left
    /// and despawns it once the next station's entry gates have shut. The horizon is "active"
    /// (HasBegunGameplay) exactly while it is spawned — every consumer already treats an absent
    /// or inactive horizon as "no threat".
    ///
    /// Why no trigger volume:
    /// A black hole is a point with a radius, not a plane. Every consumer (VoidExposureState,
    /// FX) polls WorldPosition each frame and does its own radius math. The
    /// only lethal check lives in VoidExposureState.
    /// </summary>
    [DefaultExecutionOrder(-50)] // presence must be fresh before any consumer reads it
    [RequireComponent(typeof(NetworkObject))]
    public class VoidHorizon : NetworkBehaviour, IRuntimable
    {
        private const string CenterBoneName = "Void";
        private const string BlackHoleShaderName = "IRON MAW/Black Hole";

        // The pyramid: BlackHoleMarkers keeps it visible as a dot past the far plane, where its mesh is culled.
        private SkinnedMeshRenderer _holeRenderer;

        [Header("Centre")]
        [Tooltip("The pyramid's Void bone. If empty, it is found by name among the children.")]
        [SerializeField] private Transform _center;
        [Tooltip("Monster whose path progress feeds AdvanceDirection/DistanceTravelled. If empty, taken from this object.")]
        [SerializeField] private PersecutorMonster _monster;

        [Header("Radii (meters, from center)")]
        [Tooltip("Beyond this distance the void has no gameplay or FX effect at all.")]
        [SerializeField] private float _awarenessRadius = 400f;

        [Tooltip("Inside this distance, gravitational pull begins acting on players.")]
        [SerializeField] private float _pullStartRadius = 90f;

        [Tooltip("Inside this distance, pull force ramps toward maximum.")]
        [SerializeField] private float _pullFullRadius = 35f;

        [Tooltip("Crossing this distance from center is instant death. Keep this small — " +
                 "it is the event horizon, not a gameplay buffer zone.")]
        [SerializeField] private float _eventHorizonRadius = 8f;


        // ——— Presence ———————————————————————————————————————————————————————————————————————————————————
        [Header("Perception (visual/audio only, never gameplay)")]
        [Tooltip("Decides how present the monster feels to the senses. Hides it during the intro climb.")]
        [SerializeField] private VoidPresence _presence = new();

        [Tooltip("Safety net: real distances at or inside PullStartRadius are always perceived as they are. " +
                 "Over this many extra meters the disguise fades back in, so real danger is never masked.")]
        [SerializeField, Min(1f)] private float _dangerBlendMeters = 40f;

        /// <summary>Finite stand-in for "infinitely far". Finite on purpose: infinity breaks InverseLerp and curves.</summary>
        public const float FarDistance = 100000f;
        private const float MinPresence = 0.001f;
        // ————————————————————————————————————————————————————————————————————————————————————————————————


        /// <summary>Current world position of the void's center point — the pyramid's Void bone.</summary>
        public Vector3 WorldPosition => _center != null ? _center.position : transform.position;

        /// <summary>Forward direction along the path at the monster's own offset — used instead of transform.forward.</summary>
        public Vector3 AdvanceDirection => _monster != null ? _monster.AdvanceDirection : transform.forward;

        /// <summary>Monster's own position along the path, in meters.</summary>
        public float DistanceTravelled => _monster != null ? _monster.PathOffset : 0f;

        [Header("Arrival calm")]
        [Tooltip("Seconds for FX, audio and pull to fade out once the train has arrived at a station.")]
        [SerializeField, Min(0f)] private float _calmFadeSeconds = 3f;

        /// <summary>True once the train is pulling into a station: the monster is Frustrated and harmless.</summary>
        public bool IsAppeased => _monster != null && _monster.State == PersecutorState.Frustrated;

        /// <summary>0 = full threat, 1 = fully calmed. Eases in after arrival so FX/audio fade instead of cutting.</summary>
        public float Calm { get; private set; }

        public float AwarenessRadius => _awarenessRadius;
        public float PullStartRadius => _pullStartRadius;
        public float PullFullRadius => _pullFullRadius;
        public float EventHorizonRadius => _eventHorizonRadius;

        /// <summary>True while the monster is in the world — before spawn and after despawn there is no void.</summary>
        public bool HasBegunGameplay => IsSpawned;

        private readonly Lazy<IRuntimeRegistry> _registry =
            new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        private void Awake()
        {
            if (_monster == null) _monster = GetComponent<PersecutorMonster>();
            if (_center == null) _center = FindDeep(transform, CenterBoneName);
            if (_center == null)
                Debug.LogError($"[{nameof(VoidHorizon)}] '{name}': no '{CenterBoneName}' bone — the pull centre falls back to the root.", this);

            foreach (SkinnedMeshRenderer smr in GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                Material material = smr.sharedMaterial;
                if (material != null && material.shader != null && material.shader.name == BlackHoleShaderName)
                {
                    _holeRenderer = smr;
                    break;
                }
            }
        }

        public override void OnDestroy()
        {
            BlackHoleMarkers.Unregister(_holeRenderer);
            base.OnDestroy();
        }

        private void Update()
        {
            // Runs on every machine: purely local, derived from replicated monster state.
            _presence.Tick(_monster, Time.deltaTime);

            // Arrival (Frustrated) calms the void even while the monster is still standing right behind the train.
            float target = IsAppeased ? 1f : 0f;
            float step = _calmFadeSeconds > 0f ? Time.deltaTime / _calmFadeSeconds : 1f;
            Calm = Mathf.MoveTowards(Calm, target, step);
        }

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            _presence.Reset();
            Calm = 0f;
            BlackHoleMarkers.Register(_holeRenderer);
            _registry.Value.Register(this);
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            BlackHoleMarkers.Unregister(_holeRenderer);
            if (_registry.IsValueCreated)
                _registry.Value.Unregister(this);
        }

        /// <summary>
        /// Converts a REAL distance to the void into the distance the senses should believe.
        /// For visuals and audio only; gameplay (pull, lethal check) must keep using real distances.
        /// Works for any distance: player to void, train to void, light to void.
        /// Never returns less than the real distance.
        /// </summary>
        public float Perceive(float realDistance)
        {
            realDistance = Mathf.Max(0f, realDistance);

            // Never mask real danger: near the pull zone the senses always get the truth.
            float danger = 1f - Mathf.InverseLerp(_pullStartRadius, _pullStartRadius + _dangerBlendMeters, realDistance);
            // Calm fades even the real-danger floor: after arrival nothing here may sound or look threatening.
            float presence = Mathf.Max(_presence.Value, danger) * (1f - Calm);

            if (presence <= MinPresence) return FarDistance;
            return Mathf.Min(realDistance / presence, FarDistance);
        }

        /// <summary>Convenience: perceived distance from a world point to the void's center.</summary>
        public float PerceiveFrom(Vector3 point) => Perceive(Vector3.Distance(point, WorldPosition));

        private static Transform FindDeep(Transform root, string boneName)
        {
            if (root.name == boneName) return root;
            foreach (Transform child in root)
            {
                Transform found = FindDeep(child, boneName);
                if (found != null) return found;
            }
            return null;
        }

        /// <summary>
        /// Wire spheres for all four radii around the actual centre — works in Play Mode too, so
        /// you can watch the rings travel with the monster. Outermost→innermost: awareness (dim
        /// gray-blue) → pull start (yellow) → pull full (orange) → event horizon (red).
        /// </summary>
        private void OnDrawGizmosSelected()
        {
            Vector3 center = WorldPosition;

            DrawRadiusGizmo(center, _awarenessRadius, new Color(0.4f, 0.6f, 1f, 0.25f));
            DrawRadiusGizmo(center, _pullStartRadius, new Color(1f, 0.85f, 0.2f, 0.35f));
            DrawRadiusGizmo(center, _pullFullRadius, new Color(1f, 0.5f, 0.1f, 0.45f));
            DrawRadiusGizmo(center, _eventHorizonRadius, new Color(1f, 0.1f, 0.1f, 0.6f));
        }

        private static void DrawRadiusGizmo(Vector3 center, float radius, Color color)
        {
            if (radius <= 0f) return;
            Gizmos.color = color;
            Gizmos.DrawWireSphere(center, radius);
        }
    }
}
