using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Turns off the headlamp's fog glow while the rendering camera is inside the cabin, so the cab
    /// windows are not washed out by the beam's haze. Boxes stay inside the hull and stop short of
    /// the exits, so a player stepping out always sees the beam in the fog. Local per viewer.
    /// </summary>
    [DisallowMultipleComponent]
    public class HeadlampFogCabinCut : MonoBehaviour
    {
        [Serializable]
        public struct Box
        {
            public string Name;
            public Vector3 Center;
            public Vector3 Size;
        }

        [SerializeField] private FogLightResponse _headlamp;
        [Tooltip("Local-space boxes (this transform) where the headlamp has no fog glow.")]
        [SerializeField] private Box[] _boxes = Array.Empty<Box>();

        private void OnEnable()
        {
            if (_headlamp == null)
            {
                Debug.LogError($"[HeadlampFogCabinCut] headlamp FogLightResponse is not assigned on '{name}'", this);
                enabled = false;
                return;
            }
            RenderPipelineManager.beginContextRendering += OnBeginRendering;
        }

        private void OnDisable()
        {
            RenderPipelineManager.beginContextRendering -= OnBeginRendering;
            if (_headlamp != null) _headlamp.Volumetric = true;
        }

        private void OnBeginRendering(ScriptableRenderContext context, List<Camera> cameras)
        {
            foreach (Camera cam in cameras)
            {
                if (cam.cameraType != CameraType.Game) continue;
                _headlamp.Volumetric = !Contains(cam.transform.position);
                return;
            }
        }

        private bool Contains(Vector3 world)
        {
            Vector3 p = transform.InverseTransformPoint(world);
            foreach (Box b in _boxes)
            {
                Vector3 d = p - b.Center;
                Vector3 h = b.Size * 0.5f;
                if (Mathf.Abs(d.x) <= h.x && Mathf.Abs(d.y) <= h.y && Mathf.Abs(d.z) <= h.z) return true;
            }
            return false;
        }
    }
}
