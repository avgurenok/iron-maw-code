using System.Collections.Generic;
using System.Diagnostics;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Static decoration of one world piece (a leg's forest, a POI, a hand-made zone) kept as data in square cells
    /// instead of GameObjects. ChunkScatterRenderer draws visible cells with GPU instancing per camera (frustum,
    /// far clip / fog distance and LOD per instance); colliders are cloned from a pool only for cells near a
    /// ChunkScatterAnchor. Disabling the GameObject hides everything and returns the colliders.
    /// Only plain mesh prefabs belong here: anything with a MonoBehaviour (loot, gates, monsters) stays a GameObject.
    /// The layer must not move after instances are added (they are stored in world space).
    /// </summary>
    [ExecuteAlways]
    public sealed partial class ChunkScatterLayer : MonoBehaviour
    {
        /// <summary>Cell side, m: small enough for tight frustum culling at the 115 m far clip.</summary>
        public const float CellSize = 32f;
        /// <summary>Colliders stay this much past an anchor's radius before they are returned (no churn at the edge).</summary>
        private const float ColliderHysteresis = 12f;
        /// <summary>Main-thread time all layers together may spend on collider clones per frame.</summary>
        private const double ColliderBudgetMs = 1.0;

        internal struct Instance
        {
            public ChunkScatterPrototype Proto;
            public Matrix4x4 Matrix;
            public Vector3 Position;
            public Quaternion Rotation;
            public Vector3 Scale;
            /// <summary>World LOD size (prototype size times the largest scale axis).</summary>
            public float Size;
            public float Radius;
        }

        internal sealed class Cell
        {
            public readonly List<Instance> Items = new();
            public Bounds Bounds;
            public bool HasColliders;
            public bool WantColliders;
            public int Spawned; // colliders rented so far, in Items order
            public GameObject[] Colliders;
        }

        [AutoStaticsCleanup] private static List<ChunkScatterLayer> _enabled = new();
        [AutoStaticsCleanup] private static List<Vector4> _anchors = new();
        [AutoStaticsCleanup] private static int _anchorsFrame = -1;
        [AutoStaticsCleanup] private static int _activeColliders;
        [NoAutoStaticsCleanup] private static readonly Stopwatch BudgetWatch = new();

        private readonly Dictionary<Vector2Int, Cell> _cellsByKey = new();
        private readonly List<Cell> _cells = new();
        private int _count;
        private Vector3 _shiftSinceKeys;

        internal static List<ChunkScatterLayer> Enabled => _enabled;
        internal List<Cell> Cells => _cells;
        public int Count => _count;
        public int CellCount => _cells.Count;
        public static int ActiveColliders => _activeColliders;

        public static ChunkScatterLayer Create(Transform parent, string layerName)
        {
            var go = new GameObject(layerName);
            go.transform.SetParent(parent, false);
            return go.AddComponent<ChunkScatterLayer>();
        }

        /// <summary>Adds one prefab instance; pose is local to this layer's transform.</summary>
        public bool Add(GameObject prefab, Vector3 localPosition, Quaternion localRotation, Vector3 localScale)
        {
            ChunkScatterPrototype proto = ChunkScatterPrototype.Get(prefab);
            if (proto == null) return false;

            Transform t = transform;
            Vector3 position = t.TransformPoint(localPosition);
            Quaternion rotation = t.rotation * localRotation;
            Vector3 scale = Vector3.Scale(t.lossyScale, localScale);
            float maxScale = Mathf.Max(Mathf.Abs(scale.x), Mathf.Max(Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
            var item = new Instance
            {
                Proto = proto, Matrix = Matrix4x4.TRS(position, rotation, scale),
                Position = position, Rotation = rotation, Scale = scale,
                Size = proto.Size * maxScale, Radius = proto.Radius * maxScale,
            };

            // Keys stay in the frame of the first Add, so cells keep their identity across world rebases.
            Vector3 keyPosition = position - _shiftSinceKeys;
            var key = new Vector2Int(Mathf.FloorToInt(keyPosition.x / CellSize), Mathf.FloorToInt(keyPosition.z / CellSize));
            var itemBounds = new Bounds(position, Vector3.one * (item.Radius * 2f));
            if (!_cellsByKey.TryGetValue(key, out Cell cell))
            {
                cell = new Cell { Bounds = itemBounds };
                _cellsByKey.Add(key, cell);
                _cells.Add(cell);
            }
            else cell.Bounds.Encapsulate(itemBounds);
            if (cell.Spawned > 0) ReleaseColliders(cell); // re-rent in order next frame
            cell.Items.Add(item);
            cell.HasColliders |= proto.HasColliders;
            _count++;
            return true;
        }

        private void Awake() => WorldOrigin.Subscribe(this, Shift);

        /// <summary>World rebase: instances are baked in world space, so they move here (rented colliders move with their pool root).</summary>
        private void Shift(Vector3 delta)
        {
            _shiftSinceKeys += delta;
            foreach (Cell cell in _cells)
            {
                cell.Bounds.center += delta;
                List<Instance> items = cell.Items;
                for (int i = 0; i < items.Count; i++)
                {
                    Instance item = items[i];
                    item.Position += delta;
                    item.Matrix.m03 += delta.x;
                    item.Matrix.m13 += delta.y;
                    item.Matrix.m23 += delta.z;
                    items[i] = item;
                }
            }
        }

        public void AppendFingerprint(ref FingerprintHasher hash)
        {
            hash.Add(name);
            hash.Add(_count);
            foreach (Cell cell in _cells)
            foreach (Instance item in cell.Items)
            {
                hash.Add(item.Proto.Prefab.name);
                hash.Add(item.Position);
                hash.Add(item.Rotation);
            }
        }

        private void OnEnable()
        {
            _enabled.Add(this);
            ChunkScatterRenderer.Refresh();
        }

        private void OnDisable()
        {
            _enabled.Remove(this);
            ChunkScatterRenderer.Refresh();
            foreach (Cell cell in _cells)
            {
                cell.WantColliders = false;
                ReleaseColliders(cell);
            }
        }

        private void Update()
        {
            if (!Application.isPlaying) return;
            CacheAnchors();
            if (_anchors.Count == 0 && _activeColliders == 0) return;

            foreach (Cell cell in _cells)
            {
                if (!cell.HasColliders) continue;
                cell.WantColliders = NearAnchor(cell.Bounds, cell.WantColliders ? ColliderHysteresis : 0f);
                if (!cell.WantColliders)
                {
                    if (cell.Spawned > 0) ReleaseColliders(cell);
                    continue;
                }
                if (cell.Spawned < cell.Items.Count && !SpawnColliders(cell)) return; // budget spent
            }
        }

        private static void CacheAnchors()
        {
            if (_anchorsFrame == Time.frameCount) return;
            _anchorsFrame = Time.frameCount;
            BudgetWatch.Restart();
            _anchors.Clear();
            foreach (ChunkScatterAnchor anchor in ChunkScatterAnchor.All)
            {
                Vector3 p = anchor.transform.position;
                _anchors.Add(new Vector4(p.x, p.y, p.z, anchor.Radius));
            }
        }

        private static bool NearAnchor(Bounds bounds, float extra)
        {
            foreach (Vector4 a in _anchors)
            {
                float r = a.w + extra;
                if (bounds.SqrDistance(a) < r * r) return true;
            }
            return false;
        }

        /// <summary>Rents the cell's remaining colliders; false when the shared frame budget ran out first.</summary>
        private static bool SpawnColliders(Cell cell)
        {
            cell.Colliders ??= new GameObject[cell.Items.Count];
            if (cell.Colliders.Length < cell.Items.Count) System.Array.Resize(ref cell.Colliders, cell.Items.Count);
            for (; cell.Spawned < cell.Items.Count; cell.Spawned++)
            {
                if (BudgetWatch.Elapsed.TotalMilliseconds > ColliderBudgetMs) return false;
                Instance item = cell.Items[cell.Spawned];
                try
                {
                    GameObject go = item.Proto.RentColliders(item.Position, item.Rotation, item.Scale);
                    cell.Colliders[cell.Spawned] = go;
                    if (go != null) _activeColliders++;
                }
                catch (System.Exception ex)
                {
                    Debug.LogError($"[{nameof(ChunkScatterLayer)}] Collider clone of {item.Proto.Prefab.name} failed: {ex}");
                }
            }
            return true;
        }

        private static void ReleaseColliders(Cell cell)
        {
            for (int i = 0; i < cell.Spawned; i++)
            {
                GameObject go = cell.Colliders[i];
                if (go == null) continue;
                cell.Items[i].Proto.ReturnColliders(go);
                cell.Colliders[i] = null;
                _activeColliders--;
            }
            cell.Spawned = 0;
        }
    }
}
