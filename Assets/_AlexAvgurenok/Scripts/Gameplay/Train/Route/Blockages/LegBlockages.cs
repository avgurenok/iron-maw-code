using System.Collections.Generic;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Planned blockages of one built leg (data on `Leg_NN/Blockages`, one marker child per blockage so the world
    /// fingerprint covers them). Built identically on every machine; only the server spawns the networked TrackBlockage
    /// at each marker (StationDirector.Blockages).
    /// </summary>
    public sealed class LegBlockages : MonoBehaviour
    {
        public const string RootName = "Blockages";

        private readonly List<TrackBlockagePlan> _plans = new();
        private readonly List<Transform> _markers = new();

        public int Leg { get; private set; }
        public int Count => _plans.Count;
        public TrackBlockagePlan Plan(int index) => _plans[index];

        /// <summary>World pose of a blockage: on the rails, facing along the track.</summary>
        public Pose WorldPose(int index) => new(_markers[index].position, _markers[index].rotation);

        public void Setup(int leg, List<TrackBlockagePlan> plans)
        {
            Leg = leg;
            _plans.Clear();
            _markers.Clear();
            for (int i = 0; i < plans.Count; i++)
            {
                TrackBlockagePlan plan = plans[i];
                var marker = new GameObject($"Blockage_{i}_{plan.Kind}").transform;
                marker.SetParent(transform, false);
                marker.SetLocalPositionAndRotation(plan.Position, Quaternion.Euler(0f, plan.TrackYaw, 0f));
                _plans.Add(plan);
                _markers.Add(marker);
            }
        }

        private void OnDrawGizmos()
        {
            Gizmos.color = new Color(1f, 0.4f, 0.1f, 0.9f);
            foreach (Transform marker in _markers)
                if (marker != null) Gizmos.DrawWireCube(marker.position + Vector3.up * 3f, new Vector3(8f, 6f, 16f));
        }
    }
}
