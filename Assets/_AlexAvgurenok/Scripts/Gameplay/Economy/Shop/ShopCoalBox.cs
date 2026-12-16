using Avgurenok.API;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// The free coal crate by the train (kit Shop_CoalBox). Scenery: StationShop's server fills it once per station with
    /// real coal items dropped from above the Fill socket; nothing here is networked.
    /// </summary>
    public class ShopCoalBox : MonoBehaviour, IStationShopProp, IRuntimable, IWorldMarkable
    {
        [Tooltip("Inside the crate (kit Shop_CoalBox_Fill1_Socket). Filled by the station kit builder.")]
        [SerializeField] private Transform _fill;
        [Tooltip("Drop grid over the crate floor (Fill socket local X, Z): columns x rows, one piece per cell per layer.")]
        [SerializeField] private Vector2Int _grid = new(3, 2);
        [Tooltip("Cell size of the drop grid, m (a small lump is 0.42 m across).")]
        [SerializeField] private Vector2 _cell = new(0.88f, 0.78f);
        [Tooltip("Height of the first layer above the crate floor and the rise per layer, m.")]
        [SerializeField] private Vector2 _layerHeights = new(0.3f, 0.5f);
        [Tooltip("Random nudge inside a cell, m, so the heap does not look stacked.")]
        [SerializeField, Min(0f)] private float _jitter = 0.03f;

        [Header("Altar well returns")]
        [Tooltip("Height over the Fill socket where returned coal appears, m.")]
        [SerializeField, Min(0.5f)] private float _refundHeight = 1.8f;
        [Tooltip("Box-local offset (right, forward), m, of the point under the ceiling where other returned items appear.")]
        [SerializeField] private Vector2 _ceilingOffset = new(-2f, 2f);
        [Tooltip("Gap kept below the ceiling, m.")]
        [SerializeField, Min(0.1f)] private float _ceilingClearance = 0.6f;
        [Tooltip("Height over the box when no ceiling is found above it, m.")]
        [SerializeField, Min(1f)] private float _ceilingFallbackHeight = 12f;

        [Header("Far mark")]
        [Tooltip("Seconds between checks for coal inside. The crate is outlined from afar only while it holds some.")]
        [SerializeField, Min(0.1f)] private float _contentsPollSeconds = 0.5f;
        [Tooltip("Coal counts as inside when within this box around the Fill socket (local center, size), m.")]
        [SerializeField] private Vector3 _contentsCenter = new(0f, 0.6f, 0f);
        [SerializeField] private Vector3 _contentsSize = new(2.8f, 1.6f, 1.7f);

        private readonly Lazy<IRuntimeRegistry> _registry = new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private StationSite _site;
        private Renderer[] _markRenderers;
        private float _nextPollAt;
        private bool _marked;

        public int StationIndex => _site != null ? _site.Index : -1;

        public void Bind(StationSite site, ShopCategory category) => _site = site;

        private void Start()
        {
            if (_site == null) _site = GetComponentInParent<StationSite>();
        }

        private void OnEnable()
        {
            if (!Application.isPlaying) return;
            _registry.Value.Register(this);
            _markRenderers ??= GetComponentsInChildren<MeshRenderer>(true);
            _nextPollAt = 0f;
        }

        private void OnDisable()
        {
            if (!Application.isPlaying) return;
            SetMarked(false);
            if (ServiceLocator.TryResolve(out IRuntimeRegistry registry)) registry.Unregister(this);
        }

        private void Update()
        {
            if (Time.time < _nextPollAt) return;
            _nextPollAt = Time.time + _contentsPollSeconds;
            SetMarked(HasCoalInside());
        }

        private void SetMarked(bool marked)
        {
            if (_marked == marked) return;
            _marked = marked;
            if (marked) WorldMarkDirector.Join(this);
            else WorldMarkDirector.Leave(this);
        }

        private bool HasCoalInside()
        {
            Transform fill = _fill != null ? _fill : transform;
            Vector3 half = _contentsSize * 0.5f;
            IReadOnlyList<HeldItemBase> coal = CoalItemRegistry.All;
            for (int i = 0; i < coal.Count; i++)
            {
                HeldItemBase item = coal[i];
                if (item == null || item.IsHeld.Value || item.IsPouchedLocally || item.IsSwallowedLocally) continue;
                Vector3 local = fill.InverseTransformPoint(item.transform.position) - _contentsCenter;
                if (Mathf.Abs(local.x) <= half.x && Mathf.Abs(local.y) <= half.y && Mathf.Abs(local.z) <= half.z) return true;
            }
            return false;
        }

        Vector3 IWorldMarkable.MarkPosition => (_fill != null ? _fill : transform).TransformPoint(_contentsCenter);
        bool IWorldMarkable.HasStaticPosition => true;
        Renderer[] IWorldMarkable.MarkRenderers => _markRenderers;
        bool IWorldMarkable.WantsMarking => _marked;

        /// <summary>World point the n-th coal piece is dropped from: one grid cell over the crate floor per piece, layer by layer.</summary>
        public Vector3 DropPoint(int n, DeterministicRNG rng)
        {
            Transform fill = _fill != null ? _fill : transform;
            int perLayer = Mathf.Max(1, _grid.x * _grid.y);
            int cell = n % perLayer, layer = n / perLayer;
            float x = (cell % _grid.x - (_grid.x - 1) * 0.5f) * _cell.x + rng.Range(-_jitter, _jitter);
            float z = (cell / _grid.x - (_grid.y - 1) * 0.5f) * _cell.y + rng.Range(-_jitter, _jitter);
            return fill.TransformPoint(new Vector3(x, _layerHeights.x + layer * _layerHeights.y, z));
        }

        /// <summary>Above the crate: coal the altar well gave back falls in with no momentum.</summary>
        public Vector3 RefundPoint()
        {
            Transform fill = _fill != null ? _fill : transform;
            float x = UnityEngine.Random.Range(-_cell.x, _cell.x) * 0.5f;
            float z = UnityEngine.Random.Range(-_cell.y, _cell.y) * 0.5f;
            return fill.TransformPoint(new Vector3(x, _refundHeight, z));
        }

        /// <summary>Under the ceiling, a little ahead and to the left of the crate (box local): other items the well gave back fall from here.</summary>
        public Vector3 CeilingPoint()
        {
            Transform fill = _fill != null ? _fill : transform;
            Vector3 origin = fill.position + transform.TransformVector(new Vector3(_ceilingOffset.x, 0f, _ceilingOffset.y));
            float y = origin.y + _ceilingFallbackHeight;
            if (Physics.Raycast(origin + Vector3.up, Vector3.up, out RaycastHit hit, 100f, ~0, QueryTriggerInteraction.Ignore))
                y = hit.point.y - _ceilingClearance;
            return new Vector3(origin.x, y, origin.z);
        }

#if UNITY_EDITOR
        public void EditorSetup(Transform fill) => _fill = fill;
#endif
    }
}
