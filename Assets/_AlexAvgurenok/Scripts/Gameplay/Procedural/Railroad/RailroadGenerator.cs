using System;
using System.Collections;
using System.Collections.Generic;
using Avgurenok.API;
using UnityEngine;
using UnityEngine.Rendering;
using WSMGameStudio.Splines;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Generation step for the railroad with stations. The endless world is a chain:
    /// Station 0 (start, dead end) -> Leg 0 -> Station 1 -> Leg 1 -> Station 2 -> ...
    /// A station occupies one straight tile; a leg is the RailRouteLayout tiles between stations. The grid is
    /// world-wide and never heads backward, so pieces never overlap. Leg lengths come from LegSchedule.
    ///
    /// Only the current station, the leg ahead, and the next station are alive. When the entry gate closes behind
    /// the train, StationDirector calls ReleaseThrough and RequestBuiltThrough (streamed within _frameBudgetMs).
    /// Every machine builds the same pieces from the seed; only the station index goes over the network.
    ///
    /// The start chain (S0, L0, S1) is built synchronously inside ProceduralWorldDirector.Build, matching the
    /// editor preview. The grid is anchored so the train stands at station 0's stop point (see StopZ).
    /// </summary>
    public class RailroadGenerator : MonoBehaviour
    {
        private const string LegStreamPrefix = "Railroad.Leg";
        private const string StationStreamPrefix = "Stations.";
        private const string CoastJogStreamPrefix = "Coast.Jog";
        private const string ShopStreamPrefix = "Shop.";
        private const string ColorStreamPrefix = "StationColor.";

        [SerializeField, RequiredValue] private ProceduralWorldDirector _director;
        [SerializeField, RequiredValue] private RailTileSetSO _tileSet;
        [SerializeField, RequiredValue] private StationKitSO _stationKit;

        [Header("Anchor")]
        [Tooltip("Train the start station is built around (its pose at scene load).")]
        [SerializeField, RequiredValue] private Transform _train;
        [Tooltip("Distance from the train root to its nose, m (Pilot at Cowcatcher is 9.05).")]
        [SerializeField] private float _trainNoseOffset = 9.05f;
        [Tooltip("Minimum distance from a stopped train's nose to the exit gate doors, m (short halls).")]
        [SerializeField, Min(0.5f)] private float _stopBeforeExitDoor = 3f;
        [Tooltip("Where a stopped train's root stands along the hall: 0 = entry end, 1 = exit end.")]
        [SerializeField, Range(0f, 1f)] private float _stopAlongHall = 0.25f;
        [Tooltip("Free coal box along the platform from a stopped train's root, m: by the rear porch where the crew gets off.")]
        [SerializeField] private float _coalBoxFromTrainRoot = -9.5f;

        [Header("Layout")]
        [SerializeField] private RailRouteLayout.Settings _layout = RailRouteLayout.Settings.Default;

        [Header("Authored leg loot")]
        [Tooltip("Same asset as StationDirector's: authored pickups get forest-free zones and their crates from here.")]
        [SerializeField] private LegRulesSO _legRules;
        [Tooltip("Crate for InCrate loot entries (kit Shop_CoalBox module).")]
        [SerializeField] private ShopCoalBox _lootCratePrefab;
        [Tooltip("Mast for MarkWithBeacon entries (the station portal BeaconMast), shrunk by _lootBeaconScale.")]
        [SerializeField] private GameObject _lootBeaconPrefab;
        [SerializeField, Range(0.3f, 1f)] private float _lootBeaconScale = 0.65f;
        [Tooltip("Beacon distance from its pickup, farther from the track (on the pickup's side), m.")]
        [SerializeField, Min(0f)] private float _lootBeaconOffset = 4f;
        [Tooltip("Forest-free radius around the beacon foot, m.")]
        [SerializeField, Min(0f)] private float _lootBeaconClearRadius = 3f;

        [Header("Coast")]
        [SerializeField] private CoastSettings _coast = CoastSettings.Default;
        [Tooltip("Bank slope from land down to the ice (shore tiles, submesh 1).")]
        [SerializeField, RequiredValue] private Material _bankMaterial;
        [SerializeField, RequiredValue] private FrozenLake _lake;

        [Header("Legs")]
        [SerializeField] private LegSchedule _legs = LegSchedule.Default;

        [Header("Stations")]
        [SerializeField] private StationShape _stations = StationShape.Default;

        [Header("Power Line")]
        [Tooltip("Pylons + wires along every leg, facade to facade. Empty = no power line.")]
        [SerializeField, OptionalValue] private PowerLineKitSO _powerLine;

        [Header("Forest")]
        [Tooltip("Trees, undergrowth and oddities on the land of every leg. Empty = bare snow.")]
        [SerializeField, OptionalValue] private ForestKitSO _forest;

        [Header("Landmarks")]
        [Tooltip("Points of interest with richer loot (spike field, wreck, ...), leg 1 and on. Empty = none.")]
        [SerializeField, OptionalValue] private LandmarkKitSO _landmarks;

        [Header("Frost fields")]
        [Tooltip("Big ice fields (frost anomalies) in the forest, leg 1 and on. Empty = none.")]
        [SerializeField, OptionalValue] private FrostFieldKitSO _frostFields;

        [Header("Streaming")]
        [Tooltip("Milliseconds per frame allowed for instantiating the next piece.")]
        [SerializeField, Min(0.5f)] private float _frameBudgetMs = 3f;

        // Chain slots are pure data, no scene objects.
        private sealed class StationSlot
        {
            public int Index;
            public StationKind Kind;
            public Vector2Int Cell;
            public StationPlan Plan;
        }

        private sealed class LegSlot
        {
            public int Index;
            public float TargetMeters;
            public List<RailRouteLayout.Placement> Placements;
        }

        private enum PieceKind : byte { Station, Leg }

        private sealed class TrackRowInfo
        {
            public int MinX = int.MaxValue;
            public int MaxX = int.MinValue;
            public int EntryX;
        }

        private sealed class Piece
        {
            public PieceKind Kind;
            public int Index;
            public Transform Root;
            public readonly List<Spline> Splines = new();
            public StationSite Site;
            public LegBlockages Blockages;
        }

        private readonly List<StationSlot> _stationSlots = new();
        private readonly List<LegSlot> _legSlots = new();
        private readonly List<Piece> _pieces = new(); // alive pieces in travel order
        private readonly List<Spline> _orderedSplines = new();
        private readonly Dictionary<int, TrackRowInfo> _trackRows = new();
        private readonly Dictionary<int, int> _jogFills = new(); // grid line -> land up to this corner column
        private int _maxTrackRow = -1;
        private TrackField _trackField;

        private RNGManager _rng;
        private CoastLayout _coastLayout;
        private CoastMeshes _coastMeshes;
        private CoastMeshes _shortShoreMeshes; // thin bank tiles of the tutorial leg
        private CoastMeshes _trimMeshes;       // trimmed track tiles of the tutorial leg
        private readonly List<Mesh> _clippedMeshes = new(); // tutorial station rows cut at their leg-side facade
        private Material _groundMaterial;
        private Transform _root;

        // Train pose at the FIRST generation anchors the grid. On restart the scene train is already destroyed
        // and replaced by a fresh prefab copy, so _train can't be trusted; use this snapshot.
        private bool _anchorCaptured;
        private Vector3 _anchorPosition;
        private Quaternion _anchorRotation = Quaternion.identity;
        private int _builtStations = -1;      // S0..S(_builtStations) are built (or already released)
        private int _releasedThrough = -1;    // S0..S(n) and L0..L(n) are released
        private int _targetStation = -1;
        private int _firstLeg;                // pieces before S(_firstLeg) are planned as data only, never built
        private Coroutine _streaming;

        public bool IsGenerated { get; private set; }
        public RailTileSetSO TileSet => _tileSet;
        public StationKitSO StationKit => _stationKit;
        public int ReleasedThrough => _releasedThrough;

        /// <summary>Train pose at the first generation; a fresh train is placed here on game restart.</summary>
        public Vector3 TrainStartPosition { get { CaptureAnchor(); return _anchorPosition; } }
        public Quaternion TrainStartRotation { get { CaptureAnchor(); return _anchorRotation; } }

        /// <summary>Splines of all alive pieces in travel order; TrainPath builds its path from them at start.</summary>
        public IReadOnlyList<Spline> OrderedSplines
        {
            get { EnsureGenerated(); return _orderedSplines; }
        }

        /// <summary>A piece (leg or station) finished building; passes its splines in travel order. Fires on every machine.</summary>
        public event Action<IReadOnlyList<Spline>> TrackExtended;

        /// <summary>Lazy entry for consumers (TrainPath), so Awake order doesn't matter.</summary>
        public void EnsureGenerated()
        {
            if (IsGenerated) return;
            if (_director != null) _director.EnsureBuilt();
        }

        public int FirstLeg => _firstLeg;

        /// <param name="firstLeg">Build the chain from S(firstLeg): earlier pieces are planned (same seed, same
        /// layout) but not instantiated. 0 in game; higher values preview a later leg.</param>
        public void Generate(RNGManager rng, int firstLeg = 0)
        {
            if (IsGenerated) return;
            CaptureAnchor();
            IsGenerated = true;
            _rng = rng;
            _firstLeg = Mathf.Max(0, firstLeg);

            StationSlot start = GetStationSlot(0);
            (Vector3 origin, Quaternion frame) = ResolveRouteFrame(start.Plan);
            _root = new GameObject("Railroad (generated)").transform;
            _root.SetParent(transform, false);
            _root.SetPositionAndRotation(origin, frame);

            _coastLayout = new CoastLayout(_coast, rng, TrackRowAt, IsNarrowLine);
            _coastMeshes = new CoastMeshes(_tileSet.TileSize, _coast);
            if (_coast.NarrowFirstLeg)
            {
                _shortShoreMeshes = new CoastMeshes(_tileSet.TileSize, _coast, _coast.NarrowShoreWidth);
                _trimMeshes = new CoastMeshes(_tileSet.TileSize, _coast, 0f, _coast.TrimWidth);
            }
            MeshRenderer groundRenderer = _tileSet.Ground != null ? _tileSet.Ground.GetComponentInChildren<MeshRenderer>() : null;
            _groundMaterial = groundRenderer != null ? groundRenderer.sharedMaterial : null;
            if (_lake != null) _lake.Setup(_root, _coast.LakeDepth);

            _targetStation = _firstLeg + 1;
            RunToCompletion(BuildPieces(StreamingBudget.Unlimited));

            Debug.Log($"[{nameof(RailroadGenerator)}] 🛤️ Chain built: station {_firstLeg} ({GetStationSlot(_firstLeg).Plan.Style}), " +
                      $"leg {_firstLeg} {_legSlots[_firstLeg].Placements.Count} tiles / target {_legSlots[_firstLeg].TargetMeters:F0} m, station {_firstLeg + 1}.", this);
        }

        private void CaptureAnchor()
        {
            if (_anchorCaptured || _train == null) return;
            _anchorCaptured = true;
            _anchorPosition = _train.position;
            _anchorRotation = _train.rotation;
        }

        /// <summary>
        /// Tear down the whole world and return to the never-built state so the next Generate(rng) rebuilds the start
        /// chain. Needed for in-place restart (Game is not unloaded). The root is deactivated immediately, destroyed at frame end.
        /// </summary>
        public void ResetWorld()
        {
            if (_streaming != null) StopCoroutine(_streaming);
            _streaming = null;

            if (_root != null)
            {
                _root.gameObject.SetActive(false);
                if (Application.isPlaying) Destroy(_root.gameObject);
                else DestroyImmediate(_root.gameObject);
            }
            _root = null;

            _coastMeshes?.Dispose();
            _coastMeshes = null;
            _shortShoreMeshes?.Dispose();
            _shortShoreMeshes = null;
            _trimMeshes?.Dispose();
            _trimMeshes = null;
            foreach (Mesh mesh in _clippedMeshes)
            {
                if (mesh == null) continue;
                if (Application.isPlaying) Destroy(mesh);
                else DestroyImmediate(mesh);
            }
            _clippedMeshes.Clear();
            _coastLayout = null;
            if (_lake != null) _lake.Clear();
            _trackRows.Clear();
            _jogFills.Clear();
            _maxTrackRow = -1;
            _trackField?.Clear();

            _pieces.Clear();
            _orderedSplines.Clear();
            _stationSlots.Clear();
            _legSlots.Clear();
            _builtStations = -1;
            _releasedThrough = -1;
            _targetStation = -1;
            _firstLeg = 0;
            _rng = null;
            IsGenerated = false;
        }

        /// <summary>Build the world through stationIndex inclusive (streamed; immediate in edit mode).</summary>
        public void RequestBuiltThrough(int stationIndex)
        {
            if (!IsGenerated || stationIndex <= _targetStation) return;
            _targetStation = stationIndex;

            if (!Application.isPlaying)
            {
                RunToCompletion(BuildPieces(StreamingBudget.Unlimited));
                return;
            }
            if (_streaming == null)
                _streaming = StartCoroutine(StreamRoutine());
        }

        public bool IsBuiltThrough(int stationIndex) => _builtStations >= stationIndex;

        /// <summary>
        /// Release everything behind station stationIndex + 1 (stations and legs 0..stationIndex).
        /// Roots are deactivated immediately; objects are destroyed over several frames.
        /// </summary>
        public void ReleaseThrough(int stationIndex)
        {
            if (stationIndex <= _releasedThrough) return;
            _releasedThrough = stationIndex;

            for (int i = _pieces.Count - 1; i >= 0; i--)
                if (_pieces[i].Index <= stationIndex) ReleasePiece(_pieces[i]);
        }

        private void ReleasePiece(Piece piece)
        {
            foreach (Spline spline in piece.Splines) _orderedSplines.Remove(spline);
            _pieces.Remove(piece);
            if (piece.Root == null) return;

            piece.Root.gameObject.SetActive(false);
            if (Application.isPlaying) StartCoroutine(DestroyRoutine(piece.Root.gameObject));
            else DestroyImmediate(piece.Root.gameObject);
        }

        /// <summary>Alive station, or null if not built yet or already released.</summary>
        public StationSite GetStation(int index)
        {
            foreach (Piece piece in _pieces)
                if (piece.Kind == PieceKind.Station && piece.Index == index) return piece.Site;
            return null;
        }

        /// <summary>Planned blockages of a built leg, or null when the leg is not built (or released).</summary>
        public LegBlockages GetLegBlockages(int index)
        {
            foreach (Piece piece in _pieces)
                if (piece.Kind == PieceKind.Leg && piece.Index == index) return piece.Blockages;
            return null;
        }

        /// <summary>Train nose stop point at station index (see StopZ).</summary>
        public bool TryGetStopPoint(int index, out Vector3 world)
        {
            StationSite site = GetStation(index);
            world = site != null ? site.transform.TransformPoint(new Vector3(0f, 0f, StopZ(site.Plan))) : default;
            return site != null;
        }

        /// <summary>Nose Z in station space: the train root at _stopAlongHall of the hall, never closer than
        /// _stopBeforeExitDoor to the exit doors.</summary>
        private float StopZ(StationPlan plan) => StopZ(plan.Hall0, plan.Hall1);

        private float StopZ(float hall0, float hall1)
        {
            float root = Mathf.Lerp(hall0, hall1, _stopAlongHall);
            float exitDoorZ = hall1 + StationLayout.Bay - StationLayout.DoorZInGate;
            return Mathf.Min(root + _trainNoseOffset, exitDoorZ - _stopBeforeExitDoor);
        }

        public float StopBeforeExitDoor => _stopBeforeExitDoor;

        private IEnumerator StreamRoutine()
        {
            var budget = new StreamingBudget(_frameBudgetMs);
            IEnumerator build = BuildPieces(budget);
            while (build.MoveNext()) yield return build.Current;
            _streaming = null;
        }

        private IEnumerator BuildPieces(StreamingBudget budget)
        {
            while (_builtStations < _targetStation)
            {
                int next = _builtStations + 1;
                if (next < _firstLeg)
                {
                    GetStationSlot(next);
                    _builtStations = next;
                    continue;
                }
                if (next > _firstLeg)
                {
                    IEnumerator leg = BuildLeg(next - 1, budget);
                    while (leg.MoveNext()) yield return leg.Current;
                }
                IEnumerator station = BuildStation(next, budget);
                while (station.MoveNext()) yield return station.Current;
                _builtStations = next;
            }
        }

        private IEnumerator BuildStation(int index, StreamingBudget budget)
        {
            StationSlot slot = GetStationSlot(index);
            var piece = new Piece { Kind = PieceKind.Station, Index = index };
            piece.Root = NewPieceRoot($"Station_{index:00}", CellCenter(slot.Cell));

            // Rails under the station are a plain straight tile; its spline carries the train through the hall.
            RailTile tile = Instantiate(_tileSet.Get(RailTileKind.Straight), piece.Root);
            tile.name = $"{slot.Cell.x}_{slot.Cell.y}_Straight";
            tile.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
            piece.Splines.Add(tile.Centerline);

            // The first built station also owns the shore behind its rear facade.
            IEnumerator coast = BuildCoastRows(piece.Root, CellCenter(slot.Cell), index == _firstLeg ? slot.Cell.y - 1 : slot.Cell.y, slot.Cell.y, budget);
            while (coast.MoveNext()) yield return coast.Current;

            var siteObject = new GameObject($"Site_{slot.Kind}");
            siteObject.transform.SetParent(piece.Root, false);
            siteObject.transform.localPosition = new Vector3(0f, 0f, -slot.Plan.Depth * 0.5f);
            StationSite site = siteObject.AddComponent<StationSite>();
            site.Setup(index, slot.Kind, slot.Plan, _stationKit, _frameBudgetMs, IsLandAt);
            piece.Site = site;

            // The start station holds the train, so it is whole; any later one is only its entry facade until arrival.
            StationParts parts = index == _firstLeg ? StationParts.All : StationParts.EntryShell;
            _pieces.Add(piece);
            IEnumerator build = StationBuilder.BuildParts(_stationKit, slot.Plan, site, parts, budget);
            while (build.MoveNext()) yield return build.Current;
            site.ApplyPalette(site.transform);
            site.MarkComplete(parts);

            CommitSplines(piece);
        }

        private IEnumerator BuildLeg(int index, StreamingBudget budget)
        {
            LegSlot slot = GetLegSlot(index);
            int rowBefore = GetStationSlot(index).Cell.y;
            int rowAfter = GetStationSlot(index + 1).Cell.y;

            var piece = new Piece { Kind = PieceKind.Leg, Index = index };
            piece.Root = NewPieceRoot($"Leg_{index:00}", Vector3.zero);
            _pieces.Add(piece);

            budget.BeginFrame();
            foreach (RailRouteLayout.Placement placement in slot.Placements)
            {
                RailTile tile = Instantiate(_tileSet.Get(placement.Kind), piece.Root);
                tile.name = $"{placement.Cell.x}_{placement.Cell.y}_{placement.Kind}";
                tile.transform.SetLocalPositionAndRotation(
                    CellCenter(placement.Cell),
                    Quaternion.Euler(0f, RailRouteLayout.YawDegrees(placement.EntryHeading), 0f));
                piece.Splines.Add(tile.Centerline);

                if (budget.Exhausted) { yield return null; budget.BeginFrame(); }
            }

            if (_powerLine != null)
            {
                StationSlot from = GetStationSlot(index), to = GetStationSlot(index + 1);
                Vector3 start = PowerLineLayout.StationAnchor(CellCenter(from.Cell), from.Plan.Depth, true, _powerLine.Settings);
                Vector3 end = PowerLineLayout.StationAnchor(CellCenter(to.Cell), to.Plan.Depth, false, _powerLine.Settings);
                IEnumerator line = PowerLineBuilder.BuildLeg(_powerLine, piece.Root, slot.Placements, CellCenter,
                                                             _tileSet.TileSize, start, end, IsLandAt, budget);
                while (line.MoveNext()) yield return line.Current;
            }

            IEnumerator coast = BuildCoastRows(piece.Root, Vector3.zero, rowBefore + 1, rowAfter - 1, budget);
            while (coast.MoveNext()) yield return coast.Current;

            List<TrackBlockagePlan> blockages = PlanBlockages(index);
            ForestLegRequest request = ForestRequest(index, rowBefore + 1, rowAfter - 1);
            TrackBlockageSO blockageSettings = _legRules != null ? _legRules.Blockages : null;
            foreach (TrackBlockagePlan plan in blockages)
            {
                var zone = new Vector3(plan.Position.x, plan.Position.z, blockageSettings != null ? blockageSettings.ClearRadius : 20f);
                request.ClearZones.Add(zone);
                request.BlockedTrack.Add(zone);
            }
            List<LandmarkSite> landmarks = LandmarkPlanner.Plan(_landmarks, request);
            List<FrostFieldSite> frostFields = FrostFieldBuilder.Plan(_frostFields, request);
            if (_forest != null)
            {
                IEnumerator forest = ForestBuilder.BuildLeg(_forest, piece.Root, request, budget);
                while (forest.MoveNext()) yield return forest.Current;
            }
            if (_landmarks != null)
            {
                IEnumerator build = LandmarkBuilder.BuildLeg(_landmarks, piece.Root, index, _rng, landmarks, budget);
                while (build.MoveNext()) yield return build.Current;
            }
            if (_frostFields != null)
            {
                IEnumerator frost = FrostFieldBuilder.BuildLeg(_frostFields, piece.Root, index, _rng, frostFields, ForestBuilder.RollsLootHere, budget);
                while (frost.MoveNext()) yield return frost.Current;
            }

            PlaceLootCrates(index, piece.Root);
            if (blockages.Count > 0)
            {
                var blockageRoot = new GameObject(LegBlockages.RootName);
                blockageRoot.transform.SetParent(piece.Root, false);
                piece.Blockages = blockageRoot.AddComponent<LegBlockages>();
                piece.Blockages.Setup(index, blockages);
            }
            CommitSplines(piece);
        }

        /// <summary>
        /// Blockages of a leg (TrackBlockageSO via the leg rules): own RNG stream per leg, straight tiles only, ice on the
        /// right. Legs before the settings' first leg (the tutorial among them) draw nothing, so their fingerprint holds.
        /// </summary>
        private List<TrackBlockagePlan> PlanBlockages(int legIndex)
        {
            TrackBlockageSO settings = _legRules != null ? _legRules.Blockages : null;
            if (settings == null || legIndex < settings.FirstLeg) return new List<TrackBlockagePlan>();

            List<RailRouteLayout.Placement> placements = GetLegSlot(legIndex).Placements;
            float size = _tileSet.TileSize;
            float total = 0f;
            foreach (RailRouteLayout.Placement p in placements)
                total += p.Kind == RailTileKind.Straight ? size : Mathf.PI * 0.25f * size;
            var tiles = new List<BlockageTileCandidate>();
            float covered = 0f;
            foreach (RailRouteLayout.Placement p in placements)
            {
                float length = p.Kind == RailTileKind.Straight ? size : Mathf.PI * 0.25f * size;
                if (p.Kind == RailTileKind.Straight && total > 0f)
                {
                    Vector3 forward = Quaternion.Euler(0f, RailRouteLayout.YawDegrees(p.EntryHeading), 0f) * Vector3.forward;
                    tiles.Add(new BlockageTileCandidate(covered / total, (covered + length) / total, CellCenter(p.Cell), forward, length));
                }
                covered += length;
            }
            List<TrackBlockagePlan> plans = TrackBlockagePlanner.Place(settings, legIndex,
                _rng.GetStream(TrackBlockagePlanner.StreamPrefix + legIndex), tiles, IsLandAtRoute);
            return plans;
        }

        private ForestLegRequest ForestRequest(int legIndex, int fromRow, int toRow)
        {
            GetLegSlot(legIndex + 1); // plans the next leg's first tiles, so the field knows the track past the station
            var request = new ForestLegRequest
            {
                LegIndex = legIndex,
                Rng = _rng,
                Track = TrackFieldInstance,
                IsLand = IsLandAtRoute,
                Cells = new List<Vector2Int>(),
                TileSize = _tileSet.TileSize,
                StationBands = new List<Vector2>(),
                PowerLineOffset = _powerLine != null ? _powerLine.Settings.LateralOffset : float.NaN,
                GladeMargin = _landmarks != null ? _landmarks.GladeMargin : 0f,
                LegProgressAt = LegProgressLookup(legIndex),
                Difficulty = _legRules != null ? _legRules.Difficulty : null,
            };
            for (int y = fromRow; y <= toRow; y++)
            {
                if (!_coastLayout.TryGetCellRange(y, out int x0, out int x1)) continue;
                for (int x = x0; x <= x1; x++)
                    if (_coastLayout.CellMask(x, y) != 0) request.Cells.Add(new Vector2Int(x, y));
            }
            for (int s = legIndex; s <= legIndex + 1; s++)
            {
                StationSlot station = GetStationSlot(s);
                request.StationBands.Add(new Vector2(CellCenter(station.Cell).z, station.Plan.Depth * 0.5f));
            }
            foreach ((LegLootEntry entry, Vector3 at, _) in AuthoredLoot(legIndex))
            {
                // AuthoredLoot is world space (station exit door); ClearZones are route space (_root-local).
                Vector3 local = _root.InverseTransformPoint(at);
                if (entry.ClearRadius > 0f) request.ClearZones.Add(new Vector3(local.x, local.z, entry.ClearRadius));
                if (entry.MarkWithBeacon && TryLootBeaconPoint(legIndex, entry, at, out Vector3 beacon))
                {
                    Vector3 beaconLocal = _root.InverseTransformPoint(beacon);
                    request.ClearZones.Add(new Vector3(beaconLocal.x, beaconLocal.z, _lootBeaconClearRadius));
                }
            }
            return request;
        }

        /// <summary>
        /// Leg progress 0..1 at a route-space point: the middle of the nearest of the leg's track tiles along the track
        /// (straight = TileSize, turn = quarter arc of radius TileSize/2). Tile resolution is plenty for pacing curves.
        /// </summary>
        private Func<Vector2, float> LegProgressLookup(int legIndex)
        {
            List<RailRouteLayout.Placement> placements = GetLegSlot(legIndex).Placements;
            int count = placements.Count;
            if (count == 0) return null;

            float size = _tileSet.TileSize;
            var centers = new Vector2[count];
            var progress = new float[count];
            float total = 0f;
            for (int i = 0; i < count; i++)
            {
                Vector3 c = CellCenter(placements[i].Cell);
                centers[i] = new Vector2(c.x, c.z);
                float length = placements[i].Kind == RailTileKind.Straight ? size : Mathf.PI * 0.25f * size;
                progress[i] = total + length * 0.5f;
                total += length;
            }
            for (int i = 0; i < count; i++) progress[i] /= total;

            return p =>
            {
                int best = 0;
                float bestSqr = float.MaxValue;
                for (int i = 0; i < count; i++)
                {
                    float sqr = (centers[i] - p).sqrMagnitude;
                    if (sqr < bestSqr) { bestSqr = sqr; best = i; }
                }
                return progress[best];
            };
        }

        /// <summary>
        /// Authored pickups of a leg in world space (straight legs only: the points run straight from the departure
        /// station's exit gate, as the spawner's path does there). Empty when the leg has none or turns.
        /// </summary>
        private IEnumerable<(LegLootEntry Entry, Vector3 At, int Index)> AuthoredLoot(int legIndex)
        {
            if (_legRules == null) yield break;
            LegLootEntry[] loot = _legRules.For(legIndex).Loot;
            if (loot == null || loot.Length == 0) yield break;

            foreach (RailRouteLayout.Placement p in GetLegSlot(legIndex).Placements)
                if (p.Kind != RailTileKind.Straight)
                {
                    Debug.LogWarning($"[{nameof(RailroadGenerator)}] Leg {legIndex} turns: its authored loot gets no forest-free zones or crates.", this);
                    yield break;
                }

            // The departure station is built before its leg; its exit gate is where the spawner measures from too.
            StationSite from = GetStation(legIndex);
            if (from == null)
            {
                Debug.LogWarning($"[{nameof(RailroadGenerator)}] Station {legIndex} not built before its leg: authored loot gets no zones or crates.", this);
                yield break;
            }
            Vector3 exit = from.ExitDoorWorld;
            for (int i = 0; i < loot.Length; i++)
                if (loot[i] != null && loot[i].Prefab != null) yield return (loot[i], loot[i].StraightPoint(exit, from.transform.forward), i);
        }

        /// <summary>The beacon of a MarkWithBeacon entry: _lootBeaconOffset farther from the track on the entry's side.</summary>
        private bool TryLootBeaconPoint(int legIndex, LegLootEntry entry, Vector3 at, out Vector3 point)
        {
            point = at;
            StationSite from = GetStation(legIndex);
            if (from == null || _lootBeaconPrefab == null) return false;
            Vector3 right = Vector3.Cross(Vector3.up, Vector3.ProjectOnPlane(from.transform.forward, Vector3.up).normalized);
            point = at + right * (Mathf.Sign(entry.SideMeters == 0f ? -1f : entry.SideMeters) * _lootBeaconOffset);
            return true;
        }

        private static Vector3 OnGround(Vector3 at)
        {
            if (Physics.Raycast(at + Vector3.up * 30f, Vector3.down, out RaycastHit hit, 60f, Physics.DefaultRaycastLayers,
                    QueryTriggerInteraction.Ignore)) at.y = hit.point.y;
            return at;
        }

        /// <summary>
        /// Scenery for InCrate entries (crates the server fills, LegLootSpawner) and MarkWithBeacon entries (a shrunk
        /// portal beacon mast), on every machine.
        /// </summary>
        private void PlaceLootCrates(int legIndex, Transform parent)
        {
            foreach ((LegLootEntry entry, Vector3 at, int index) in AuthoredLoot(legIndex))
            {
                if (entry.MarkWithBeacon && TryLootBeaconPoint(legIndex, entry, at, out Vector3 beaconAt))
                {
                    GameObject beacon = Instantiate(_lootBeaconPrefab, OnGround(beaconAt), Quaternion.identity, parent);
                    beacon.name = $"LootBeacon_{legIndex}_{index}";
                    beacon.transform.localScale = Vector3.one * _lootBeaconScale;
                }

                if (!entry.InCrate || _lootCratePrefab == null) continue;
                Vector3 ground = at;
                if (Physics.Raycast(at + Vector3.up * 30f, Vector3.down, out RaycastHit hit, 60f, Physics.DefaultRaycastLayers,
                        QueryTriggerInteraction.Ignore)) ground.y = hit.point.y;
                // Long side along the track, like the station's free coal box.
                ShopCoalBox crate = Instantiate(_lootCratePrefab, ground, Quaternion.Euler(0f, 90f, 0f), parent);
                crate.name = $"LootCrate_{legIndex}_{index}";
                if (!crate.TryGetComponent(out LegLootCrate marker)) marker = crate.gameObject.AddComponent<LegLootCrate>();
                marker.Bind(legIndex, index);
            }
        }

        private TrackField TrackFieldInstance => _trackField ??= new TrackField(_tileSet.TileSize);

        private void CommitSplines(Piece piece)
        {
            _orderedSplines.AddRange(piece.Splines);
            if (Application.isPlaying) TrackExtended?.Invoke(piece.Splines);

            // Late join: a client catching up needs already-released pieces only for their path splines.
            if (piece.Index <= _releasedThrough) ReleasePiece(piece);
        }

        private static IEnumerator DestroyRoutine(GameObject root)
        {
            // Spread over frames: a station is hundreds of objects and destroying them at once spikes.
            const int perFrame = 64;
            while (root != null && root.transform.childCount > 0)
            {
                int n = Mathf.Min(perFrame, root.transform.childCount);
                for (int i = 0; i < n; i++)
                    Destroy(root.transform.GetChild(root.transform.childCount - 1 - i).gameObject);
                yield return null;
            }
            if (root != null) Destroy(root);
        }

        private StationSlot GetStationSlot(int index)
        {
            while (_stationSlots.Count <= index)
            {
                int i = _stationSlots.Count;
                Vector2Int cell = i == 0 ? Vector2Int.zero : NextStationCell(GetLegSlot(i - 1));
                StationSlot slot = CreateStationSlot(i, cell);
                _stationSlots.Add(slot);
                RegisterStationRow(slot);
            }
            return _stationSlots[index];
        }

        /// <summary>Leg length: the route difficulty's plateau curve (LegRulesSO.Difficulty), the tutorial fixed.</summary>
        private float LegTargetMeters(int leg)
        {
            if (_legRules == null)
            {
                Debug.LogError($"[{nameof(RailroadGenerator)}] No LegRulesSO: legs 1+ have no difficulty, using the tutorial length.", this);
                return _legs.TutorialMeters;
            }
            return _legs.Evaluate(leg, _legRules.Difficulty, _rng.GetStream(LegStreamPrefix + leg + ".Length"));
        }

        private LegSlot GetLegSlot(int index)
        {
            while (_legSlots.Count <= index)
            {
                int i = _legSlots.Count;
                StationSlot from = GetStationSlot(i);
                float target = LegTargetMeters(i);
                // Schedule is stop-to-stop; each station eats half a tile on either side.
                float tilesTarget = Mathf.Max(_tileSet.TileSize, target - _tileSet.TileSize);
                // The tutorial leg is always straight: its fuel budget and loot layout need a fixed length.
                RailRouteLayout.Settings layout = _layout;
                if (i == 0) layout.TurnChance = 0f;
                List<RailRouteLayout.Placement> placements = RailRouteLayout.Build(
                    layout, _tileSet.LengthOf, _rng.GetStream(LegStreamPrefix + i), from.Cell + Vector2Int.up, tilesTarget);
                _legSlots.Add(new LegSlot { Index = i, TargetMeters = target, Placements = placements });
                RegisterLegRows(i, placements);
            }
            return _legSlots[index];
        }

        private static Vector2Int NextStationCell(LegSlot leg)
        {
            RailRouteLayout.Placement last = leg.Placements[^1];
            return last.Cell + RailRouteLayout.Step(RailRouteLayout.Turn(last.EntryHeading, last.Kind));
        }

        private StationSlot CreateStationSlot(int index, Vector2Int cell)
        {
            DeterministicRNG rng = _rng.GetStream(StationStreamPrefix + index);
            StationKind kind = index == 0 ? StationKind.Start : StationKind.Intermediate;
            int bays = rng.Range(_stations.MinBays, Mathf.Max(_stations.MinBays, _stations.MaxBays) + 1);
            int tiers = rng.Range(_stations.MinTiers, Mathf.Max(_stations.MinTiers, _stations.MaxTiers) + 1);
            int segments = StationLayout.SegmentsForHalfWidth((_stations.LateralGroundTiles + 0.5f) * _tileSet.TileSize);
            (float hall0, float hall1) = StationLayout.HallSpan(kind, bays, _stations.Tunnels);
            float coalBoxZ = StopZ(hall0, hall1) - _trainNoseOffset + _coalBoxFromTrainRoot;
            ulong shopSeed = _rng.GetStream(ShopStreamPrefix + index).NextULong();
            StationPlan plan = StationLayout.Build(_stationKit, kind, bays, _stations.Tunnels, tiers, segments, rng,
                !_stations.NoSignals, shopSeed, coalBoxZ);
            // Own stream: adding colors shifts no other roll. The start station keeps its baked look.
            if (kind != StationKind.Start) plan.ColorSeed = _rng.GetStream(ColorStreamPrefix + index).NextULong() | 1UL;
            return new StationSlot { Index = index, Kind = kind, Cell = cell, Plan = plan };
        }

        private void RegisterStationRow(StationSlot slot)
        {
            TrackRowInfo row = RowInfo(slot.Cell.y);
            row.MinX = row.MaxX = row.EntryX = slot.Cell.x;
            TrackFieldInstance.Add(slot.Cell, RailTileKind.Straight, RailRouteLayout.Heading.Forward);
        }

        private void RegisterLegRows(int legIndex, List<RailRouteLayout.Placement> placements)
        {
            DeterministicRNG jogRng = _rng.GetStream(CoastJogStreamPrefix + legIndex);
            int jogStartX = int.MinValue;
            foreach (RailRouteLayout.Placement p in placements)
            {
                TrackRowInfo row = RowInfo(p.Cell.y);
                TrackFieldInstance.Add(p.Cell, p.Kind, p.EntryHeading);
                row.MinX = Mathf.Min(row.MinX, p.Cell.x);
                row.MaxX = Mathf.Max(row.MaxX, p.Cell.x);
                if (p.EntryHeading == RailRouteLayout.Heading.Forward) row.EntryX = p.Cell.x;

                // Left-then-right jog: maybe give its lake side land so the shore skips the zigzag.
                if (p.Kind == RailTileKind.TurnLeft && p.EntryHeading == RailRouteLayout.Heading.Forward)
                    jogStartX = p.Cell.x;
                else if (p.Kind == RailTileKind.TurnRight && p.EntryHeading == RailRouteLayout.Heading.Left && jogStartX != int.MinValue)
                {
                    // Leg 0 stays a thin strip: no jog land on its lake side.
                    bool tutorial = _coast.NarrowFirstLeg && legIndex == 0;
                    if (jogRng.NextFloat() < _coast.JogFillChance && !tutorial) _jogFills[p.Cell.y + 1] = jogStartX;
                    jogStartX = int.MinValue;
                }
            }
        }

        private TrackRowInfo RowInfo(int y)
        {
            if (!_trackRows.TryGetValue(y, out TrackRowInfo row))
            {
                row = new TrackRowInfo();
                _trackRows[y] = row;
                _maxTrackRow = Mathf.Max(_maxTrackRow, y);
            }
            return row;
        }

        /// <summary>CoastLayout row source: generates chain slots (pure data) as far as asked.</summary>
        private CoastTrackRow TrackRowAt(int y)
        {
            if (y < 0) return default;
            while (_maxTrackRow < y) GetStationSlot(_stationSlots.Count);
            TrackRowInfo row = _trackRows[y];
            int fill = _jogFills.TryGetValue(y, out int f) ? f : int.MinValue;
            return new CoastTrackRow(row.MinX, row.MaxX, row.EntryX, fill);
        }

        /// <summary>Land of rows [fromRow, toRow]: full ground tiles inland, shore tiles with a bank along the lake.</summary>
        private IEnumerator BuildCoastRows(Transform parent, Vector3 parentOffset, int fromRow, int toRow, StreamingBudget budget)
        {
            int minX = int.MaxValue, maxX = int.MinValue;
            for (int y = fromRow; y <= toRow; y++)
            {
                if (!_coastLayout.TryGetCellRange(y, out int x0, out int x1)) continue;
                for (int x = x0; x <= x1; x++)
                {
                    int mask = _coastLayout.CellMask(x, y);
                    if (mask == 0) continue;
                    bool trimRow = IsTrimRow(y);
                    if (trimRow && !IsTrackCell(x, y)) continue; // leg 0: no land beside the track tiles

                    Vector3 local = CellCenter(new Vector2Int(x, y)) - parentOffset;
                    if (mask != 15 && TryStationSplit(y, out float split, out bool stationBelow))
                    {
                        // Station side keeps its land; past the facade it continues as the leg's trimmed strip.
                        CoastMeshes stationMeshes = IsShortShoreCell(x, y) ? _shortShoreMeshes : _coastMeshes;
                        SpawnClipped(parent, local, stationMeshes, mask, split, stationBelow, $"Shore_{x}_{y}_{mask}");
                        if (IsTrackCell(x, y))
                            SpawnClipped(parent, local, _trimMeshes, mask, split, !stationBelow, $"Shore_{x}_{y}_{mask}_Leg");
                    }
                    else if (mask == 15) SpawnGround(parent, local, $"Ground_{x}_{y}");
                    else SpawnShore(parent, local, mask, $"Shore_{x}_{y}_{mask}",
                                    trimRow ? _trimMeshes : IsShortShoreCell(x, y) ? _shortShoreMeshes : _coastMeshes);
                    minX = Mathf.Min(minX, x);
                    maxX = Mathf.Max(maxX, x);

                    if (budget.Exhausted) { yield return null; budget.BeginFrame(); }
                }
            }

            if (_lake != null && minX <= maxX)
            {
                float size = _tileSet.TileSize;
                _lake.Encapsulate(Rect.MinMaxRect((minX - 0.5f) * size, fromRow * size, (maxX + 0.5f) * size, (toRow + 1) * size));
            }
        }

        /// <summary>Whether a world point is on the flat land top (not the bank, not the ice). Deterministic from the seed.</summary>
        public bool IsLandAt(Vector3 world)
        {
            if (_coastLayout == null || _root == null) return true;
            Vector3 p = _root.InverseTransformPoint(world);
            return IsLandAtRoute(new Vector2(p.x, p.z));
        }

        /// <summary>
        /// Distance from a world point to the nearest planned track centerline (every leg's tiles, so a whole leg path
        /// and the next leg's start). Beyond the search reach (3 tiles) it reports that reach: "far enough".
        /// </summary>
        public float DistanceToTrack(Vector3 world)
        {
            const int reach = 3;
            if (_root == null) return 0f;
            Vector3 p = _root.InverseTransformPoint(world);
            return TrackFieldInstance.TryNearest(new Vector2(p.x, p.z), reach, out TrackHit hit)
                ? hit.Distance
                : _tileSet.TileSize * reach;
        }

        /// <summary>IsLandAt for a route-space XZ point.</summary>
        private bool IsLandAtRoute(Vector2 p)
        {
            if (_coastLayout == null) return true;
            float size = _tileSet.TileSize;
            int x = Mathf.RoundToInt(p.x / size), y = Mathf.FloorToInt(p.y / size);
            var local = new Vector2(p.x - x * size, p.y - (y * size + size * 0.5f));
            bool trimRow = IsTrimRow(y)
                           || (TryStationSplit(y, out float split, out bool stationBelow) && (stationBelow ? local.y > split : local.y < split));
            if (trimRow && !IsTrackCell(x, y)) return false;
            return CoastMeshes.ShapeContains(_coastLayout.CellMask(x, y), local, size * 0.5f, _coast.ShoreOffset,
                                             !trimRow && IsShortShoreCell(x, y) ? _coast.NarrowShoreWidth : 0f,
                                             trimRow ? _coast.TrimWidth : 0f);
        }

        /// <summary>Leg 0 rows between the two stations: their track tiles are trimmed to a thin strip.</summary>
        private bool IsTrimRow(int y) => _coast.NarrowFirstLeg && y >= 1 && y < GetStationSlot(1).Cell.y;

        /// <summary>
        /// Tutorial station rows (S0, S1): split at the facade facing leg 0 (cell-local z). The station side keeps its land,
        /// the leg side matches the trimmed strip, so the shore runs on unbroken; the facade base hides the cut.
        /// </summary>
        private bool TryStationSplit(int y, out float split, out bool stationBelow)
        {
            split = 0f;
            stationBelow = false;
            if (!_coast.NarrowFirstLeg) return false;
            StationSlot s0 = GetStationSlot(0), s1 = GetStationSlot(1);
            if (y == s0.Cell.y) { split = s0.Plan.Depth * 0.5f; stationBelow = true; return true; }
            if (y == s1.Cell.y) { split = -s1.Plan.Depth * 0.5f; return true; }
            return false;
        }

        private void SpawnClipped(Transform parent, Vector3 localPosition, CoastMeshes meshes, int mask, float split,
                                  bool keepBelow, string shoreName)
        {
            if (!meshes.TryGet(mask, out Mesh source, out float yaw)) return;
            Mesh mesh = CoastMeshes.ClipZ(source, yaw, split, keepBelow);
            if (mesh.GetIndexCount(0) + mesh.GetIndexCount(1) == 0)
            {
                if (Application.isPlaying) Destroy(mesh);
                else DestroyImmediate(mesh);
                return;
            }
            _clippedMeshes.Add(mesh);
            SpawnCoastMesh(parent, localPosition, 0f, mesh, shoreName);
        }

        private bool IsTrackCell(int x, int y) =>
            _trackRows.TryGetValue(y, out TrackRowInfo row) && x >= row.MinX && x <= row.MaxX;

        /// <summary>Grid lines of the tutorial leg (its first row through station 1's row): least left land.</summary>
        private bool IsNarrowLine(int cy) => _coast.NarrowFirstLeg && cy >= 1 && cy <= GetStationSlot(1).Cell.y;

        /// <summary>
        /// Non-track cells of rows S0..S1 get the thin bank instead of a full shore tile. Station rows too, so every
        /// edge crossing next to the tutorial leg agrees; the change to normal shore sits on station 1's far side.
        /// </summary>
        private bool IsShortShoreCell(int x, int y)
        {
            if (!_coast.NarrowFirstLeg || y < 0 || y > GetStationSlot(1).Cell.y) return false;
            TrackRowInfo row = _trackRows.TryGetValue(y, out TrackRowInfo r) ? r : null;
            return row == null || x < row.MinX || x > row.MaxX;
        }

        private void SpawnShore(Transform parent, Vector3 localPosition, int mask, string shoreName, CoastMeshes meshes)
        {
            if (meshes.TryGet(mask, out Mesh mesh, out float yaw)) SpawnCoastMesh(parent, localPosition, yaw, mesh, shoreName);
        }

        private void SpawnCoastMesh(Transform parent, Vector3 localPosition, float yaw, Mesh mesh, string shoreName)
        {
            var go = new GameObject(shoreName);
            go.transform.SetParent(parent, false);
            go.transform.SetLocalPositionAndRotation(localPosition, Quaternion.Euler(0f, yaw, 0f));
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = new[] { _groundMaterial, _bankMaterial };
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            go.AddComponent<MeshCollider>().sharedMesh = mesh;
        }

        /// <summary>
        /// Grid origin (row 0, axis 0) chosen so the train stands in the start station hall with its nose
        /// at its stop point (StopZ), and the station block is centered in its cell.
        /// </summary>
        private (Vector3 origin, Quaternion frame) ResolveRouteFrame(StationPlan startPlan)
        {
            CaptureAnchor();
            Vector3 forward = Vector3.ProjectOnPlane(_anchorRotation * Vector3.forward, Vector3.up);
            if (forward.sqrMagnitude < 0.0001f) forward = Vector3.forward;
            Quaternion frame = Quaternion.LookRotation(forward.normalized, Vector3.up);

            float trainZInStation = StopZ(startPlan) - _trainNoseOffset;
            Vector3 stationRoot = _anchorPosition - frame * new Vector3(0f, 0f, trainZInStation);
            stationRoot.y = _anchorPosition.y;
            Vector3 origin = stationRoot + frame * new Vector3(0f, 0f, startPlan.Depth * 0.5f - _tileSet.TileSize * 0.5f);
            return (origin, frame);
        }

        /// <summary>Cell center in route space; row 0 starts exactly at the grid origin.</summary>
        private Vector3 CellCenter(Vector2Int cell)
        {
            float size = _tileSet.TileSize;
            return new Vector3(cell.x * size, 0f, cell.y * size + size * 0.5f);
        }

        private Transform NewPieceRoot(string pieceName, Vector3 localPosition)
        {
            var go = new GameObject(pieceName);
            go.transform.SetParent(_root, false);
            go.transform.localPosition = localPosition;
            return go.transform;
        }

        private void SpawnGround(Transform parent, Vector3 localPosition, string groundName)
        {
            if (_tileSet.Ground == null) return;
            GameObject tile = Instantiate(_tileSet.Ground, parent);
            tile.name = groundName;
            tile.transform.SetLocalPositionAndRotation(localPosition, Quaternion.identity);
        }

        private static void RunToCompletion(IEnumerator routine)
        {
            var stack = new Stack<IEnumerator>();
            stack.Push(routine);
            while (stack.Count > 0)
            {
                IEnumerator top = stack.Peek();
                if (!top.MoveNext()) { stack.Pop(); continue; }
                if (top.Current is IEnumerator nested) stack.Push(nested);
            }
        }

        /// <summary>Fingerprint for ProceduralWorldDirector: root pose plus piece objects two levels deep.</summary>
        public void AppendFingerprint(ref FingerprintHasher hash)
        {
            hash.Add(nameof(RailroadGenerator));
            if (_root == null) return;

            hash.Add(_root.position);
            hash.Add(_root.rotation);
            foreach (Transform piece in _root)
            {
                hash.Add(piece.name);
                hash.Add(piece.localPosition);
                foreach (Transform child in piece)
                {
                    hash.Add(child.name);
                    hash.Add(child.localPosition);
                    hash.Add(child.localRotation);
                    foreach (Transform grandChild in child)
                    {
                        hash.Add(grandChild.name);
                        hash.Add(grandChild.localPosition);
                        hash.Add(grandChild.localRotation);
                    }
                    if (child.TryGetComponent(out ChunkScatterLayer scatter)) scatter.AppendFingerprint(ref hash);
                }
            }
        }

#if UNITY_EDITOR
        public void EditorClear() => ResetWorld();

        public void EditorSetLegLoot(LegRulesSO rules, ShopCoalBox cratePrefab, GameObject beaconPrefab)
        {
            _legRules = rules;
            _lootCratePrefab = cratePrefab;
            _lootBeaconPrefab = beaconPrefab;
        }

        public void EditorSetLandmarks(LandmarkKitSO kit) => _landmarks = kit;
        public void EditorSetFrostFields(FrostFieldKitSO kit) => _frostFields = kit;

        /// <summary>Keeps the preview out of the scene/prefab: DontSave on every object and component.</summary>
        public void EditorMarkGeneratedDontSave()
        {
            if (_root == null) return;
            foreach (Transform t in _root.GetComponentsInChildren<Transform>(true))
            {
                t.gameObject.hideFlags |= HideFlags.DontSave;
                foreach (Component c in t.GetComponents<Component>())
                    if (c != null) c.hideFlags |= HideFlags.DontSave;
            }
        }

        /// <summary>World bounds of every built piece's renderers (scene view framing).</summary>
        public bool EditorTryGetBuiltBounds(out Bounds bounds)
        {
            bounds = default;
            bool any = false;
            if (_root == null) return false;
            foreach (Renderer r in _root.GetComponentsInChildren<Renderer>())
            {
                if (any) bounds.Encapsulate(r.bounds);
                else { bounds = r.bounds; any = true; }
            }
            return any;
        }

        public int EditorTurnCount
        {
            get
            {
                int turns = 0;
                foreach (LegSlot leg in _legSlots)
                    foreach (RailRouteLayout.Placement p in leg.Placements)
                        if (p.Kind != RailTileKind.Straight) turns++;
                return turns;
            }
        }

        public string EditorDescribeChain()
        {
            var sb = new System.Text.StringBuilder();
            for (int i = _firstLeg; i <= _builtStations && i < _stationSlots.Count; i++)
            {
                StationSlot s = _stationSlots[i];
                sb.AppendLine($"S{i} {s.Kind} cell {s.Cell} bays {s.Plan.Bays} tiers {s.Plan.Tiers} depth {s.Plan.Depth} · {s.Plan.Style.Facade}/{s.Plan.Style.Theme}");
                if (i < _builtStations && i < _legSlots.Count)
                    sb.AppendLine($"L{i} target {_legSlots[i].TargetMeters:F0} m, {_legSlots[i].Placements.Count} tiles");
            }
            return sb.ToString();
        }
#endif
    }

    /// <summary>Stop-to-stop distances between stations (m): the leg schedule.</summary>
    [Serializable]
    public struct LegSchedule
    {
        [Tooltip("Station 0 -> 1: short, forgiving tutorial leg.")]
        [Min(400f)] public float TutorialMeters;
        [Tooltip("Random +/- spread for each leg after the second (legs 1+ follow RouteDifficultySO.LegMeters).")]
        [Min(0f)] public float JitterMeters;
        [Min(400f)] public float MinMeters;
        [Min(400f)] public float MaxMeters;

        public static LegSchedule Default => new()
        {
            TutorialMeters = 1500f,
            JitterMeters = 500f,
            MinMeters = 2000f,
            MaxMeters = 12000f,
        };

        /// <summary>Leg length: the tutorial fixed, legs 1+ from the route difficulty plus jitter from leg 2.</summary>
        public float Evaluate(int legIndex, RouteDifficultySO difficulty, DeterministicRNG rng)
        {
            if (legIndex <= 0) return TutorialMeters;
            float jitter = legIndex >= 2 ? rng.Range(-JitterMeters, JitterMeters) : 0f;
            return Mathf.Clamp(difficulty.LegMeters(legIndex) + jitter, MinMeters, Mathf.Max(MinMeters, MaxMeters));
        }
    }

    /// <summary>Station dimensions. The hall fits the train: the locomotive (~20 m) needs 4 bays of 8 m.</summary>
    [Serializable]
    public struct StationShape
    {
        [Tooltip("11+: past the parked train and its coal box, the altar, the crew shop and the Carrier shop in random order (StationLayout.PlanHallZones).")]
        [Range(4, 14)] public int MinBays;
        [Range(4, 14)] public int MaxBays;
        [Tooltip("Tunnels between the facade and the gate on each side.")]
        [Range(0, 2)] public int Tunnels;
        [Tooltip("Facade tiers above the plinth (32 m each). Overhang style supports at most 4.")]
        [Range(1, 6)] public int MinTiers;
        [Range(1, 6)] public int MaxTiers;
        [Tooltip("Widens the facade by this many tiles per side. 0 = +/-208 m (StationLayout.ExtraFacadeSegments = 3). " +
                 "The coast keeps land under the whole facade either way.")]
        [Range(0, 2)] public int LateralGroundTiles;
        [Tooltip("Drops station signals without changing the rest of the seed's layout.")]
        public bool NoSignals;

        public static StationShape Default => new()
        {
            MinBays = 11,
            MaxBays = 13,
            Tunnels = 1,
            MinTiers = 2,
            MaxTiers = 4,
            LateralGroundTiles = 0,
        };
    }
}
