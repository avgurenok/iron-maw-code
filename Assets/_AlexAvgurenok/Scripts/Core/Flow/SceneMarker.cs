using UnityEngine;

namespace Avgurenok.Core
{
    /// <summary>
    /// Editor-only scene note marker. No runtime logic; drawn only as a Scene View gizmo.
    /// </summary>
    internal class SceneMarker : MonoBehaviour
    {
        private enum MarkerShape
        {
            Sphere,
            Cube,
            WireSphere,
            WireCube
        }

        [Header("Label")]
        // CS0414: read only in the Editor-only gizmo code.
        #pragma warning disable CS0414
        [SerializeField] private string _label = "TODO";
        #pragma warning restore CS0414
        [SerializeField, TextArea(2, 5)] private string _note;

        [Header("Appearance")]
        [SerializeField] private Color _color = Color.yellow;
        // CS0414: read only in the Editor-only gizmo code.
        #pragma warning disable CS0414
        [SerializeField] private MarkerShape _shape = MarkerShape.WireSphere;
        [SerializeField] private float _size = 0.5f;
        [SerializeField] private bool _showLabelInScene = true;
        #pragma warning restore CS0414

#if UNITY_EDITOR
        private void OnDrawGizmos()
        {
            Gizmos.color = _color;
            DrawShape();

            if (_showLabelInScene)
                DrawLabel();
        }

        private void DrawShape()
        {
            switch (_shape)
            {
                case MarkerShape.Sphere:
                    Gizmos.DrawSphere(transform.position, _size);
                    break;
                case MarkerShape.Cube:
                    Gizmos.DrawCube(transform.position, Vector3.one * _size);
                    break;
                case MarkerShape.WireSphere:
                    Gizmos.DrawWireSphere(transform.position, _size);
                    break;
                case MarkerShape.WireCube:
                    Gizmos.DrawWireCube(transform.position, Vector3.one * _size);
                    break;
            }
        }

        private void DrawLabel()
        {
            var text = string.IsNullOrEmpty(_note) ? _label : $"{_label}\n{_note}";
            var style = new GUIStyle(UnityEditor.EditorStyles.boldLabel)
            {
                normal = { textColor = _color }
            };

            UnityEditor.Handles.Label(transform.position + Vector3.up * (_size + 0.2f), text, style);
        }
#endif
    }
}