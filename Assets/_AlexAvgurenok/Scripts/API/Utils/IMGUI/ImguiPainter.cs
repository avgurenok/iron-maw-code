using System;
using UnityEngine;

namespace Avgurenok.API
{
    /// <summary>
    /// Separate OnGUI host that is enabled only while its panel is actually visible.
    /// An early return inside OnGUI saves only the drawing: Unity still invokes OnGUI at least twice
    /// per frame for every enabled component that has one, marshalling and allocating each time
    /// (profiled at ~12 ms deep / 1.1 ms normal plus 72 KB GC for an invisible panel). Disabled
    /// Behaviours are skipped entirely, but the panel itself must stay enabled for Update and its
    /// subscriptions, so drawing lives on this companion and the panel toggles only its enabled flag.
    /// Created from code and never serialized; do not add it in the Inspector.
    /// </summary>
    [AddComponentMenu("")] // Runtime-only; hidden from Add Component.
    public sealed class ImguiPainter : MonoBehaviour
    {
        private Action _draw;

        /// <summary>
        /// Adds the companion to the same GameObject. Starts disabled; the panel enables it when visible.
        /// </summary>
        public static ImguiPainter Attach(GameObject host, Action draw)
        {
            ImguiPainter painter = host.AddComponent<ImguiPainter>();
            painter.hideFlags = HideFlags.HideInInspector | HideFlags.DontSave;
            painter._draw = draw;
            painter.enabled = false;
            return painter;
        }

        /// <summary>Idempotent and null-safe: the panel may call this after its own Destroy.</summary>
        public void SetPainting(bool painting)
        {
            if (this == null) return;
            enabled = painting;
        }

        private void OnGUI() => _draw?.Invoke();
    }
}
