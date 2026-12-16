using System.Collections.Generic;
using TMPro;
using UnityEngine;
using Sirenix.OdinInspector;

namespace Avgurenok.UI
{
    /// <summary>
    /// 🎭 Hard cull mask for ScrollView content — culls TMP elements whose
    /// RectTransform bounds even partially exceed the viewport rect.
    /// Bypasses RectMask2D soft-clip timing issues and Mask's stencil
    /// requirement (Shader Graph materials can't expose _Stencil properties).
    /// Attach to the Viewport GameObject. Fully automatic: re-scans Content's
    /// children whenever the hierarchy changes (spawn/destroy/reparent), no
    /// spawn-code changes needed.
    /// </summary>
    [DisallowMultipleComponent]
    public class StrictTextMask : MonoBehaviour
    {
        [SerializeField, RequiredValue]
        private RectTransform _viewportRect;

        [SerializeField, RequiredValue]
        private RectTransform _contentRoot;

        [SerializeField]
        [Tooltip("Extra margin in local units before an element is considered out of bounds. 0 = strict pixel-accurate.")]
        private float _toleranceMargin = 0f;

        [SerializeField]
        [Tooltip("Safety re-scan interval in seconds, catches pooled/reparented elements that don't fire hierarchy-changed events. 0 disables.")]
        private float _periodicRescanInterval = 0.5f;

        private readonly List<TMP_Text> _trackedElements = new List<TMP_Text>();
        private readonly Dictionary<TMP_Text, bool> _cullState = new Dictionary<TMP_Text, bool>();
        private Corners4 _viewportCorners;
        private readonly Vector3[] _cornerBuffer = new Vector3[4];
        private bool _hierarchyDirty;
        private float _rescanTimer;

        private void Awake()
        {
            if (_viewportRect == null) _viewportRect = (RectTransform)transform;
        }

        private void OnEnable()
        {
            _contentRoot.hasChanged = false;
            DiscoverChildren();

            ContentHierarchyWatcher watcher = _contentRoot.GetComponent<ContentHierarchyWatcher>();
            if (watcher == null) watcher = _contentRoot.gameObject.AddComponent<ContentHierarchyWatcher>();
            watcher.OnChildrenChanged += MarkHierarchyDirty;
        }

        private void OnDisable()
        {
            ContentHierarchyWatcher watcher = _contentRoot.GetComponent<ContentHierarchyWatcher>();
            if (watcher != null) watcher.OnChildrenChanged -= MarkHierarchyDirty;
        }

        private void MarkHierarchyDirty() => _hierarchyDirty = true;

        private void LateUpdate()
        {
            if (_hierarchyDirty || _contentRoot.hasChanged)
            {
                DiscoverChildren();
                _hierarchyDirty = false;
                _contentRoot.hasChanged = false;
            }
            else if (_periodicRescanInterval > 0f)
            {
                _rescanTimer += Time.unscaledDeltaTime;
                if (_rescanTimer >= _periodicRescanInterval)
                {
                    _rescanTimer = 0f;
                    DiscoverChildren();
                }
            }

            CacheViewportCorners();

            for (int i = 0; i < _trackedElements.Count; i++)
            {
                TMP_Text element = _trackedElements[i];
                if (element == null) continue;

                bool shouldBeVisible = IsFullyInsideViewport(element.rectTransform);
                ApplyCullState(element, shouldBeVisible);
            }
        }

        // 🔍 Populates tracked list from Content's direct/nested TMP children, including inactive (pooled) ones.
        private void DiscoverChildren()
        {
            _trackedElements.Clear();
            _contentRoot.GetComponentsInChildren(true, _trackedElements);
        }

        // 📐 Caches viewport world-space corners once per frame (cheaper than per-element GetWorldCorners on the viewport itself).
        private void CacheViewportCorners()
        {
            _viewportRect.GetWorldCorners(_cornerBuffer);
            _viewportCorners.min = _cornerBuffer[0];
            _viewportCorners.max = _cornerBuffer[2];
        }

        // ✅ Strict containment check — ANY overlap outside viewport bounds fails.
        private bool IsFullyInsideViewport(RectTransform target)
        {
            Vector3[] corners = new Vector3[4];
            target.GetWorldCorners(corners);

            Vector3 min = corners[0];
            Vector3 max = corners[2];

            bool withinX = min.x >= _viewportCorners.min.x - _toleranceMargin
                        && max.x <= _viewportCorners.max.x + _toleranceMargin;
            bool withinY = min.y >= _viewportCorners.min.y - _toleranceMargin
                        && max.y <= _viewportCorners.max.y + _toleranceMargin;

            return withinX && withinY;
        }

        // 🔒 CanvasRenderer.cull skips rendering without touching the mesh or triggering layout rebuild.
        private void ApplyCullState(TMP_Text element, bool visible)
        {
            if (_cullState.TryGetValue(element, out bool wasVisible) && wasVisible == visible) return;

            element.canvasRenderer.cull = !visible;
            _cullState[element] = visible;
        }

        private struct Corners4
        {
            public Vector3 min;
            public Vector3 max;
        }
    }

    /// <summary>
    /// 🔍 Minimal sidecar auto-attached to Content by StrictTextMask.
    /// Relays Unity's native OnTransformChildrenChanged (fires on spawn/destroy/reparent)
    /// without requiring any changes to existing spawn/pooling code.
    /// </summary>
    [DisallowMultipleComponent]
    internal class ContentHierarchyWatcher : MonoBehaviour
    {
        public event System.Action OnChildrenChanged;

        private void OnTransformChildrenChanged() => OnChildrenChanged?.Invoke();
    }
}