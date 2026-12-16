#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Editor-only placement helper: shows exactly from where the signal becomes noticeable
    /// and which train zone the beacon falls into. 📐
    /// </summary>
    public partial class PoiBeacon
    {
        [Header("Gizmos")]
        [SerializeField, Tooltip("Draw rings even when the object is not selected.")]
        private bool _alwaysDrawGizmos = true;

        [SerializeField, Tooltip("Rings are projected this far below the lamp, onto the ground.")]
        private float _gizmoGroundOffset = 12f;

        [SerializeField, Tooltip("Train zone boundaries in meters: Warning / Danger / Critical.")]
        private float[] _gizmoZoneRings = { 70f, 120f, 170f };

        private static readonly string[] ZoneNames = { "WARNING", "DANGER", "CRITICAL" };
        private static readonly Color MaxRangeColor = new(1f, 0.25f, 0.2f, 0.9f);
        private static readonly Color FullRangeColor = new(1f, 0.9f, 0.3f, 0.9f);
        private static readonly Color NearFadeColor = new(0.6f, 0.9f, 1f, 0.8f);
        private static readonly Color ZoneColor = new(0.45f, 0.85f, 0.95f, 0.55f);

        private void OnDrawGizmos()
        {
            if (_alwaysDrawGizmos)
                DrawBeaconGizmos(false);
        }

        private void OnDrawGizmosSelected()
        {
            if (!_alwaysDrawGizmos)
                DrawBeaconGizmos(true);
        }

        private void DrawBeaconGizmos(bool detailed)
        {
            Vector3 lamp = SignalPosition;
            Vector3 ground = lamp - Vector3.up * _gizmoGroundOffset;

            Handles.color = new Color(1f, 0.3f, 0.25f, 0.6f);
            Handles.DrawDottedLine(ground, lamp, 3f);

            DrawRange(ground, _maxSignalDistance, MaxRangeColor, "MAX DETECT");
            DrawRange(ground, _fullSignalDistance, FullRangeColor, "FULL SIGNAL");
            DrawRange(ground, _nearFadeStart, NearFadeColor, "BILLBOARD FADE");
            DrawZoneRings(ground);
            DrawTrackLink(ground);
        }

        private void DrawRange(Vector3 center, float radius, Color color, string label)
        {
            if (radius <= 0.01f)
                return;

            Handles.color = color;
            Handles.DrawWireDisc(center, Vector3.up, radius);
            DrawLabel(center + Vector3.right * radius, $"{label}  {radius:0} m", color);
        }

        private void DrawZoneRings(Vector3 center)
        {
            if (_gizmoZoneRings == null)
                return;

            for (int i = 0; i < _gizmoZoneRings.Length; i++)
            {
                float radius = _gizmoZoneRings[i];
                if (radius <= 0.01f)
                    continue;

                Handles.color = ZoneColor;
                Handles.DrawWireDisc(center, Vector3.up, radius, 0.5f);

                string zone = i < ZoneNames.Length ? ZoneNames[i] : $"ZONE {i}";
                int percent = Mathf.RoundToInt(EvaluateDistanceVisibility(radius) * 100f);
                DrawLabel(center + Vector3.forward * radius, $"{zone}  {radius:0} m  ·  signal {percent}%", ZoneColor);
            }
        }

        private void DrawTrackLink(Vector3 center)
        {
            if (_trackReference == null)
                return;

            Vector3 trackPoint = _trackReference.position;
            float distance = Vector3.Distance(new Vector3(center.x, 0f, center.z), new Vector3(trackPoint.x, 0f, trackPoint.z));
            bool reachable = distance < _maxSignalDistance;

            Handles.color = reachable ? Color.green : Color.red;
            Handles.DrawLine(center, trackPoint, 2f);

            int percent = Mathf.RoundToInt(EvaluateDistanceVisibility(distance) * 100f);
            string verdict = reachable ? $"visible · signal {percent}%" : "INVISIBLE FROM TRACK";
            DrawLabel(Vector3.Lerp(center, trackPoint, 0.5f), $"{distance:0} m to track  ·  {verdict}", Handles.color);
        }

        private static void DrawLabel(Vector3 position, string text, Color color)
        {
            GUIStyle style = new(EditorStyles.miniBoldLabel) { normal = { textColor = color } };
            Handles.Label(position, text, style);
        }
    }
}
#endif
