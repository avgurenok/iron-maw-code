using Avgurenok.API;
using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Cab "distance to the station" panel: a row of lamps as a progress bar and a row of arrows as a motion indicator.
    /// Lamps (rear to front): covered distance green, remaining distance red, the boundary lamp blinks between the two;
    /// all dark before the session starts, all green on arrival. Arrows: while moving, one bright arrow chases
    /// forward; while standing still, all of them blink gray-green.
    /// Each lamp keeps its own renderer and just swaps one of four shared unlit materials (no property blocks, so
    /// the SRP batcher stays intact); swaps happen only when a lamp's state changes.
    /// </summary>
    public class StationDistancePanel : MonoBehaviour
    {
        private StationDirector _director; // Via the registry: it lives on RunSystems.
        private TrainAuthority _train;

        [Header("Lamps")]
        [Tooltip("Progress lamps ordered from the rear of the train (left on the wall) to the front.")]
        [SerializeField] private Renderer[] _lamps = Array.Empty<Renderer>();
        [Tooltip("Arrows ordered in the direction of travel.")]
        [SerializeField] private Renderer[] _arrows = Array.Empty<Renderer>();

        [Header("Materials (all unlit)")]
        [Tooltip("Inactive: dark gray.")]
        [SerializeField] private Material _off;
        [Tooltip("Covered distance, moving arrow: bright green.")]
        [SerializeField] private Material _green;
        [Tooltip("Remaining distance: red.")]
        [SerializeField] private Material _red;
        [Tooltip("Standing-still arrow blink: gray-green.")]
        [SerializeField] private Material _dimGreen;

        [Header("Behavior")]
        [Tooltip("Below this speed (m/s) the train counts as standing.")]
        [SerializeField, Min(0f)] private float _movingSpeed = 0.3f;
        [Tooltip("Arrow chase steps per second. Low = unhurried.")]
        [SerializeField, Range(0.2f, 4f)] private float _chaseRate = 1.5f;
        [Tooltip("Blink rate of the arrows while standing, Hz.")]
        [SerializeField, Range(0.2f, 4f)] private float _standingBlinkRate = 1f;
        [Tooltip("Blink rate of the boundary lamp, Hz.")]
        [SerializeField, Range(0.2f, 4f)] private float _boundaryBlinkRate = 1.5f;

        private readonly Lazy<IRuntimeRegistry> _registry =
            new(() => ServiceLocator.Resolve<IRuntimeRegistry>());
        private readonly System.Collections.Generic.List<IDisposable> _subscriptions = new();

        private Material[] _lampShown = Array.Empty<Material>();
        private Material[] _arrowShown = Array.Empty<Material>();

        private void Awake()
        {
            _lampShown = new Material[_lamps.Length];
            _arrowShown = new Material[_arrows.Length];
        }

        private void Start()
        {
            _train = GetComponentInParent<TrainAuthority>();

            _subscriptions.Add(_registry.Value.Slot<StationDirector>().Bind(d => { _director = d; return () => _director = null; }));
            if (_train == null)
                _subscriptions.Add(_registry.Value.Slot<TrainAuthority>().Bind(t => { _train = t; return () => _train = null; }));
        }

        private void OnDestroy()
        {
            foreach (IDisposable s in _subscriptions) s?.Dispose();
            _subscriptions.Clear();
        }

        private void Update()
        {
            UpdateLamps();
            UpdateArrows();
        }

        private void UpdateLamps()
        {
            bool hasLeg = false;
            float progress = 0f;
            if (_director != null && _director.IsSpawned) hasLeg = _director.TryGetLegProgress(out progress);

            int count = _lamps.Length;
            int covered = Mathf.FloorToInt(progress * count);
            bool boundaryOn = BlinkOn(_boundaryBlinkRate);

            for (int i = 0; i < count; i++)
            {
                Material target;
                if (!hasLeg) target = _off;
                else if (i < covered) target = _green;
                else if (i == covered) target = boundaryOn ? _green : _red;
                else target = _red;

                Apply(_lamps, _lampShown, i, target);
            }
        }

        private void UpdateArrows()
        {
            float speed = _train != null && _train.IsSpawned ? _train.CurrentSpeed : 0f;
            bool moving = Mathf.Abs(speed) > _movingSpeed;
            int count = _arrows.Length;

            int lit = -1;
            bool blinkOn = false;
            if (moving)
            {
                int step = Mathf.FloorToInt(Time.time * _chaseRate);
                lit = count > 0 ? ((speed > 0f ? step : -step) % count + count) % count : -1;
            }
            else
            {
                blinkOn = BlinkOn(_standingBlinkRate);
            }

            for (int i = 0; i < count; i++)
            {
                Material target = moving ? (i == lit ? _green : _off) : (blinkOn ? _dimGreen : _off);
                Apply(_arrows, _arrowShown, i, target);
            }
        }

        private static void Apply(Renderer[] renderers, Material[] shown, int index, Material material)
        {
            if (shown[index] == material || renderers[index] == null || material == null) return;
            renderers[index].sharedMaterial = material;
            shown[index] = material;
        }

        private static bool BlinkOn(float rate) => Mathf.Repeat(Time.time * rate, 1f) < 0.5f;

#if UNITY_EDITOR
        public void EditorSetup(Renderer[] lamps, Renderer[] arrows, Material off, Material green, Material red, Material dimGreen)
        {
            _lamps = lamps;
            _arrows = arrows;
            _off = off;
            _green = green;
            _red = red;
            _dimGreen = dimGreen;
        }
#endif
    }
}
