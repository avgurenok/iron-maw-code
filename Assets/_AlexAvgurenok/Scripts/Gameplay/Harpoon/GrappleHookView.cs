using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Draws the grapple hook's line after the held-item rig (HeldItemBase.LateUpdate) placed the item this frame.
    /// A separate component: a LateUpdate on the item class itself would hide the base one.
    /// </summary>
    [DefaultExecutionOrder(500)]
    [RequireComponent(typeof(GrappleHook))]
    public class GrappleHookView : MonoBehaviour
    {
        private GrappleHook _hook;

        private void Awake() => _hook = GetComponent<GrappleHook>();

        private void LateUpdate() => _hook.DrawLine();
    }
}
