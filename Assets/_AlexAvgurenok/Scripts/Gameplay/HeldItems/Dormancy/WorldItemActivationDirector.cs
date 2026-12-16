using Avgurenok.API;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Distance-based pooling for static world content (sleeping HeldItemBase items, FrostAnomalyZone).
    /// Keeps their colliders/particles/triggers off everywhere except near focus points, and owns the
    /// scene's ProximityFocusTracker.
    ///
    /// Why: every static collider sits in the PhysX broadphase and makes every raycast in the game
    /// more expensive. Pickup range is 2.5 m and fog hides everything well before 115 m, so a ~30 m
    /// window is unobservable but removes most broadphase entries.
    ///
    /// Why it's cheap: a uniform spatial hash grid. Objects are static, so their cell is computed once;
    /// the hot set is recomputed only after a focus point moves a fraction of a cell, only the set
    /// difference is processed, and that difference is spread across frames by _maxTogglesPerFrame.
    /// Steady state is zero work per frame.
    ///
    /// Disabling happens at a larger radius than enabling (hysteresis) so a player standing on the
    /// border doesn't cause endless toggling and repeated OnTriggerEnter.
    ///
    /// Purely LOCAL: no network variables, no RPCs. Nothing it disables affects replicated state.
    /// </summary>
    [DefaultExecutionOrder(-500)]
    [DisallowMultipleComponent]
    public class WorldItemActivationDirector : MonoBehaviour, IRuntimable
    {
        [Header("Radii")]
        [Tooltip("Default activation radius (m). Objects may request their own via IProximityActivated.ActivationRadius.")]
        [SerializeField, Min(1f)] private float _defaultActivationRadius = 30f;

        [Tooltip("How much farther than the activation radius an object gets disabled. Prevents flicker at the border.")]
        [SerializeField, Min(0.5f)] private float _hysteresis = 6f;

        [Header("Grid")]
        [Tooltip("Cell size (m). Too small: more cells to iterate; too large: more redundant exact checks per cell.")]
        [SerializeField, Min(4f)] private float _cellSize = 24f;

        [Tooltip("Fraction of the cell size a focus point must travel before the hot cell set is recomputed.")]
        [SerializeField, Range(0.1f, 1f)] private float _recomputeMoveFraction = 0.4f;

        [Header("Budget")]
        [Tooltip("Max toggles (enable OR disable) per frame. The rest carries over to following frames.")]
        [SerializeField, Min(1)] private int _maxTogglesPerFrame = 32;

        [Header("Debug")]
        [Tooltip("Logs index size and active object count once per second.")]
        [SerializeField] private bool _logStats;

        private readonly Dictionary<long, List<IProximityActivated>> _cells = new();

        // Indexed cell per object, for O(1) unregister.
        private readonly Dictionary<IProximityActivated, long> _cellOf = new();

        // Currently enabled objects; also guards against duplicate queue entries.
        private readonly HashSet<IProximityActivated> _active = new();

        // Two queues so enables always go before disables: a late disable is invisible,
        // a late enable is an item you can't pick up while standing on it.
        private readonly Queue<IProximityActivated> _pendingEnable = new();
        private readonly Queue<IProximityActivated> _pendingDisable = new();

        // Hot cells from the previous recompute, so only the difference is processed.
        private readonly HashSet<long> _hotCells = new();
        private readonly HashSet<long> _nextHotCells = new();

        // Focus points are ALL players on this machine plus external points (train cars, hunter),
        // not just the local player: FrostAnomalyZone's trigger is read only by the server, so gating
        // by the host's own player would stop a far-away teammate from freezing.
        // This director is the scene's single owner of the tracker.
        private ProximityFocusTracker _focus;
        private readonly ProximityFocusTracker.MovementWatch _watch = new();

        /// <summary>Scene-wide list of points where the world must stay real.</summary>
        public ProximityFocusTracker Focus => _focus;

        private float _maxRequestedRadius;
        private float _statsTimer;

        private readonly Lazy<IRuntimeRegistry> _runtimeRegistry =
            new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        private void Awake()
        {
            _maxRequestedRadius = _defaultActivationRadius;
            _runtimeRegistry.Value.Register(this);

            _focus = new ProximityFocusTracker(_runtimeRegistry.Value);
            // Indexed objects move with the world: keep keys in the frame they were filed in.
            WorldOrigin.Subscribe(this, delta => _shiftSinceKeys += delta);
        }

        private Vector3 _shiftSinceKeys;

        /// <summary>
        /// Adds a point around which the world must stay real even with no players nearby (train, Trail Hunter).
        /// Must be unregistered, or the world around a dead object stays enabled forever.
        /// </summary>
        public void RegisterFocus(Transform point) => _focus?.Add(point);

        public void UnregisterFocus(Transform point) => _focus?.Remove(point);

        private void OnDestroy()
        {
            _focus?.Dispose();
            _focus = null;

            // ServiceLocator may already be torn down when exiting Play Mode.
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry))
                registry.Unregister(this);
        }

        /// <summary>
        /// Puts an object under management and immediately sets its state from the actual distance to focus points.
        /// Don't rely on _hotCells here: a freshly dropped item often creates a brand-new cell that isn't in
        /// _hotCells yet, which left it unpickable until the next recompute.
        /// </summary>
        public void Register(IProximityActivated target)
        {
            if (target == null || _cellOf.ContainsKey(target)) return;

            long cell = CellKey(target.ActivationPosition);
            if (!_cells.TryGetValue(cell, out List<IProximityActivated> bucket))
            {
                bucket = new List<IProximityActivated>();
                _cells[cell] = bucket;
            }

            bucket.Add(target);
            _cellOf[target] = cell;

            float requested = target.ActivationRadius;
            if (requested > _maxRequestedRadius) _maxRequestedRadius = requested;

            // Direct check, no queue: an item falling asleep at the player's feet must stay pickable this frame.
            bool activeNow = IsWithinEnableRadius(target);

            target.SetProximityActive(activeNow);
            if (activeNow) _active.Add(target);
        }

        /// <summary>
        /// Removes an object from management without touching its current enabled state; the caller decides that.
        /// </summary>
        public void Unregister(IProximityActivated target)
        {
            if (target == null || !_cellOf.TryGetValue(target, out long cell)) return;

            _cellOf.Remove(target);
            _active.Remove(target);

            if (_cells.TryGetValue(cell, out List<IProximityActivated> bucket))
            {
                bucket.Remove(target);
                if (bucket.Count == 0) _cells.Remove(cell);
            }
        }

        /// <summary>Re-indexes an object that moved (e.g. thrown, then fell asleep elsewhere).</summary>
        public void Reindex(IProximityActivated target)
        {
            if (target == null || !_cellOf.ContainsKey(target)) return;
            Unregister(target);
            Register(target);
        }

        /// <summary>
        /// Indexed objects whose position is within <paramref name="margin"/> (XZ box) of the segment a→b, for
        /// queries that must see dormant items whose colliders are off (harpoon). Appends; does not clear.
        /// </summary>
        public void CollectNearSegment(Vector3 a, Vector3 b, float margin, List<IProximityActivated> into)
        {
            a -= _shiftSinceKeys;
            b -= _shiftSinceKeys;
            int minX = Mathf.FloorToInt((Mathf.Min(a.x, b.x) - margin) / _cellSize);
            int maxX = Mathf.FloorToInt((Mathf.Max(a.x, b.x) + margin) / _cellSize);
            int minZ = Mathf.FloorToInt((Mathf.Min(a.z, b.z) - margin) / _cellSize);
            int maxZ = Mathf.FloorToInt((Mathf.Max(a.z, b.z) + margin) / _cellSize);
            // A runaway segment must not walk thousands of cells.
            if ((long)(maxX - minX + 1) * (maxZ - minZ + 1) > 64) return;

            for (int x = minX; x <= maxX; x++)
            for (int z = minZ; z <= maxZ; z++)
            {
                if (!_cells.TryGetValue(PackCell(x, z), out List<IProximityActivated> bucket)) continue;
                for (int i = 0; i < bucket.Count; i++)
                    if (bucket[i] != null) into.Add(bucket[i]);
            }
        }

        private void Update()
        {
            DrainToggleQueues();

            if (_focus == null || _focus.Count == 0) return;

            // Until someone moves a noticeable fraction of a cell, the hot set can't change.
            if (_watch.NeedsRecompute(_focus, _cellSize * _recomputeMoveFraction))
                RecomputeHotSet();

            if (_logStats) TickStats();
        }

        /// <summary>
        /// Rebuilds the hot cell set around focus points and queues only the difference from last time.
        /// Cells that stay hot are not touched at all.
        /// </summary>
        private void RecomputeHotSet()
        {
            _nextHotCells.Clear();

            // Reach uses the greediest registered radius, or a zone with a 60 m radius would never be visited.
            float reach = _maxRequestedRadius + _hysteresis;
            int cellReach = Mathf.CeilToInt(reach / _cellSize);

            for (int p = 0; p < _focus.Count; p++)
            {
                Transform point = _focus[p];
                if (point == null) continue;

                Vector3 playerPosition = point.position - _shiftSinceKeys;
                int centerX = Mathf.FloorToInt(playerPosition.x / _cellSize);
                int centerZ = Mathf.FloorToInt(playerPosition.z / _cellSize);

                for (int dx = -cellReach; dx <= cellReach; dx++)
                {
                    for (int dz = -cellReach; dz <= cellReach; dz++)
                    {
                        long key = PackCell(centerX + dx, centerZ + dz);
                        if (_cells.ContainsKey(key)) _nextHotCells.Add(key);
                    }
                }
            }

            foreach (long cold in _hotCells)
            {
                if (_nextHotCells.Contains(cold)) continue;
                if (!_cells.TryGetValue(cold, out List<IProximityActivated> bucket)) continue;

                for (int i = 0; i < bucket.Count; i++)
                {
                    if (_active.Contains(bucket[i])) _pendingDisable.Enqueue(bucket[i]);
                }
            }

            // Exact distance check: cells are square, the radius is round.
            foreach (long hot in _nextHotCells)
            {
                if (!_cells.TryGetValue(hot, out List<IProximityActivated> bucket)) continue;

                for (int i = 0; i < bucket.Count; i++)
                {
                    IProximityActivated target = bucket[i];
                    if (target == null || !target.WantsProximityGating) continue;

                    bool isActive = _active.Contains(target);
                    if (!isActive && IsWithinEnableRadius(target)) _pendingEnable.Enqueue(target);
                    else if (isActive && !IsWithinDisableRadius(target)) _pendingDisable.Enqueue(target);
                }
            }

            _hotCells.Clear();
            foreach (long key in _nextHotCells) _hotCells.Add(key);
        }

        /// <summary>Spends the per-frame budget, enables strictly before disables.</summary>
        private void DrainToggleQueues()
        {
            int budget = _maxTogglesPerFrame;

            // Intent is re-checked on dequeue: frames pass between enqueue and processing,
            // and the player may have walked up to an object that was scheduled to turn off.
            while (budget > 0 && _pendingEnable.Count > 0)
            {
                IProximityActivated target = _pendingEnable.Dequeue();
                if (target == null || !target.WantsProximityGating) continue;
                if (_active.Contains(target)) continue;     // duplicate in queue
                if (!IsWithinEnableRadius(target)) continue; // stale: player left

                _active.Add(target);
                target.SetProximityActive(true);
                budget--;
            }

            while (budget > 0 && _pendingDisable.Count > 0)
            {
                IProximityActivated target = _pendingDisable.Dequeue();
                if (target == null) continue;
                if (!_active.Contains(target)) continue;    // duplicate in queue
                if (IsWithinDisableRadius(target)) continue; // stale: player came back

                _active.Remove(target);
                target.SetProximityActive(false);
                budget--;
            }
        }

        private float RadiusOf(IProximityActivated target)
        {
            float requested = target.ActivationRadius;
            return requested > 0f ? requested : _defaultActivationRadius;
        }

        private bool IsWithinEnableRadius(IProximityActivated target)
            => IsWithinRadius(target, RadiusOf(target));

        private bool IsWithinDisableRadius(IProximityActivated target)
            => IsWithinRadius(target, RadiusOf(target) + _hysteresis);

        /// <summary>Checks against ALL focus points, see ProximityFocusTracker.</summary>
        private bool IsWithinRadius(IProximityActivated target, float radius)
            => _focus != null && _focus.IsWithin(target.ActivationPosition, radius);

        private long CellKey(Vector3 worldPosition)
        {
            Vector3 p = worldPosition - _shiftSinceKeys;
            return PackCell(Mathf.FloorToInt(p.x / _cellSize), Mathf.FloorToInt(p.z / _cellSize));
        }

        // Flat XZ grid: the map is a narrow 350 x 8500 strip with no vertical layering.
        private static long PackCell(int x, int z) => ((long)x << 32) ^ (uint)z;

        private void TickStats()
        {
            _statsTimer += Time.deltaTime;
            if (_statsTimer < 1f) return;
            _statsTimer = 0f;

            Debug.Log($"[WorldItemActivationDirector] indexed={_cellOf.Count} cells={_cells.Count} " +
                      $"hot={_hotCells.Count} active={_active.Count} " +
                      $"queued={_pendingEnable.Count}/{_pendingDisable.Count}");
        }
    }
}
