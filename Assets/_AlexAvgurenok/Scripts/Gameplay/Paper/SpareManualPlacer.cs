using Avgurenok.API;
using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Server: a spare contributor manual stuck to the cab wall at the start of every run, so a crew that lost (or
    /// burned) every handed-out copy can still read the rules. Spawned once per train; the train is recreated on restart.
    /// </summary>
    [RequireComponent(typeof(TrainAuthority))]
    public class SpareManualPlacer : NetworkBehaviour
    {
        [SerializeField, RequiredValue] private PaperSheet _sheetPrefab;
        [Tooltip("Pose of the sheet on the cab wall: +Z = away from the wall (the printed side), +Y = page top. " +
                 "Placed by IRON MAW/Route/Setup Leg Rules.")]
        [SerializeField, RequiredValue] private Transform _spot;
        [Tooltip("Frames to wait after spawn so the train anchors are registered.")]
        [SerializeField, Min(0)] private int _delayFrames = 10;
        [Tooltip("Probe from this far in front of the spot back onto the wall, m.")]
        [SerializeField, Min(0.05f)] private float _probeLength = 0.4f;
        [Tooltip("Gap between the wall and the sheet, m.")]
        [SerializeField, Min(0f)] private float _lift = 0.006f;

        private int _framesLeft = -1;

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            if (IsServer) _framesLeft = _delayFrames;
        }

        private void Update()
        {
            if (_framesLeft < 0 || !IsSpawned) return;
            if (_framesLeft-- > 0) return;
            _framesLeft = -1;
            Server_Place();
        }

        private void Server_Place()
        {
            if (_sheetPrefab == null || _spot == null) return;
            var train = GetComponent<TrainAuthority>();
            TrainCarAnchor anchor = train.ResolveBestAnchorAt(_spot.position);
            if (anchor == null) anchor = GetComponentInChildren<TrainCarAnchor>();

            // Onto the drawn wall, not the box collider behind it (StickSurface), like a player's stick.
            Vector3 position = _spot.position;
            Vector3 normal = _spot.forward;
            var ray = new Ray(position + normal * _probeLength, -normal);
            if (Physics.Raycast(ray, out RaycastHit hit, _probeLength * 2f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            {
                position = hit.point;
                StickSurface surface = hit.collider.GetComponentInParent<StickSurface>();
                if (surface != null && surface.Raycast(ray, hit.distance + 0.2f, out Vector3 drawn, out Vector3 drawnNormal, out _))
                {
                    position = drawn;
                    normal = drawnNormal;
                }
            }
            else Debug.LogWarning($"[{nameof(SpareManualPlacer)}] No cab wall behind the spare manual spot: it floats at the spot.", this);

            // Same frame as a player's stick (PaperSheet.TryFindStickSpot): forward = page top, up = wall normal.
            Vector3 top = Vector3.ProjectOnPlane(_spot.up, normal).normalized;
            Quaternion rotation = Quaternion.LookRotation(top, normal);
            var content = new PaperContent { Kind = PaperKind.Manual, Seed = Random.Range(1, int.MaxValue) };
            PaperSheet sheet = PaperSheet.Server_SpawnStuckToTrain(_sheetPrefab.GetComponent<NetworkObject>(), content, anchor,
                position + normal * _lift, rotation);
            if (sheet != null) Debug.Log($"[{nameof(SpareManualPlacer)}] Spare manual stuck in the cab.", this);
        }

#if UNITY_EDITOR
        public void EditorSetup(PaperSheet sheetPrefab, Transform spot)
        {
            _sheetPrefab = sheetPrefab;
            _spot = spot;
        }
#endif
    }
}
