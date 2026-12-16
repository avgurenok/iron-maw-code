using Unity.Scripting.LifecycleManagement;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Local player's mouse buttons belong to something other than the held item this frame: an aimed
    /// <see cref="IPointerInteractable"/> or an open reading view. Read by HeldItemController.
    /// </summary>
    public static partial class PointerCapture
    {
        /// <summary>A full-view reading overlay is open (AdvisoryReadingView).</summary>
        [AutoStaticsCleanup] public static bool ReadingOpen { get; set; }

        /// <summary>True when the held item must not hear LMB/RMB: reading, or the crosshair is on a pointer target.</summary>
        public static bool Blocks(InteractionPredictor predictor) =>
            ReadingOpen || (predictor != null && predictor.Current.Interactable is IPointerInteractable { TakesPointer: true });
    }
}
