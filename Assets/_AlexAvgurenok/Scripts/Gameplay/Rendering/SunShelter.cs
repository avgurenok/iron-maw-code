using Unity.Scripting.LifecycleManagement;
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Roofed boxes where the shadowless main light (sun/moon) does not reach: PSX Lit zeroes it inside and
    /// fades it back in over _fade meters outside (Shaders/Lighting/SunShelters.hlsl). Works for anything
    /// in the box, static or thrown in, since the test is by world position. Boxes are local-space meters
    /// inflated by _margin, so faces sunk a few cm into the walls stay dark. Train: LocomotiveRigBuilder
    /// fills it; buildings: put one on the prefab with boxes covering the interior.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    public partial class SunShelter : MonoBehaviour
    {
        // Must match IM_MAX_SUN_SHELTERS in SunShelters.hlsl.
        private const int MaxBoxes = 16;

        [Serializable]
        public struct Box
        {
            public string Name;
            public Vector3 Center;
            public Vector3 Size;
        }

        [SerializeField] private Box[] _boxes = Array.Empty<Box>();
        [Tooltip("Meters added to every face; full darkness reaches this far.")]
        [SerializeField, Min(0f)] private float _margin = 0.08f;
        [Tooltip("Meters past the inflated box over which the sun fades back in. Keep below wall thickness.")]
        [SerializeField, Min(0.01f)] private float _fade = 0.15f;

        [AutoStaticsCleanup]
        private static readonly List<SunShelter> Active = new();
        private static readonly Matrix4x4[] Matrices = new Matrix4x4[MaxBoxes];
        private static readonly Vector4[] Params = new Vector4[MaxBoxes];
        private static readonly int MatricesId = Shader.PropertyToID("_IM_SunShelters");
        private static readonly int ParamsId = Shader.PropertyToID("_IM_SunShelterParams");
        private static readonly int CountId = Shader.PropertyToID("_IM_SunShelterCount");

        [AutoStaticsCleanup]
        private static bool _overflowLogged;

        private void OnEnable()
        {
            if (Active.Count == 0)
                RenderPipelineManager.beginContextRendering += Upload;
            Active.Add(this);
        }

        private void OnDisable()
        {
            Active.Remove(this);
            if (Active.Count == 0)
            {
                RenderPipelineManager.beginContextRendering -= Upload;
                Shader.SetGlobalFloat(CountId, 0f);
            }
        }

        /// <summary>True when <paramref name="world"/> is inside any active shelter box (margin included): under the train's
        /// or a building's roof. All boxes count, not only the 16 uploaded to the shaders.</summary>
        public static bool Covers(Vector3 world)
        {
            foreach (SunShelter owner in Active)
            {
                if (owner == null) continue;
                foreach (Box b in owner._boxes)
                {
                    Vector3 half = b.Size * 0.5f + Vector3.one * owner._margin;
                    Vector3 local = owner.transform.InverseTransformPoint(world) - b.Center;
                    if (Mathf.Abs(local.x) <= half.x && Mathf.Abs(local.y) <= half.y && Mathf.Abs(local.z) <= half.z) return true;
                }
            }
            return false;
        }

        // Every frame after transforms settle: shelters ride the train.
        // TODO buildings: when stations exceed 16 boxes, upload the ones nearest the camera.
        private static void Upload(ScriptableRenderContext context, List<Camera> cameras)
        {
            int count = 0;
            foreach (SunShelter owner in Active)
            {
                foreach (Box b in owner._boxes)
                {
                    if (count == MaxBoxes)
                    {
                        if (!_overflowLogged)
                        {
                            _overflowLogged = true;
                            Debug.LogError($"[SunShelter] More than {MaxBoxes} boxes active; extra ones ignored (last owner '{owner.name}').", owner);
                        }
                        goto Done;
                    }
                    Vector3 half = b.Size * 0.5f + Vector3.one * owner._margin;
                    Vector3 scale = owner.transform.lossyScale;
                    Matrices[count] = (owner.transform.localToWorldMatrix * Matrix4x4.TRS(b.Center, Quaternion.identity, half)).inverse;
                    Params[count] = new Vector4(half.x * scale.x, half.y * scale.y, half.z * scale.z, owner._fade);
                    count++;
                }
            }
            Done:
            Shader.SetGlobalMatrixArray(MatricesId, Matrices);
            Shader.SetGlobalVectorArray(ParamsId, Params);
            Shader.SetGlobalFloat(CountId, count);
        }

        private void OnDrawGizmosSelected()
        {
            Gizmos.matrix = transform.localToWorldMatrix;
            Gizmos.color = new Color(0.3f, 0.5f, 1f, 0.6f);
            foreach (Box b in _boxes)
                Gizmos.DrawWireCube(b.Center, b.Size + Vector3.one * (2f * _margin));
        }
    }
}
