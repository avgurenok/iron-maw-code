using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Rope between the cannon and the flying/stuck harpoon: a LineRenderer with a sag that grows with length while
    /// the rope pays out, pulled almost straight while it reels in. Hidden while the harpoon sits in the cannon.
    /// It runs along the barrel to a guide at the muzzle and only sags from there, so however the barrel is tilted
    /// the rope bends around its tip instead of passing through the gun.
    /// Drawn by HarpoonLauncherMount after it placed the harpoon, on every machine.
    /// </summary>
    [RequireComponent(typeof(LineRenderer))]
    public class HarpoonRope : MonoBehaviour
    {
        [SerializeField, Range(2, 48)] private int _points = 20;
        [Tooltip("Sag per meter of rope while it pays out.")]
        [SerializeField, Min(0f)] private float _slackSagPerMeter = 0.035f;
        [SerializeField, Min(0f)] private float _tautSagPerMeter = 0.004f;
        [SerializeField, Min(0f)] private float _maxSag = 6f;
        [Tooltip("How fast the sag follows slack/taut changes (1/s).")]
        [SerializeField, Min(0.1f)] private float _sagSharpness = 6f;

        private LineRenderer _line;
        private Vector3[] _buffer;
        private float _sagPerMeter;

        private void Awake()
        {
            _line = GetComponent<LineRenderer>();
            _line.useWorldSpace = true;
            _line.enabled = false;
            _buffer = new Vector3[Mathf.Max(2, _points) + 1]; // + the attachment inside the barrel
            _sagPerMeter = _slackSagPerMeter;
        }

        /// <summary>The rope as last drawn from the muzzle guide to the harpoon (world). Empty while hidden.</summary>
        public System.ReadOnlySpan<Vector3> FreeSpan =>
            _line != null && _line.enabled ? new System.ReadOnlySpan<Vector3>(_buffer, 1, _buffer.Length - 1) : default;

        /// <param name="from">Attachment on the cannon.</param>
        /// <param name="guide">Muzzle guide the rope passes through; the free span starts here.</param>
        public void Draw(Vector3 from, Vector3 guide, Vector3 to, bool visible, bool taut)
        {
            if (_line == null) return;
            if (!visible)
            {
                if (_line.enabled) _line.enabled = false;
                _sagPerMeter = _slackSagPerMeter;
                return;
            }

            float target = taut ? _tautSagPerMeter : _slackSagPerMeter;
            _sagPerMeter = Mathf.Lerp(_sagPerMeter, target, 1f - Mathf.Exp(-_sagSharpness * Time.deltaTime));
            float sag = Mathf.Min(_maxSag, Vector3.Distance(guide, to) * _sagPerMeter);

            _buffer[0] = from;
            int span = _buffer.Length - 1;
            for (int i = 0; i < span; i++)
            {
                float s = i / (float)(span - 1);
                _buffer[i + 1] = Vector3.Lerp(guide, to, s) + Vector3.down * (sag * 4f * s * (1f - s));
            }
            _line.positionCount = _buffer.Length;
            _line.SetPositions(_buffer);
            if (!_line.enabled) _line.enabled = true;
        }
    }
}
