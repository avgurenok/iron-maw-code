using Avgurenok.Gameplay;
using UnityEditor;
using UnityEngine;

namespace Avgurenok.Editor
{
    /// <summary>
    /// Held action clip inspector: the timeline as text, and in Play Mode a preview that freezes (scrub) or loops the clip
    /// on every item in this editor that owns it: the viewmodel in the Game view, and with ShowOwnBodyInSceneView the own
    /// body plus an orange wire item in the Scene view. Values edited in Play Mode stay in the asset.
    /// Preview ends when this inspector closes: lock the inspector while tuning.
    /// </summary>
    [CustomEditor(typeof(HeldActionClipSO))]
    public class HeldActionClipEditor : UnityEditor.Editor
    {
        private bool _preview;

        public override void OnInspectorGUI()
        {
            var clip = (HeldActionClipSO)target;
            DrawPreview(clip);
            EditorGUILayout.Space(6);
            DrawDefaultInspector();
            EditorGUILayout.Space(6);
            DrawTimeline(clip);
        }

        private void DrawPreview(HeldActionClipSO clip)
        {
            using var box = new EditorGUILayout.VerticalScope(EditorStyles.helpBox);
            EditorGUILayout.LabelField($"Preview   duration {clip.Duration:F2} s + return {clip.ReturnDuration:F2} s", EditorStyles.boldLabel);
            if (!Application.isPlaying)
            {
                EditorGUILayout.LabelField("Enter Play Mode and hold the item to preview.", EditorStyles.miniLabel);
                return;
            }

            bool preview = EditorGUILayout.Toggle("Show on held items", _preview);
            if (preview != _preview)
            {
                _preview = preview;
                HeldActionPreview.Clip = preview ? clip : null;
            }
            if (!_preview) return;
            HeldActionPreview.Clip = clip;

            HeldActionPreview.Loop = EditorGUILayout.Toggle("Loop", HeldActionPreview.Loop);
            if (HeldActionPreview.Loop)
            {
                HeldActionPreview.LoopPause = EditorGUILayout.Slider("Pause between loops", HeldActionPreview.LoopPause, 0f, 3f);
                Repaint();
                return;
            }

            HeldActionPreview.Time = EditorGUILayout.Slider("Time", HeldActionPreview.Time, 0f, clip.Duration);
            using (new EditorGUILayout.HorizontalScope())
            {
                for (int i = 0; i < clip.Keys.Count; i++)
                {
                    float at = KeyArrive(clip, i);
                    if (at >= 0f && GUILayout.Button(string.IsNullOrEmpty(clip.Keys[i].name) ? $"#{i}" : clip.Keys[i].name, EditorStyles.miniButton))
                        HeldActionPreview.Time = at;
                }
            }
        }

        private static float KeyArrive(HeldActionClipSO clip, int key)
        {
            foreach (HeldActionClipSO.Segment seg in clip.Segments)
                if (seg.To == key) return seg.Arrive;
            return -1f;
        }

        private static void DrawTimeline(HeldActionClipSO clip)
        {
            EditorGUILayout.LabelField("Timeline", EditorStyles.boldLabel);
            foreach (HeldActionClipSO.Segment seg in clip.Segments)
            {
                HeldActionKey key = clip.Key(seg.To);
                string pass = seg.Iteration > 0 ? $" (x{seg.Iteration + 1})" : string.Empty;
                string beat = string.IsNullOrEmpty(key.beat) ? string.Empty : $"   beat '{key.beat}' at {clip.BeatAt(seg):F2}";
                EditorGUILayout.LabelField($"{seg.Start:F2}-{seg.End:F2}  {key.name}{pass}{beat}", EditorStyles.miniLabel);
            }
        }

        private void OnDisable()
        {
            if (_preview && HeldActionPreview.Clip == target) HeldActionPreview.Clip = null;
        }
    }
}
