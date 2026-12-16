using UnityEngine;
using UnityEngine.InputSystem;

namespace Avgurenok.Core
{
    public static class InputDebug
    {
        public static void DumpAsset(InputActionAsset asset)
        {
            Debug.Log($"Asset: {asset.name}");
            foreach (var map in asset.actionMaps)
            {
                Debug.Log($" Map: {map.name} enabled={map.enabled}");
                foreach (var act in map.actions)
                {
                    Debug.Log($"  Action: {act.name} enabled={act.enabled} bindings={act.bindings.Count}");
                }
            }
            var devices = InputSystem.devices;
            Debug.Log($"Devices: {devices.Count}");
        }
    }
}