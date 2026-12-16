using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Switches the item's layer on equip/unequip: equipped goes to HeldItemCameraSetup.NormalLayer
    /// (HeldItemClipDetector moves renderers to OverlayLayer while clipping); dropped restores the original layer.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(HeldItemClipDetector))]
    public class HeldItemLayerAssigner : MonoBehaviour
    {
        private int _originalLayer = -1;
        private HeldItemClipDetector _clipDetector;

        private void Awake()
        {
            _clipDetector = GetComponent<HeldItemClipDetector>();
        }

        public void Assign(NetworkObject ownerNetworkObject)
        {
            if (_originalLayer == -1)
                _originalLayer = gameObject.layer;

            var setup = ownerNetworkObject.GetComponentInChildren<HeldItemCameraSetup>(includeInactive: true)
                     ?? ownerNetworkObject.GetComponentInParent<HeldItemCameraSetup>();

            if (setup == null)
            {
                Debug.LogWarning("[HeldItemLayerAssigner] HeldItemCameraSetup not found on " +
                                 $"'{ownerNetworkObject.name}'. Layer unchanged.");
                return;
            }

            if (setup.NormalLayer == -1 || setup.OverlayLayer == -1)
            {
                Debug.LogError("[HeldItemLayerAssigner] Layer not found. Make sure the " +
                               "HeldItem_Normal and HeldItem_Overlay layers exist in Project Settings → Layers " +
                               "and the names in HeldItemCameraSetup match.");
                return;
            }

            SetLayerRecursive(gameObject, setup.NormalLayer);
            _clipDetector.Configure(setup.NormalLayer, setup.OverlayLayer);
            _clipDetector.SetActive(true);
        }

        public void Unassign()
        {
            if (_originalLayer == -1)
            {
                return;
            }

            SetLayerRecursive(gameObject, _originalLayer);
            _clipDetector.SetActive(false);
        }

        private static void SetLayerRecursive(GameObject root, int layer)
        {
            root.layer = layer;
            foreach (Transform child in root.transform)
                SetLayerRecursive(child.gameObject, layer);
        }
    }
}
