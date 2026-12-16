using Avgurenok.API;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Decides WHAT to outline in the distance. Drawing is done by <see cref="OutlineRendererFeature"/>,
    /// which calls <see cref="Tick"/> each frame and reads <see cref="ActiveMarks"/>: selection is cheap CPU
    /// work, drawing is a fixed GPU cost.
    ///
    /// The game is dark: coal is visible from 50 m but unlit, so the eye misses it. The outline gives back
    /// only what darkness took away; the mask uses ZTest LEqual against camera depth, so items behind walls
    /// or hills get no outline.
    ///
    /// Cost model (three jobs with different prices):
    ///   - STATIC candidates (hundreds of coal pieces): scanned in slices, 1/_scanSlices per frame, from
    ///     cached positions in a dense array, no Transform access. Up to ~0.13 s latency, hidden by the fade.
    ///   - DYNAMIC candidates (things riding in the wagon): fully scanned every frame with live positions;
    ///     there are only dozens, and slicing would make coal by the furnace light up late.
    ///   - ACTIVE marks (at most _maxConcurrentMarks): rechecked every frame; appearing late is fine,
    ///     disappearing late reads as a stuck artifact.
    /// Steady state is allocation-free: buffers are preallocated, no LINQ or dictionary foreach in hot paths.
    ///
    /// Distance gate: marks fade in at _maxRange and fade out closer than _nearFadeEnd, where the aim
    /// outline takes over (two outlines on one item would read as a bug).
    /// </summary>
    [DefaultExecutionOrder(-400)] // After WorldItemActivationDirector (-500).
    [DisallowMultipleComponent]
    public class WorldMarkDirector : MonoBehaviour, IRuntimable
    {
        [Header("Range")]
        [Tooltip("No outline beyond this distance. Well above the dormancy radius (30 m): an item must be " +
                 "SEEN before it becomes pickable, or the mark is useless.")]
        [SerializeField, Min(5f)] private float _maxRange = 55f;

        [Tooltip("Width of the outer band where the outline fades in. A hard edge flickers when " +
                 "walking along it.")]
        [SerializeField, Min(0.5f)] private float _farFadeBand = 14f;

        [Tooltip("Closer than this the distant mark is fully off; the aim outline takes over.")]
        [SerializeField, Min(0f)] private float _nearFadeEnd = 3.5f;

        [Tooltip("Width of the near fade band, measured outward from _nearFadeEnd.")]
        [SerializeField, Min(0.5f)] private float _nearFadeBand = 4f;

        [Header("Budget")]
        [Tooltip("Max simultaneously outlined items. Each is one DrawRenderer into the mask, so this " +
                 "caps frame cost. When full, the NEAREST win.")]
        [SerializeField, Range(4, 64)] private int _maxConcurrentMarks = 24;

        [Tooltip("Frames per full pass over STATIC candidates. 8 with ~600 items = ~75 checks per frame " +
                 "and up to ~0.13 s latency, hidden by the fade. Dynamic candidates are scanned fully " +
                 "every frame.")]
        [SerializeField, Range(1, 32)] private int _scanSlices = 8;

        [Header("Line of sight")]
        [Tooltip("Colliders that hide a mark. A solid collider without an interactable/draggable between the " +
                 "eye and the item means no outline (same rule as the aim check in InteractionPredictor).")]
        [SerializeField] private LayerMask _occluderLayers = ~0;

        [Tooltip("The probe stops this far short of the item so one flush against a surface is not blocked by it.")]
        [SerializeField, Min(0f)] private float _losProbeMargin = 0.05f;

        [Tooltip("Frames between line-of-sight rechecks of one ACTIVE mark. Short on purpose: a mark that " +
                 "should hide must not linger. Hidden by the fade.")]
        [SerializeField, Range(1, 16)] private int _losRecheckFrames = 4;

        [Tooltip("Seconds before a candidate found occluded is probed again. Appearing late is fine (the " +
                 "fade hides it); this is what keeps hundreds of items behind a hill cheap.")]
        [SerializeField, Min(0.05f)] private float _occludedRetrySeconds = 0.4f;

        [Tooltip("Hard cap on line-of-sight raycasts per frame for NEW candidates (active marks are " +
                 "rechecked separately, at most _maxConcurrentMarks / _losRecheckFrames per frame). Candidates " +
                 "over the cap wait for their next scan.")]
        [SerializeField, Range(1, 32)] private int _maxAdmissionProbesPerFrame = 8;

        [Header("Fade")]
        [Tooltip("Outline fade in/out seconds. Instant appearance in the dark reads as a flash.")]
        [SerializeField, Min(0.01f)] private float _fadeDuration = 0.3f;

        [Header("Debug")]
        [Tooltip("Logs candidate counts and active marks once per second.")]
        [SerializeField] private bool _logStats;

        // Two lists because candidates differ in cost (see IWorldMarkable):
        // STATIC: hundreds, cached positions kept in a separate Vector3[] so the hot loop stays cache-dense.
        // DYNAMIC: items riding in the wagon or just dropped; positions read live each frame. Caching them is
        // impossible: at 7 m/s the outline would lag a whole wagon length behind.
        private Vector3[] _staticPositions = new Vector3[512];
        private IWorldMarkable[] _staticItems = new IWorldMarkable[512];
        private int _staticCount;
        private int _scanCursor;

        private IWorldMarkable[] _dynamicItems = new IWorldMarkable[64];
        private int _dynamicCount;

        // Which list and index an item lives at, for O(1) Unregister on every pickup.
        private readonly struct Slot
        {
            public readonly bool Dynamic;
            public readonly int Index;

            public Slot(bool dynamic, int index)
            {
                Dynamic = dynamic;
                Index = index;
            }
        }

        private readonly Dictionary<IWorldMarkable, Slot> _slotOf = new();

        // Per-candidate probe memory, created lazily on the first probe and dropped in Unregister.
        // STATIC items (dormant, never move; a moving item re-registers) cache their world bounds once, so a probe
        // costs no native Renderer.bounds calls. MOVING items (train interactables, thrown items) never cache
        // bounds: they are read live every probe.
        private struct ProbeState
        {
            public bool IsStatic;
            public bool HasBounds;
            public Bounds Bounds;
            public float RetryAtTime;
        }

        private readonly Dictionary<IWorldMarkable, ProbeState> _probeState = new();
        private readonly RaycastHit[] _losHits = new RaycastHit[8];
        private Vector3 _viewerPosition;
        private int _admissionProbesLeft;

        /// <summary>One outlined item and its current opacity.</summary>
        public struct ActiveMark
        {
            public IWorldMarkable Item;
            public float Alpha;
            public float TargetAlpha;
            public float SqrDistance;
            public bool Occluded;
            public int NextLosFrame;
        }

        private ActiveMark[] _active = Array.Empty<ActiveMark>();
        private int _activeCount;

        /// <summary>This frame's marks. Only [0, ActiveMarkCount) is valid; read in place, do not copy.</summary>
        public ActiveMark[] ActiveMarks => _active;

        /// <summary>Number of filled <see cref="ActiveMarks"/> entries this frame.</summary>
        public int ActiveMarkCount => _activeCount;

        private float _statsTimer;

        private readonly Lazy<IRuntimeRegistry> _runtimeRegistry =
            new(() => ServiceLocator.Resolve<IRuntimeRegistry>());

        private void Awake()
        {
            _active = new ActiveMark[_maxConcurrentMarks];
            _runtimeRegistry.Value.Register(this);
            WorldOrigin.Subscribe(this, OnWorldShifted);
        }

        // Cached static positions and probe bounds are world space: move them with the scene.
        private void OnWorldShifted(Vector3 delta)
        {
            for (int i = 0; i < _staticCount; i++) _staticPositions[i] += delta;
            _probeState.Clear(); // lazily rebuilt; only cached bounds and retry cooldowns are lost
            _viewerPosition += delta;
        }

        private void OnDestroy()
        {
            // ServiceLocator may already be torn down when exiting Play Mode; Resolve would throw.
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry))
                registry.Unregister(this);
        }

        /// <summary>
        /// Registration for train interactables (furnace, door, levers) that ride with the wagon and register
        /// once in OnEnable. Silent no-op when no director exists.
        /// </summary>
        public static void Join(IWorldMarkable item)
        {
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry) &&
                registry.TryGetFirst(out WorldMarkDirector director))
                director.Register(item);
        }

        /// <inheritdoc cref="Join"/>
        public static void Leave(IWorldMarkable item)
        {
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry) &&
                registry.TryGetFirst(out WorldMarkDirector director))
                director.Unregister(item);
        }

        /// <summary>
        /// Adds an item as a candidate. Static vs dynamic is fixed HERE from
        /// <see cref="IWorldMarkable.HasStaticPosition"/>; an item that changes mode must re-register.
        /// Registering twice is a no-op.
        /// </summary>
        public void Register(IWorldMarkable item)
        {
            if (!IsAlive(item) || _slotOf.ContainsKey(item)) return;

            if (item.HasStaticPosition) RegisterStatic(item);
            else RegisterDynamic(item);
        }

        private void RegisterStatic(IWorldMarkable item)
        {
            if (_staticCount == _staticItems.Length)
            {
                Array.Resize(ref _staticPositions, _staticCount * 2);
                Array.Resize(ref _staticItems, _staticCount * 2);
            }

            _staticPositions[_staticCount] = item.MarkPosition;
            _staticItems[_staticCount] = item;
            _slotOf[item] = new Slot(dynamic: false, _staticCount);
            _staticCount++;
        }

        private void RegisterDynamic(IWorldMarkable item)
        {
            if (_dynamicCount == _dynamicItems.Length)
                Array.Resize(ref _dynamicItems, _dynamicCount * 2);

            _dynamicItems[_dynamicCount] = item;
            _slotOf[item] = new Slot(dynamic: true, _dynamicCount);
            _dynamicCount++;
        }

        /// <summary>
        /// Removes an item via swap-with-last; candidate order does not matter.
        /// </summary>
        public void Unregister(IWorldMarkable item)
        {
            if (item == null || !_slotOf.TryGetValue(item, out Slot slot)) return;

            _slotOf.Remove(item);
            _probeState.Remove(item);

            if (slot.Dynamic) RemoveDynamicAt(slot.Index);
            else RemoveStaticAt(slot.Index);

            DropActive(item);
        }

        private void RemoveStaticAt(int index)
        {
            int last = --_staticCount;

            if (index != last)
            {
                _staticPositions[index] = _staticPositions[last];
                _staticItems[index] = _staticItems[last];
                _slotOf[_staticItems[index]] = new Slot(dynamic: false, index);
            }

            _staticItems[last] = null;

            // The cursor may now point past the end.
            if (_scanCursor > _staticCount) _scanCursor = 0;
        }

        private void RemoveDynamicAt(int index)
        {
            int last = --_dynamicCount;

            if (index != last)
            {
                _dynamicItems[index] = _dynamicItems[last];
                _slotOf[_dynamicItems[index]] = new Slot(dynamic: true, index);
            }

            _dynamicItems[last] = null;
        }

        /// <summary>
        /// Called by the outline renderer feature with the position of the camera the mask is drawn for.
        /// Not Update(): only the render pass knows the right camera (Camera.main is wrong with a second view).
        /// Idempotent per frame, so multiple cameras do not double the work.
        /// </summary>
        public void Tick(Vector3 viewerPosition, float deltaTime)
        {
            if (_tickedOnFrame == Time.frameCount) return;
            _tickedOnFrame = Time.frameCount;
            _viewerPosition = viewerPosition;
            _admissionProbesLeft = _maxAdmissionProbesPerFrame;

            RefreshActive(viewerPosition, deltaTime);
            ScanCandidates(viewerPosition);
            TickStats();
        }

        private int _tickedOnFrame = -1;

        // Full pass over active marks only; marks die here when out of range, picked up, or destroyed.
        private void RefreshActive(Vector3 viewerPosition, float deltaTime)
        {
            float step = deltaTime / Mathf.Max(0.01f, _fadeDuration);

            for (int i = _activeCount - 1; i >= 0; i--)
            {
                ref ActiveMark mark = ref _active[i];

                // Drop destroyed items immediately (e.g. coal burned in the furnace); relying only on
                // ShutdownDormancy would risk a MissingReferenceException every frame below.
                if (!IsAlive(mark.Item))
                {
                    RemoveActiveAt(i);
                    continue;
                }

                mark.SqrDistance = (mark.Item.MarkPosition - viewerPosition).sqrMagnitude;

                if (Time.frameCount >= mark.NextLosFrame)
                {
                    mark.Occluded = IsOccluded(mark.Item);
                    mark.NextLosFrame = Time.frameCount + _losRecheckFrames;
                }

                mark.TargetAlpha = mark.Item.WantsMarking && !mark.Occluded
                    ? AlphaForSqrDistance(mark.SqrDistance)
                    : 0f;
                mark.Alpha = Mathf.MoveTowards(mark.Alpha, mark.TargetAlpha, step);

                // Remove only once fully faded out, or leaving range would cut the outline at full strength.
                if (mark.Alpha <= 0f && mark.TargetAlpha <= 0f)
                    RemoveActiveAt(i);
            }
        }

        private void ScanCandidates(Vector3 viewerPosition)
        {
            float maxSqr = _maxRange * _maxRange;

            ScanDynamic(viewerPosition, maxSqr);
            ScanStaticSlice(viewerPosition, maxSqr);
        }

        // Dynamic candidates are scanned fully every frame, or wagon items would light up visibly late.
        private void ScanDynamic(Vector3 viewerPosition, float maxSqr)
        {
            for (int i = _dynamicCount - 1; i >= 0; i--)
            {
                IWorldMarkable item = _dynamicItems[i];

                if (!IsAlive(item))
                {
                    Unregister(item);
                    continue;
                }

                float sqr = (item.MarkPosition - viewerPosition).sqrMagnitude;
                if (sqr > maxSqr) continue;

                TryPromote(item, sqr);
            }
        }

        // Static candidates: one slice per frame, using cached positions instead of Transform.
        private void ScanStaticSlice(Vector3 viewerPosition, float maxSqr)
        {
            if (_staticCount == 0) return;

            int budget = Mathf.Max(1, Mathf.CeilToInt(_staticCount / (float)_scanSlices));

            for (int n = 0; n < budget; n++)
            {
                if (_scanCursor >= _staticCount) _scanCursor = 0;
                int i = _scanCursor++;

                // Cheap rejection first: most candidates are far away.
                float sqr = (_staticPositions[i] - viewerPosition).sqrMagnitude;
                if (sqr > maxSqr) continue;

                TryPromote(_staticItems[i], sqr);
            }
        }

        private void TryPromote(IWorldMarkable item, float sqrDistance)
        {
            if (!IsAlive(item) || !item.WantsMarking) return;
            if (IsActive(item)) return;

            Renderer[] renderers = item.MarkRenderers;
            if (renderers == null || renderers.Length == 0) return;

            // Full: evict the FARTHEST, only if the newcomer is strictly closer (avoids thrashing).
            int farthest = -1;
            if (_activeCount >= _active.Length)
            {
                farthest = FarthestActiveIndex();
                if (farthest < 0 || _active[farthest].SqrDistance <= sqrDistance) return;
            }

            // Probe last: only a candidate that would be admitted pays for a raycast, and a hidden one is
            // not probed again for a few frames. Occluded items never take a budget slot.
            if (!_probeState.TryGetValue(item, out ProbeState probe))
                probe = new ProbeState { IsStatic = _slotOf.TryGetValue(item, out Slot slot) && !slot.Dynamic };

            if (Time.time < probe.RetryAtTime) return;

            // Over the frame cap: no state change, the item is simply looked at again on its next scan.
            if (_admissionProbesLeft <= 0) return;
            _admissionProbesLeft--;

            bool occluded;
            if (probe.IsStatic)
            {
                if (!probe.HasBounds) probe.HasBounds = TryGetProbeBounds(item, out probe.Bounds);
                occluded = probe.HasBounds && IsOccludedAt(probe.Bounds.ClosestPoint(_viewerPosition));
            }
            else
            {
                occluded = IsOccluded(item);
            }

            if (occluded) probe.RetryAtTime = Time.time + _occludedRetrySeconds;
            else probe.RetryAtTime = 0f;

            // Moving items keep nothing worth storing unless they are on cooldown.
            if (probe.IsStatic || occluded) _probeState[item] = probe;
            else _probeState.Remove(item);

            if (occluded) return;

            // No fade for the evicted mark: it is the farthest and dimmest anyway.
            if (farthest >= 0) RemoveActiveAt(farthest);
            AddActive(item, sqrDistance);
        }

        /// <summary>
        /// True when solid scenery (a collider with no interactable/draggable/markable of its own) sits between the
        /// eye and the item's nearest bounds point. Same rule as InteractionPredictor.IsBehindWall, so the distant
        /// outline never shows what the aim check would refuse (ladder behind a train wall).
        /// </summary>
        private bool IsOccluded(IWorldMarkable item)
            => TryGetProbeBounds(item, out Bounds bounds) && IsOccludedAt(bounds.ClosestPoint(_viewerPosition));

        // Fails open (false) on degenerate input: a wrongly visible mark is the old behavior, a wrongly hidden one is a new bug.
        private bool IsOccludedAt(Vector3 target)
        {
            Vector3 toTarget = target - _viewerPosition;
            float distance = toTarget.magnitude;
            float length = distance - _losProbeMargin;
            if (length <= 0f || distance < 1e-4f) return false;

            int count = Physics.RaycastNonAlloc(_viewerPosition, toTarget / distance, _losHits,
                length, _occluderLayers, QueryTriggerInteraction.Ignore);

            for (int i = 0; i < count; i++)
            {
                Collider blocker = _losHits[i].collider;
                if (blocker.GetComponentInParent<IInteractable>() != null
                    || blocker.GetComponentInParent<IDraggable>() != null
                    || blocker.GetComponentInParent<IWorldMarkable>() != null) continue;

                return true;
            }

            return false;
        }

        // Union of enabled renderer bounds, not the pivot (which may sit inside the thing hiding the item). The AABB
        // closest point is never farther than the real surface, so the ray is never longer than needed: fails open.
        // Disabled renderers are skipped: their bounds can be zero at the origin.
        private static bool TryGetProbeBounds(IWorldMarkable item, out Bounds bounds)
        {
            bounds = default;
            Renderer[] renderers = item.MarkRenderers;
            if (renderers == null) return false;

            bool found = false;

            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer r = renderers[i];
                if (r == null || !r.enabled) continue;

                if (!found) bounds = r.bounds;
                else bounds.Encapsulate(r.bounds);
                found = true;
            }

            return found;
        }

        private void AddActive(IWorldMarkable item, float sqrDistance)
        {
            _active[_activeCount] = new ActiveMark
            {
                Item = item,
                Alpha = 0f,
                TargetAlpha = AlphaForSqrDistance(sqrDistance),
                SqrDistance = sqrDistance,
                NextLosFrame = Time.frameCount + _losRecheckFrames,
            };
            _activeCount++;
        }

        private void RemoveActiveAt(int index)
        {
            _activeCount--;
            if (index != _activeCount) _active[index] = _active[_activeCount];
            _active[_activeCount] = default;
        }

        private void DropActive(IWorldMarkable item)
        {
            for (int i = 0; i < _activeCount; i++)
            {
                if (!ReferenceEquals(_active[i].Item, item)) continue;
                RemoveActiveAt(i);
                return;
            }
        }

        private bool IsActive(IWorldMarkable item)
        {
            for (int i = 0; i < _activeCount; i++)
                if (ReferenceEquals(_active[i].Item, item)) return true;

            return false;
        }

        /// <summary>
        /// Liveness check via Unity's overloaded ==. A plain <c>item != null</c> on an interface reference
        /// treats a destroyed MonoBehaviour as alive.
        /// </summary>
        private static bool IsAlive(IWorldMarkable item)
            => item is UnityEngine.Object unityObject ? unityObject != null : item != null;

        private int FarthestActiveIndex()
        {
            int best = -1;
            float bestSqr = -1f;

            for (int i = 0; i < _activeCount; i++)
            {
                if (_active[i].SqrDistance <= bestSqr) continue;
                bestSqr = _active[i].SqrDistance;
                best = i;
            }

            return best;
        }

        // Both edges are soft: far to avoid flicker at the range edge, near to hand off to the aim outline.
        private float AlphaForSqrDistance(float sqrDistance)
        {
            float distance = Mathf.Sqrt(sqrDistance);

            float far = Mathf.InverseLerp(_maxRange, _maxRange - _farFadeBand, distance);
            float near = Mathf.InverseLerp(_nearFadeEnd, _nearFadeEnd + _nearFadeBand, distance);

            return Mathf.Clamp01(Mathf.Min(far, near));
        }

        private void TickStats()
        {
            if (!_logStats) return;

            _statsTimer += Time.unscaledDeltaTime;
            if (_statsTimer < 1f) return;
            _statsTimer = 0f;

            Debug.Log($"[WorldMarkDirector] static={_staticCount} dynamic={_dynamicCount} " +
                      $"active={_activeCount} staticBudget={Mathf.CeilToInt(_staticCount / (float)_scanSlices)}/frame", this);
        }
    }
}
