using Cysharp.Threading.Tasks;
using Pathfinding;
using Pathfinding.Graphs.Grid;
using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Server-only creature navigation: a single A* GridGraph that follows the train
    /// (ProceduralGraphMover rescans only the new node strips). Clients scan nothing; they receive positions.
    /// A grid instead of Recast because the world is procedural and scanned at runtime on the web host's main thread:
    /// two physics queries per node, cheap and predictable, no mesh Read/Write needed. Obstacles are just colliders
    /// on <see cref="Settings.ObstacleMask"/>. Outside the graph, segments degrade to a ground raycast.
    /// The train and players are excluded from the obstacle mask: they move, and the graph would keep their ghost.
    /// </summary>
    public sealed class CreatureNavGrid : IDisposable
    {
        [Serializable]
        public struct Settings
        {
            [Tooltip("Node size (m). A dog is ~1 m long; 1.5 m is enough to path around houses and trees.")]
            [Min(0.25f)] public float NodeSize;
            [Tooltip("Nodes per side. 170 x 1.5 m = ~255 m: the herd band on both sides of the track.")]
            [Min(16)] public int NodesPerSide;
            [Tooltip("How many nodes the train moves from the graph center before the graph shifts.")]
            [Min(1f)] public float UpdateDistanceNodes;
            [Tooltip("Creature girth (m) for the obstacle check.")]
            [Min(0.1f)] public float AgentDiameter;
            [Tooltip("Creature height (m).")]
            [Min(0.1f)] public float AgentHeight;
            [Tooltip("Capsule lift above the ground (m): anything lower is not an obstacle. Must exceed the radius or the capsule hits the ground.")]
            [Min(0f)] public float ObstacleClearance;
            [Tooltip("Max climb between neighboring nodes (m).")]
            [Min(0f)] public float MaxClimb;
            [Tooltip("Ground: what creatures walk on.")]
            public LayerMask GroundMask;
            [Tooltip("Obstacles: walls, trees, buildings. Excludes the train, players, items, and the creatures themselves.")]
            public LayerMask ObstacleMask;

            public static Settings Default => new()
            {
                NodeSize = 1.5f,
                NodesPerSide = 170,
                UpdateDistanceNodes = 12f,
                AgentDiameter = 0.8f,
                AgentHeight = 0.9f,
                ObstacleClearance = 0.5f,
                MaxClimb = 0.8f,
                GroundMask = 1, // Default
                ObstacleMask = 1,
            };
        }

        private readonly GameObject _host;
        private readonly AstarPath _astar;
        private readonly GridGraph _graph;
        private readonly Transform _follow;
        private readonly Settings _settings;
        private readonly CancellationTokenSource _cts = new();
        private ProceduralGraphMover _mover;

        public bool IsReady { get; private set; }

        public float NodeSize => _settings.NodeSize;

        private CreatureNavGrid(Transform follow, Settings settings)
        {
            _follow = follow;
            _settings = settings;

            // Inactive until configured: AstarPath.Awake sets up the singleton and graph data.
            // Parented to the follow target so it dies with it instead of with whatever scene was active at spawn.
            _host = new GameObject("[Server] Creature Nav (A*)");
            _host.SetActive(false);
            _host.transform.SetParent(follow, false);
            _astar = _host.AddComponent<AstarPath>();
            _astar.scanOnStartup = false;
            _astar.showNavGraphs = false;
            _astar.logPathResults = PathLog.None;
            // Scatter colliders (trees, rocks) must exist wherever the graph scans obstacles.
            ChunkScatterAnchor.Attach(_host, settings.NodesPerSide * settings.NodeSize * 0.71f + ChunkScatterLayer.CellSize);
            _host.SetActive(true);

            _graph = _astar.data.AddGraph(typeof(GridGraph)) as GridGraph;
            _graph.SetDimensions(settings.NodesPerSide, settings.NodesPerSide, settings.NodeSize);
            _graph.center = SnapToGrid(follow.position);
            _graph.neighbours = NumNeighbours.Eight;
            _graph.cutCorners = false;
            _graph.maxStepHeight = settings.MaxClimb;
            _graph.maxSlope = 40f;
            _graph.erodeIterations = 0; // erosion is expensive on every shift (ProceduralGraphMover)

            GraphCollision c = _graph.collision;
            c.type = ColliderType.Capsule;
            c.diameter = settings.AgentDiameter / settings.NodeSize; // in nodes
            c.height = settings.AgentHeight;
            c.collisionOffset = settings.ObstacleClearance;
            c.mask = settings.ObstacleMask;
            c.heightCheck = true;
            c.heightMask = settings.GroundMask;
            c.fromHeight = 30f;
            c.unwalkableWhenNoGround = true;
            c.collisionCheck = true;
        }

        /// <summary>Server-only. Scans the graph around <paramref name="follow"/> asynchronously and keeps it following.</summary>
        public static CreatureNavGrid Server_Create(Transform follow, Settings settings)
        {
            var grid = new CreatureNavGrid(follow, settings);
            grid.ScanAsync().Forget();
            return grid;
        }

        private async UniTaskVoid ScanAsync()
        {
            CancellationToken token = _cts.Token;
            float started = Time.realtimeSinceStartup;
            foreach (Pathfinding.Progress _ in _astar.ScanAsync(_graph))
            {
                bool canceled = await UniTask.Yield(PlayerLoopTiming.Update, token).SuppressCancellationThrow();
                if (canceled) return;
            }
            if (token.IsCancellationRequested || _host == null) return;

            _mover = _host.AddComponent<ProceduralGraphMover>();
            _mover.graph = _graph;
            _mover.target = _follow;
            _mover.updateDistance = _settings.UpdateDistanceNodes;
            IsReady = true;
            Debug.Log($"[{nameof(CreatureNavGrid)}] 🧭 Grid {_settings.NodesPerSide}² × {_settings.NodeSize} m scanned " +
                      $"in {(Time.realtimeSinceStartup - started) * 1000f:F0} ms (over several frames).");
        }

        public void Dispose()
        {
            _cts.Cancel();
            _cts.Dispose();
            IsReady = false;
            if (_host != null) UnityEngine.Object.Destroy(_host);
        }

        /// <summary>
        /// World rebase: the scene moved by <paramref name="delta"/>, so move every node by it too (no rescan).
        /// The mover then sees the train where it was relative to the graph and does nothing.
        /// While the first scan still runs, the mover re-centers (full rescan) once it finishes instead.
        /// </summary>
        public void Server_Shift(Vector3 delta)
        {
            if (!IsReady || AstarPath.active == null) return;
            if (_mover != null && _mover.updatingGraph)
                Debug.LogWarning($"[{nameof(CreatureNavGrid)}] Rebase during a graph move: the strip being scanned may be off until the next move.");
            AstarPath.active.FlushWorkItems();
            AstarPath.active.AddWorkItem(new AstarWorkItem(() =>
                _graph.RelocateNodes(_graph.center + delta, Quaternion.Euler(_graph.rotation), _graph.nodeSize, _graph.aspectRatio, _graph.isometricAngle)));
            AstarPath.active.FlushWorkItems();
        }

        /// <summary>The point lies within the graph, with a margin of a couple of nodes from the edge.</summary>
        public bool Covers(Vector3 point)
        {
            if (!IsReady) return false;
            Vector3 local = _graph.transform.InverseTransform(point);
            const float edge = 2f;
            return local.x >= edge && local.z >= edge && local.x <= _graph.width - edge && local.z <= _graph.depth - edge;
        }

        /// <summary>
        /// The straight segment is walkable: no blocked node or height drop. Outside the graph, falls back to
        /// a ground raycast at the end point (crude, but keeps creatures from walking into the void).
        /// </summary>
        public bool IsClear(Vector3 from, Vector3 to)
        {
            if (Covers(from) && Covers(to)) return !_graph.Linecast(from, to);
            return HasGroundAt(to, from.y, out _);
        }

        /// <summary>Nearest walkable point no farther than <paramref name="maxDistance"/>.</summary>
        public bool TryGetWalkable(Vector3 point, float maxDistance, out Vector3 walkable)
        {
            walkable = point;
            if (!Covers(point)) return HasGroundAt(point, point.y, out walkable);

            NNInfo nearest = _astar.GetNearest(point, NearestNodeConstraint.Walkable);
            if (nearest.node == null) return false;
            Vector3 p = nearest.position;
            if ((p - point).sqrMagnitude > maxDistance * maxDistance) return false;
            walkable = p;
            return true;
        }

        /// <summary>
        /// Async A* path. <paramref name="done"/> receives the path points, or null when there is no path,
        /// the graph is not ready, or the points are outside the graph (the creature then goes straight).
        /// </summary>
        public void RequestPath(Vector3 from, Vector3 to, Action<List<Vector3>> done)
        {
            if (!Covers(from) || !Covers(to))
            {
                done(null);
                return;
            }

            // A path requested before a world rebase comes back in the old frame: drop it (the creature goes straight).
            Vector3 shiftAtRequest = WorldOrigin.TotalShift;
            ABPath path = ABPath.Construct(from, to, p =>
            {
                if (p.error || p.vectorPath == null || p.vectorPath.Count == 0 || WorldOrigin.TotalShift != shiftAtRequest) done(null);
                else done(new List<Vector3>(p.vectorPath));
            });
            AstarPath.StartPath(path);
        }

        private bool HasGroundAt(Vector3 point, float referenceHeight, out Vector3 ground)
        {
            ground = point;
            Vector3 origin = new(point.x, referenceHeight + _settings.MaxClimb + 1.5f, point.z);
            if (!Physics.Raycast(origin, Vector3.down, out RaycastHit hit, _settings.MaxClimb * 2f + 3f,
                    _settings.GroundMask, QueryTriggerInteraction.Ignore)) return false;
            ground = hit.point;
            return Mathf.Abs(hit.point.y - referenceHeight) <= _settings.MaxClimb + 0.5f;
        }

        private Vector3 SnapToGrid(Vector3 p)
        {
            float s = _settings.NodeSize;
            return new Vector3(Mathf.Round(p.x / s) * s, p.y, Mathf.Round(p.z / s) * s);
        }
    }
}
