using System;
using Avgurenok.API;
using Unity.Netcode.Components;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Crew "cage" during station sequences (entering/leaving the gates). Enabled on every machine from
    /// StationDirector's replicated flag, since player movement is owner-authoritative. The roof and its
    /// ladder stay usable: the walls hug every walkable edge of the train (roof rails, door-step pocket,
    /// porch), so a rider cannot leave it. When locked, a local player outside the train and outside the
    /// walls is mustered aboard at once (the walls would shut them out). A player off every boarding zone
    /// but inside the walls (fell into the gap under the train) is mustered only after _strandedGrace of
    /// continuous absence, so a stumble never teleports. "Aboard" = inside a boarding zone; the zone
    /// covers every step, porch and roof surface (see LocomotiveRigBuilder.BuildBoardingZone).
    ///
    /// Independently, a player falling _fallOutDepth below the train is returned aboard, since there is
    /// nothing past the world segments. Inside an altar well shaft that happens only near its floor.
    ///
    /// Walls are on Ignore Raycast: solid for CharacterController and items, invisible to interaction
    /// rays and the camera. Geometry is built by LocomotiveRigBuilder.
    /// </summary>
    [DisallowMultipleComponent]
    public class TrainCrewCage : MonoBehaviour
    {
        [SerializeField, RequiredValue] private TrainAuthority _train;
        [SerializeField] private Collider[] _walls = Array.Empty<Collider>();

        [Header("Muster")]
        [Tooltip("Muster points (feet), by priority. The first ones are the rear porch: each player starts from their own, " +
                 "so two players teleported in the same frame on different machines don't overlap.")]
        [SerializeField] private Transform[] _musterPoints = Array.Empty<Transform>();
        [SerializeField, Min(1)] private int _porchPointCount = 3;
        [Tooltip("Outer extent of the walls in locomotive local space (x, z; y unused). Off the train and beyond it = shut out.")]
        [SerializeField] private Vector3 _cageMin = new(-3.6f, -2f, -11.3f);
        [SerializeField] private Vector3 _cageMax = new(3.6f, 8f, 9.9f);
        [SerializeField, Min(0.1f)] private float _recheckInterval = 0.25f;
        [Tooltip("A player off every boarding zone but inside the walls is mustered only after this many continuous seconds.")]
        [SerializeField, Min(0.5f)] private float _strandedGrace = 2f;

        [Header("Fall Guard")]
        [Tooltip("How far below the train (m) a player counts as fallen out of the world and is returned aboard.")]
        [SerializeField, Min(5f)] private float _fallOutDepth = 40f;
        [Tooltip("Inside an altar well the fall is part of the place: the player is returned only this far (m) above its floor.")]
        [SerializeField, Min(1f)] private float _wellFloorMargin = 20f;

        // Farther than this from the locomotive (m) and not aboard = left behind, not just stepped off.
        private const float LeftBehindDistance = 25f;

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private readonly Collider[] _overlap = new Collider[8];
        private PlayerComponentsContainer _localPlayer;
        private float _nextRecheck;
        private float _strandedSince = -1f;
        private int _playerMask;

        public bool IsLocked { get; private set; }

        private void Awake()
        {
            _playerMask = LayerMask.GetMask("DefaultPlayer");
            ApplyWalls(false);
        }

        /// <summary>Called by StationDirector on every machine when the replicated flag changes.</summary>
        public void SetLocked(bool locked)
        {
            if (IsLocked == locked) return;
            IsLocked = locked;
            _strandedSince = -1f;

            // Muster before raising walls: a player outside them would be shut out.
            if (locked) CheckLocalPlayer();
            ApplyWalls(locked);
            _nextRecheck = Time.time + _recheckInterval;
        }

        private void ApplyWalls(bool enabled)
        {
            foreach (Collider wall in _walls)
                if (wall != null) wall.enabled = enabled;
        }

        private void Update()
        {
            PlayerComponentsContainer player = ResolveLocalPlayer();
            if (player == null) return;
            // A ghost's body is "claimed" (dead) but walks: only the fall guard applies to it, never the muster.
            bool ghost = player.Ghost != null && player.Ghost.IsGhost;
            if (player.VoidExposure.IsBodyClaimed && !ghost) return;

            if (ghost)
            {
                if (HasFallenOut(player.Root.position) && Owner_PlaceAnywhereAboard(player))
                    Debug.Log($"[{nameof(TrainCrewCage)}] Local ghost fell out of the world — back on the train.", this);
                return;
            }

            if (HasFallenOut(player.Root.position))
            {
                // At a station (altar well fall) the shared respawn zone takes the player, not the train.
                // Remnants never ride back up: they drop down the shaft and the altar sells them.
                if (InAnyWell(player.Root.position))
                {
                    int sold = player.HeldItems.Owner_DropSellables();
                    if (sold > 0) Debug.Log($"[{nameof(TrainCrewCage)}] Well fall: {sold} sellable item(s) dropped for the altar.", this);
                }
                if (player.VoidExposure.Owner_TryReturnToStationZone()) return;
                Debug.Log($"[{nameof(TrainCrewCage)}] 🪂 Local player fell out of the world — back on the train.", this);
                TeleportAboard(player);
                return;
            }

            if (IsLocked && Time.time >= _nextRecheck)
            {
                _nextRecheck = Time.time + _recheckInterval;
                CheckLocalPlayer();
            }
        }

        /// <summary>
        /// Aboard: nothing to do. Off the train and outside the walls: muster now. Off the train but inside the walls:
        /// muster once _strandedGrace has passed without touching a boarding zone again.
        /// </summary>
        private void CheckLocalPlayer()
        {
            PlayerComponentsContainer player = ResolveLocalPlayer();
            if (player == null || player.VoidExposure.IsBodyClaimed) return;

            if (IsAboard(player))
            {
                _strandedSince = -1f;
                return;
            }

            if (_strandedSince < 0f) _strandedSince = Time.time;
            if (IsInsideWalls(player.Root.position) && Time.time - _strandedSince < _strandedGrace) return;

            _strandedSince = -1f;
            MusterLocalPlayer();
        }

        private bool IsInsideWalls(Vector3 worldPosition)
        {
            Vector3 local = _train.transform.InverseTransformPoint(worldPosition);
            return local.x >= _cageMin.x && local.x <= _cageMax.x
                && local.z >= _cageMin.z && local.z <= _cageMax.z
                && local.y >= _cageMin.y && local.y <= _cageMax.y;
        }

        /// <summary>Below the fall-out depth; inside an altar well shaft only once _wellFloorMargin above its floor.</summary>
        private bool HasFallenOut(Vector3 position)
        {
            if (position.y >= _train.transform.position.y - _fallOutDepth) return false;

            foreach (AltarWell well in _registry.Value.GetAll<AltarWell>())
                if (well != null && well.ContainsColumn(position, 0.5f))
                    return position.y < well.FloorY + _wellFloorMargin;
            return true;
        }

        private bool InAnyWell(Vector3 position)
        {
            foreach (AltarWell well in _registry.Value.GetAll<AltarWell>())
                if (well != null && well.ContainsColumn(position, 0.5f)) return true;
            return false;
        }

        /// <summary>Owner: if the local player is alive and outside the safe volume, teleport to a muster point.</summary>
        public void MusterLocalPlayer()
        {
            PlayerComponentsContainer player = ResolveLocalPlayer();
            if (player == null || player.VoidExposure.IsBodyClaimed) return;
            if (IsAboard(player)) return;
            if (TryMusterLeftBehindToZone(player)) return;

            TeleportAboard(player);
        }

        /// <summary>
        /// The train starts arriving and this player is alive but far outside it (left behind on the leg): they come back
        /// in the station's shared respawn zone, not on the train. True when handled (moved, already in the station, or
        /// waiting for the station interior to stream in); false when the normal muster aboard applies.
        /// </summary>
        private bool TryMusterLeftBehindToZone(PlayerComponentsContainer player)
        {
            if (!_registry.Value.TryGetFirst(out StationDirector director) || director.Phase != StationPhase.Arriving) return false;
            Vector3 position = player.Root.position;
            if (Vector3.Distance(position, _train.transform.position) <= LeftBehindDistance) return false;

            StationSite site = director.GetSite(director.StationIndex);
            if (site != null && site.IsComplete && site.Contains(position)) return true; // already in the station
            if (site == null || !site.HasParts(StationParts.Interior)) return true; // retried by the recheck

            if (!player.VoidExposure.Owner_TryReturnToStationZone()) return false;
            Debug.Log($"[{nameof(TrainCrewCage)}] Local player was left behind: back in the station respawn zone.", this);
            return true;
        }

        /// <summary>
        /// On the train: riding an anchor, or inside a boarding zone (a ladder climb and a trigger event not yet
        /// delivered both count). The zone covers every walkable surface, so no height or side limit applies.
        /// </summary>
        public bool IsAboard(PlayerComponentsContainer player)
            => player.TrainPassenger.CurrentAnchor != null || _train.IsInsideAnyBoardingZone(player.Root.position);

        /// <summary>
        /// Owner: unconditionally return the player to a muster point, even if the body is claimed by the void.
        /// Used by the dev auto-respawn (VoidExposureState) after death.
        /// </summary>
        public void Owner_ReturnAboard(PlayerComponentsContainer player)
        {
            if (player != null) TeleportAboard(player);
        }

        /// <summary>
        /// Owner: a random free muster point (porch or interior), for a ghost appearing or returning (T). False when
        /// there are no points.
        /// </summary>
        public bool Owner_PlaceAnywhereAboard(PlayerComponentsContainer player)
        {
            if (player == null || _musterPoints.Length == 0) return false;
            int start = UnityEngine.Random.Range(0, _musterPoints.Length);
            Transform chosen = null;
            for (int i = 0; i < _musterPoints.Length && chosen == null; i++)
            {
                Transform point = _musterPoints[(start + i) % _musterPoints.Length];
                if (point != null && !IsOccupied(point.position, player)) chosen = point;
            }
            if (chosen == null) chosen = _musterPoints[start];
            if (chosen == null) return false;
            TeleportAboard(player, chosen.position);
            return true;
        }

        /// <summary>Owner: put the player at an exact spot on the train and board the car under it (coffin revive).</summary>
        public void Owner_PlaceAboardAt(PlayerComponentsContainer player, Vector3 feet)
        {
            if (player != null) TeleportAboard(player, feet);
        }

        private void TeleportAboard(PlayerComponentsContainer player)
        {
            if (_musterPoints.Length == 0) return;
            TeleportAboard(player, PickMusterPoint(player));
        }

        private void TeleportAboard(PlayerComponentsContainer player, Vector3 target)
        {
            if (player.LadderClimb.IsClimbing) player.LadderClimb.Owner_TearOffLadder();

            Transform root = player.Root;
            CharacterController cc = player.CharacterController;

            cc.enabled = false;
            root.position = target;
            cc.enabled = true;
            player.PlayerController.ResetVelocities();
            Physics.SyncTransforms();

            TrainCarAnchor anchor = _train.ResolveBestAnchorAt(target);
            if (anchor != null) player.TrainPassenger.Board(anchor);

            // Face the station (station -X), not the dark field beyond the track.
            if (_registry.Value.TryGetFirst(out StationDirector director) && director.GetSite(director.StationIndex) is { } site)
                player.CameraController.Owner_FaceTowards(target - site.transform.right * 10f);

            // Observers shouldn't see the player glide through the air from the platform to the porch.
            if (root.TryGetComponent(out NetworkTransform nt) && nt.enabled && nt.CanCommitToTransform)
                nt.Teleport(target, root.rotation, root.localScale);

            Debug.Log($"[{nameof(TrainCrewCage)}] 🚂 Mustered local player aboard at {target}.", this);
        }

        private Vector3 PickMusterPoint(PlayerComponentsContainer self)
        {
            int porch = Mathf.Clamp(_porchPointCount, 1, _musterPoints.Length);
            int preferred = (int)(self.OwnerClientId % (ulong)porch);

            for (int i = 0; i < _musterPoints.Length; i++)
            {
                // Own porch point, then other porch points, then the interior in order.
                int index = i < porch ? (preferred + i) % porch : i;
                Transform point = _musterPoints[index];
                if (point != null && !IsOccupied(point.position, self)) return point.position;
            }
            return _musterPoints[preferred].position;
        }

        private bool IsOccupied(Vector3 feet, PlayerComponentsContainer self)
        {
            CharacterController cc = self.CharacterController;
            float r = cc.radius;
            Vector3 bottom = feet + Vector3.up * (r + 0.05f);
            Vector3 top = feet + Vector3.up * Mathf.Max(r + 0.05f, cc.height - r);
            int n = Physics.OverlapCapsuleNonAlloc(bottom, top, r, _overlap, _playerMask, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < n; i++)
                if (PlayerComponentsContainer.Of(_overlap[i]) != self) return true;
            return false;
        }

        private PlayerComponentsContainer ResolveLocalPlayer()
        {
            if (_localPlayer != null && _localPlayer.IsSpawned) return _localPlayer;
            _localPlayer = null;
            if (!ServiceLocator.TryResolve(out IRuntimeRegistry _)) return null;

            foreach (PlayerComponentsContainer player in _registry.Value.GetAll<PlayerComponentsContainer>())
                if (player != null && player.IsSpawned && player.IsOwner)
                    return _localPlayer = player;
            return null;
        }

#if UNITY_EDITOR
        public void EditorSetup(TrainAuthority train, Collider[] walls, Vector3 cageMin, Vector3 cageMax, Transform[] musterPoints, int porchPoints)
        {
            _train = train;
            _walls = walls;
            _cageMin = cageMin;
            _cageMax = cageMax;
            _musterPoints = musterPoints;
            _porchPointCount = porchPoints;
        }
#endif
    }
}
