using Avgurenok.API;
using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// The one place that decides what this player stands on. Priority:
    /// ladder (Metal) → train floor (TrainSurfaceZone, default Metal) → GroundSurfaceTag / material binding under the
    /// footprint (unless it is plain Snow) → bare track bed between the rails → bound Snow → unbound solid support
    /// (`_unboundSurface`, Concrete: shop plinths, props) → Snow only in mid-air. Snow means real, bound snow ground.
    /// Lives on the player root (feet = root position); reach it via PlayerComponentsContainer.GroundSurface.
    /// </summary>
    public class PlayerGroundSurface : MonoBehaviour
    {
        [SerializeField, RequiredValue] private GroundSurfaceMaterialsSO _materials;

        [Header("Track")]
        [Tooltip("Surface between the rails outside stations (rail tiles have no colliders).")]
        [SerializeField] private GroundSurface _trackSurface = GroundSurface.Concrete;
        [Tooltip("Half the sleeper width, meters, measured from the track axis.")]
        [SerializeField, Min(0f)] private float _trackHalfWidth = 1.5f;
        [Tooltip("Max height of the feet above/below the track axis that still counts as on the track.")]
        [SerializeField, Min(0f)] private float _trackMaxHeight = 0.75f;

        [Tooltip("Surface for solid ground whose material is not bound in GroundSurfaceMaterials (plinths, props). " +
                 "Snow is never a fallback: snow sound and footprints need a Snow-bound material or tag.")]
        [SerializeField] private GroundSurface _unboundSurface = GroundSurface.Concrete;

        private LadderClimbController _ladder;
        private CharacterController _body;
        private TrainAuthority _train;
        private TrainPath _track;

        private readonly Lazy<IRuntimeRegistry> _registry =
            new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        private IDisposable _trainSubscription;
        private IDisposable _trackSubscription;

        public GroundSurface Current => Resolve(transform.position);

        private void Awake()
        {
            var player = PlayerComponentsContainer.Of(this);
            _ladder = player.LadderClimb;
            _body = player.CharacterController;
        }

        private void OnEnable()
        {
            _trainSubscription = _registry.Value.Slot<TrainAuthority>().Bind(train => { _train = train; return () => _train = null; });

            _trackSubscription = _registry.Value.Slot<TrainPath>().Bind(track => { _track = track; return () => _track = null; });
        }

        private void OnDisable()
        {
            _trainSubscription?.Dispose();
            _trackSubscription?.Dispose();
        }

        public GroundSurface Resolve(Vector3 feet)
        {
            if (_ladder != null && _ladder.IsClimbing) return GroundSurface.Metal;
            if (_train != null && _train.TryGetFloorSurfaceAt(feet, out GroundSurface floor)) return floor;
            float radius = _body != null ? _body.radius : 0.3f;
            // Snow-bound ground runs right under the rails, so the track check overrides it.
            bool probed = GroundSurfaceProbe.TryProbe(feet, radius, _materials, out GroundSurface ground, out bool supported);
            if (probed && ground != GroundSurface.Snow) return ground;
            if (IsOnTrack(feet)) return _trackSurface;
            return probed || !supported ? GroundSurface.Snow : _unboundSurface;
        }

        private bool IsOnTrack(Vector3 feet)
            => _track != null
               && _track.TryGetAxisDistance(feet, out float distance, out float axisHeight)
               && distance <= _trackHalfWidth
               && Mathf.Abs(feet.y - axisHeight) <= _trackMaxHeight;
    }
}
