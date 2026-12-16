using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// A pixel '!' hanging over the printer while an important sheet (arrival, dispatch) is fresh. A child of the printer,
    /// so it rides with the train. It bobs down and up, turns around the parent's up axis toward the local camera only
    /// (never tilts, so from straight above it is edge-on), and vanishes at once when its time is up.
    /// Purely local: every machine starts it from the replicated print job.
    /// </summary>
    [RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
    public class PaperAlertMarker : MonoBehaviour
    {
        [Tooltip("Sprite height in meters; the width follows the 7:15 pixel art.")]
        [SerializeField, Min(0.01f)] private float _height = 0.52f;
        [Tooltip("Bob distance either side of the rest position (m).")]
        [SerializeField, Min(0f)] private float _bobAmplitude = 0.05f;
        [SerializeField, Min(0.1f)] private float _bobPeriodSeconds = 1.4f;
        [Tooltip("Bob in steps per second, like the rest of the 12 Hz cab. 0 = smooth.")]
        [SerializeField, Min(0)] private int _stepsPerSecond = 12;

        private const float ArtAspect = 7f / 15f;

        private MeshRenderer _renderer;
        private Mesh _mesh;
        private Vector3 _restPosition;
        private float _startedAt;
        private float _endsAt = float.NegativeInfinity;

        private void Awake()
        {
            _renderer = GetComponent<MeshRenderer>();
            _renderer.enabled = false;
            _restPosition = transform.localPosition;
            GetComponent<MeshFilter>().sharedMesh = _mesh = BuildQuad(_height * ArtAspect, _height);
        }

        private void OnDestroy()
        {
            if (_mesh != null) Destroy(_mesh);
        }

        /// <summary>Shows the marker for <paramref name="seconds"/>; a new call restarts it.</summary>
        public void Show(float seconds)
        {
            _startedAt = Time.time;
            _endsAt = _startedAt + seconds;
            _renderer.enabled = true;
            Tick();
        }

        private void LateUpdate()
        {
            if (!_renderer.enabled) return;
            if (Time.time >= _endsAt)
            {
                _renderer.enabled = false;
                return;
            }
            Tick();
        }

        private void Tick()
        {
            float t = Time.time - _startedAt;
            if (_stepsPerSecond > 0) t = Mathf.Floor(t * _stepsPerSecond) / _stepsPerSecond;
            // Starts by moving down, then up.
            float bob = -Mathf.Sin(t / _bobPeriodSeconds * Mathf.PI * 2f) * _bobAmplitude;
            transform.localPosition = _restPosition + Vector3.up * bob;

            Camera viewer = Camera.main;
            Transform parent = transform.parent;
            if (viewer == null || parent == null) return;
            // Yaw only, in the parent's frame: no pitch or roll, so the sprite stays upright on the train.
            Vector3 toViewer = parent.InverseTransformPoint(viewer.transform.position) - transform.localPosition;
            if (new Vector2(toViewer.x, toViewer.z).sqrMagnitude < 1e-6f) return;
            transform.localRotation = Quaternion.Euler(0f, Mathf.Atan2(toViewer.x, toViewer.z) * Mathf.Rad2Deg, 0f);
        }

        /// <summary>Vertical quad centered on the pivot, front face toward +Z (the material is double-sided anyway).</summary>
        private static Mesh BuildQuad(float width, float height)
        {
            float x = width * 0.5f, y = height * 0.5f;
            var mesh = new Mesh { name = "PaperAlertQuad" };
            mesh.vertices = new[] { new Vector3(-x, -y), new Vector3(-x, y), new Vector3(x, y), new Vector3(x, -y) };
            mesh.uv = new[] { new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(1f, 0f) };
            mesh.normals = new[] { Vector3.back, Vector3.back, Vector3.back, Vector3.back };
            mesh.triangles = new[] { 0, 2, 1, 0, 3, 2 };
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
