using Unity.Netcode;
using UnityEngine;
using UnityEngine.Serialization;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Resolves the two held-item layer indices for HeldItemLayerAssigner.
    /// HeldItem_Normal draws in the regular opaque pass; HeldItem_Overlay (item clipping into geometry)
    /// is excluded from the Web/PC renderer layer masks and drawn by HeldItemOverlayRendererFeature instead.
    /// Main Camera culling mask must include both layers (visibility and shadows).
    /// </summary>
    [DisallowMultipleComponent]
    public class HeldItemCameraSetup : NetworkBehaviour
    {
        [Header("Layers")]
        [SerializeField, FormerlySerializedAs("_localLayerName")] private string _normalLayerName = "HeldItem_Normal";
        [SerializeField, FormerlySerializedAs("_remoteLayerName")] private string _overlayLayerName = "HeldItem_Overlay";

        public int NormalLayer { get; private set; } = -1;
        public int OverlayLayer { get; private set; } = -1;

        private void Awake()
        {
            NormalLayer = LayerMask.NameToLayer(_normalLayerName);
            OverlayLayer = LayerMask.NameToLayer(_overlayLayerName);

            if (NormalLayer == -1)
                Debug.LogError($"[HeldItemCameraSetup] Layer '{_normalLayerName}' not found. " +
                               "Add it in Edit → Project Settings → Tags and Layers.");
            if (OverlayLayer == -1)
                Debug.LogError($"[HeldItemCameraSetup] Layer '{_overlayLayerName}' not found. " +
                               "Add it in Edit → Project Settings → Tags and Layers.");
        }
    }
}
