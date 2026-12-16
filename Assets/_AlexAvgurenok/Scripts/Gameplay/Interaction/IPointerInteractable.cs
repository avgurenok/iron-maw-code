namespace Avgurenok.Gameplay
{
    /// <summary>
    /// An aim target that takes the mouse buttons from the held item while the crosshair is on it (the Route Advisory
    /// board's sheets): LMB is a tap, RMB a hold with the crosshair ring. PlayerInteractor drives it; HeldItemController
    /// stays silent while such a target is aimed at or a reading view is open (<see cref="PointerCapture"/>).
    /// </summary>
    public interface IPointerInteractable
    {
        /// <summary>The target takes the buttons right now (false = the held item gets them as usual).</summary>
        bool TakesPointer { get; }

        /// <summary>LMB pressed on it.</summary>
        void PointerPrimary();

        /// <summary>Seconds RMB must be held; &lt;= 0 = RMB does nothing here.</summary>
        float PointerSecondaryHoldSeconds { get; }

        /// <summary>RMB held for the whole time on the same target.</summary>
        void PointerSecondaryCompleted();
    }
}
