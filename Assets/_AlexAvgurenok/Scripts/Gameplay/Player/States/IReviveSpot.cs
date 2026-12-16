namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Where a revived body stands up instead of the crew cage (CoffinMount). Handed to the owner's VoidExposureState
    /// right around the server revive; resolved on the owner at placement time (the train keeps moving).
    /// </summary>
    public interface IReviveSpot
    {
        /// <summary>Owner: feet position and a point to face. False when the spot is gone or blocked.</summary>
        bool Owner_TryGetSpot(PlayerComponentsContainer player, out UnityEngine.Vector3 feet, out UnityEngine.Vector3 lookAt);

        /// <summary>Owner: the body has just been placed at the spot (start the rise view).</summary>
        void Owner_OnPlaced(PlayerComponentsContainer player);
    }
}
