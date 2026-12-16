using System;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Late tick for a stuck <see cref="PaperSheet"/>: runs after every LateUpdate a target could move in
    /// (players, train anchors, settled items at order 100). Enabled only while the sheet is stuck.
    /// A separate component because HeldItemBase owns LateUpdate on the sheet itself.
    /// </summary>
    [DefaultExecutionOrder(1000)]
    public sealed class PaperStickDriver : MonoBehaviour
    {
        public Action Tick;

        private void LateUpdate() => Tick?.Invoke();
    }
}
